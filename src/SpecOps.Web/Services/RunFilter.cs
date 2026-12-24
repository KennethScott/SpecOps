using SpecOps.Core.Execution;
using SpecOps.Data;

namespace SpecOps.Web.Services;

/// <summary>Groups of run statuses to filter by.</summary>
public enum RunOutcome
{
    /// <summary>Queued or running.</summary>
    Active,

    /// <summary>Anything that went wrong: the same runs a schedule sends an alert for.</summary>
    Failed,
    Succeeded,
    Cancelled,
}

/// <summary>How a run was started.</summary>
public enum RunSource
{
    Person,
    Schedule,
    Api,
}

/// <summary>A script to filter runs by, with its current name (or its last known one, if it was deleted).</summary>
public sealed record RunScript(string Id, string Name);

/// <summary>Which runs to list; anything left out doesn't matter. Only narrows down the runs the user can see.</summary>
public sealed record RunFilter
{
    /// <summary>A schedule's runs have this and its id as their user id, which no person has.</summary>
    public const string ScheduleUserPrefix = "schedule:";

    /// <summary>An API key's runs have this and its id as their user id.</summary>
    public const string ApiUserPrefix = "api-key:";

    /// <summary>A schedule's runs show this and its name as their user.</summary>
    public const string ScheduleNamePrefix = "Schedule: ";

    public RunOutcome? Outcome { get; init; }

    public string? ScriptId { get; init; }

    public DateTimeOffset? Since { get; init; }

    public RunSource? Source { get; init; }

    public string? ScheduleId { get; init; }

    /// <summary>The schedule's name, to also find runs from before its id was stored with them.</summary>
    public string? ScheduleName { get; init; }

    /// <summary>Part of the user's name, or of who an API run is for or its reference.</summary>
    public string? Who { get; init; }

    // Runs in the database and the runner's own both go through here, so they can't disagree. EF Core turns these string
    // methods into SQL, which it can't do with a StringComparison or culture.
#pragma warning disable CA1304, CA1307, CA1310, CA1311, CA1862, MA0001, MA0011, MA0074
    public IQueryable<RunRecord> Apply(IQueryable<RunRecord> runs)
    {
        if (Outcome is { } outcome)
        {
            string[] statuses = outcome switch
            {
                RunOutcome.Active => [nameof(RunStatus.Queued), nameof(RunStatus.Running)],
                RunOutcome.Succeeded => [nameof(RunStatus.Succeeded)],
                RunOutcome.Cancelled => [nameof(RunStatus.Cancelled)],
                _ =>
                [
                    nameof(RunStatus.CompletedWithErrors),
                    nameof(RunStatus.Failed),
                    nameof(RunStatus.TimedOut),
                    nameof(RunStatus.Interrupted),
                ],
            };
            runs = runs.Where(r => statuses.Contains(r.Status));
        }

        if (!string.IsNullOrEmpty(ScriptId))
        {
            runs = runs.Where(r => r.ScriptId == ScriptId);
        }

        if (Since is { } since)
        {
            var sinceUtc = since.UtcDateTime;
            runs = runs.Where(r => r.QueuedAtUtc >= sinceUtc);
        }

        runs = Source switch
        {
            // Before schedules had an id here, their runs had none at all.
            RunSource.Schedule => runs.Where(r => r.UserId == null || r.UserId.StartsWith(ScheduleUserPrefix)),
            RunSource.Api => runs.Where(r => r.UserId != null && r.UserId.StartsWith(ApiUserPrefix)),
            RunSource.Person => runs.Where(r =>
                r.UserId != null && !r.UserId.StartsWith(ScheduleUserPrefix) && !r.UserId.StartsWith(ApiUserPrefix)
            ),
            _ => runs,
        };

        if (!string.IsNullOrEmpty(ScheduleId))
        {
            var userId = ScheduleUserPrefix + ScheduleId;
            var userName = ScheduleNamePrefix + ScheduleName;
            runs = runs.Where(r => r.UserId == userId || (r.UserId == null && r.UserName == userName));
        }

        if (!string.IsNullOrWhiteSpace(Who))
        {
            var who = Who.Trim().ToLower();
            runs = runs.Where(r =>
                r.UserName.ToLower().Contains(who)
                || (r.RequestedBy != null && r.RequestedBy.ToLower().Contains(who))
                || (r.Reference != null && r.Reference.ToLower().Contains(who))
            );
        }

        return runs;
    }
#pragma warning restore CA1304, CA1307, CA1310, CA1311, CA1862, MA0001, MA0011, MA0074

    /// <summary>Whether a run in the runner's memory, with its up-to-date status, is one of them.</summary>
    public bool Matches(ScriptRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var record = new RunRecord
        {
            ScriptId = run.ScriptId,
            UserId = run.UserId,
            UserName = run.UserName,
            RequestedBy = run.RequestedBy,
            Reference = run.Reference,
            QueuedAtUtc = run.QueuedAt.UtcDateTime,
            Status = run.Status.ToString(),
        };
        return Apply(new[] { record }.AsQueryable()).Any();
    }
}
