using System.Collections.Concurrent;
using System.Data.Common;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SpecOps.Core.Configuration;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;
using SpecOps.Core.Security;
using SpecOps.Data;
using SpecOps.Web.Auth;

namespace SpecOps.Web.Services;

/// <summary>
/// Starts scheduled scripts when they're due, through <see cref="ScriptService"/> like any other run, and remembers how
/// each schedule's last run went. Admins write schedules, so their runs may use any script.
/// </summary>
public sealed partial class Scheduler(
    IOptionsMonitor<SpecOpsOptions> options,
    ScriptService scripts,
    FailureAlerts alerts,
    AuditLog audit,
    ISpecOpsAuthorizer authorizer,
    IServiceScopeFactory scopes,
    TimeProvider time,
    ILogger<Scheduler> logger
) : BackgroundService
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);

    /// <summary>Later than this (the server was asleep, say) counts as missed.</summary>
    private static readonly TimeSpan LateLimit = TimeSpan.FromMinutes(2);

    private sealed record Due(string Cron, string? TimeZone, DateTimeOffset? Next);

    // Only touched by CheckAsync.
    private readonly Dictionary<string, Due> _due = new(StringComparer.OrdinalIgnoreCase);
    private bool _started;

    /// <summary>Schedules whose run hasn't finished, with the task that waits for it.</summary>
    private readonly ConcurrentDictionary<string, Task> _active = new(StringComparer.OrdinalIgnoreCase);

    public bool IsActive(string scheduleId) => _active.ContainsKey(scheduleId);

    /// <summary>How each schedule's last run went, by schedule id.</summary>
    public async Task<IReadOnlyDictionary<string, ScheduleState>> GetStatesAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        return await db
            .ScheduleStates.AsNoTracking()
            .ToDictionaryAsync(s => s.ScheduleId, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Admins only: runs a schedule now, whether or not it's on. Returns why it couldn't start, or null.</summary>
    public async Task<string?> RunNowAsync(ClaimsPrincipal user, string scheduleId)
    {
        if (!authorizer.GetAccess(user).IsAdmin)
        {
            return "Only administrators can run schedules.";
        }

        if (Find(scheduleId) is not { } schedule)
        {
            return "That schedule doesn't exist any more.";
        }

        await audit.RecordAsync(user, AuditActions.ScheduleRunNow, schedule.Id, schedule.DisplayName);
        return await StartAsync(schedule);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CheckEvery, time);
        try
        {
            do
            {
                try
                {
                    await CheckAsync();
                }
                // Whatever goes wrong with one check, the schedules after it must still run.
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LogCheckFailed(ex);
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    /// <summary>Starts everything that's due now.</summary>
    internal async Task CheckAsync()
    {
        var now = time.GetUtcNow();
        var schedules = options.CurrentValue.Schedules.Where(s => s.Enabled).ToList();
        foreach (var gone in _due.Keys.Except(schedules.Select(s => s.Id), StringComparer.OrdinalIgnoreCase).ToList())
        {
            _due.Remove(gone);
        }

        foreach (var schedule in schedules)
        {
            var start = false;
            if (
                !_due.TryGetValue(schedule.Id, out var due)
                || !string.Equals(due.Cron, schedule.Cron, StringComparison.Ordinal)
                || !string.Equals(due.TimeZone, schedule.TimeZone, StringComparison.Ordinal)
            )
            {
                // SpecOps just started: catch up if it missed one. (A new or changed schedule hasn't missed anything.)
                start = !_started && schedule.RunIfMissed && await MissedAsync(schedule, now);
            }
            else if (due.Next is { } next && next <= now)
            {
                start = schedule.RunIfMissed || now - next <= LateLimit;
                if (!start)
                {
                    LogMissed(schedule.DisplayName, next);
                }
            }
            else
            {
                continue;
            }

            // Recorded before starting, so a crash can't make the same run start twice.
            _due[schedule.Id] = new Due(schedule.Cron, schedule.TimeZone, schedule.NextAfter(now));
            await UpdateStateAsync(schedule.Id, s => s.HandledUtc = now.UtcDateTime);
            if (start)
            {
                await StartAsync(schedule);
            }
        }

        _started = true;
    }

    /// <summary>Waits for the runs this scheduler started (tests).</summary>
    internal Task WhenIdleAsync() => Task.WhenAll(_active.Values);

    private ScheduleDefinition? Find(string id) =>
        options.CurrentValue.Schedules.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    private async Task<bool> MissedAsync(ScheduleDefinition schedule, DateTimeOffset now) =>
        (await GetStatesAsync()).GetValueOrDefault(schedule.Id) is { } state
        && schedule.NextAfter(new DateTimeOffset(DateTime.SpecifyKind(state.HandledUtc, DateTimeKind.Utc))) <= now;

    /// <summary>Starts a run and follows it in the background. Returns why it couldn't start, or null.</summary>
    private async Task<string?> StartAsync(ScheduleDefinition schedule)
    {
        // Reserve the schedule first, so it can't be started twice at once.
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_active.TryAdd(schedule.Id, finished.Task))
        {
            const string stillRunning = "Skipped, because its previous run hadn't finished.";
            LogSkipped(schedule.DisplayName);
            await UpdateStateAsync(schedule.Id, s => s.LastProblem = stillRunning);
            return stillRunning;
        }

        ScriptRun? run = null;
        try
        {
            var result = await scripts.StartScriptAsync(
                Identity(schedule),
                schedule.ScriptId,
                new Dictionary<string, string?>(schedule.Parameters, StringComparer.OrdinalIgnoreCase),
                clientIp: null
            );
            run = result.Run;
            var problem =
                run is not null ? null
                : result.FieldErrors.Count == 0 ? result.Error ?? "It couldn't start."
                : string.Join(" ", result.FieldErrors.Select(e => $"{e.Key}: {e.Value}"));
            await UpdateStateAsync(schedule.Id, s =>
            {
                s.LastRunUtc = time.GetUtcNow().UtcDateTime;
                s.LastRunId = run?.Id;
                s.LastStatus = run is null ? null : nameof(RunStatus.Running);
                s.LastProblem = problem is { Length: > 1024 } ? problem[..1024] : problem;
            });
            if (problem is not null)
            {
                LogNotStarted(schedule.DisplayName, problem);
                if (schedule.AlertOnFailure)
                {
                    await alerts.SendAsync(FailureAlert.NotStarted(schedule, problem));
                }
            }

            return problem;
        }
        finally
        {
            if (run is null)
            {
                _active.TryRemove(schedule.Id, out _);
                finished.SetResult();
            }
            else
            {
                _ = FollowAsync(schedule, run, finished);
            }
        }
    }

    private async Task FollowAsync(ScheduleDefinition schedule, ScriptRun run, TaskCompletionSource finished)
    {
        try
        {
            await foreach (var _ in run.WatchAsync())
            {
                // Only waiting for the end.
            }

            await UpdateStateAsync(schedule.Id, s =>
            {
                if (s.LastRunId == run.Id)
                {
                    s.LastStatus = run.Status.ToString();
                }
            });
            if (schedule.AlertOnFailure && run.Status is not (RunStatus.Succeeded or RunStatus.Cancelled))
            {
                await alerts.SendAsync(FailureAlert.Failed(schedule, run));
            }
        }
        catch (ObjectDisposedException)
        {
            // SpecOps is stopping; the run is recorded as cancelled or interrupted in run history.
        }
        finally
        {
            _active.TryRemove(schedule.Id, out _);
            finished.SetResult();
        }
    }

    /// <summary>Who scheduled runs belong to: the schedule itself. No person has its user id, so only admins see them.</summary>
    private static ClaimsPrincipal Identity(ScheduleDefinition schedule) =>
        new(
            new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, $"{RunFilter.ScheduleUserPrefix}{schedule.Id}"),
                    new Claim(
                        AuthenticationSetup.DisplayNameClaim,
                        $"{RunFilter.ScheduleNamePrefix}{schedule.DisplayName}"
                    ),
                    new Claim(ClaimTypes.Role, SpecOpsAuthorizer.AdminRole),
                ],
                "Schedule"
            )
        );

    private async Task UpdateStateAsync(string scheduleId, Action<ScheduleState> change)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
            var state = await db.ScheduleStates.FindAsync(scheduleId);
            if (state is null)
            {
                state = new ScheduleState { ScheduleId = scheduleId, HandledUtc = time.GetUtcNow().UtcDateTime };
                db.ScheduleStates.Add(state);
            }

            change(state);
            await db.SaveChangesAsync();
        }
        catch (Exception ex) when (ex is DbException or DbUpdateException)
        {
            // Not worth missing a run over.
            LogStateFailed(ex, scheduleId);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Checking schedules failed; trying again shortly")]
    private partial void LogCheckFailed(Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Schedule '{Schedule}' missed its run at {Due}")]
    private partial void LogMissed(string schedule, DateTimeOffset due);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Schedule '{Schedule}' skipped a run: its previous one hasn't finished"
    )]
    private partial void LogSkipped(string schedule);

    [LoggerMessage(Level = LogLevel.Error, Message = "Schedule '{Schedule}' couldn't start: {Problem}")]
    private partial void LogNotStarted(string schedule, string problem);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to save the state of schedule {ScheduleId}")]
    private partial void LogStateFailed(Exception ex, string scheduleId);
}
