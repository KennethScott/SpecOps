using System.Security.Claims;
using System.Text.Json;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;
using SpecOps.Core.Security;
using SpecOps.Core.Validation;
using SpecOps.Web.Auth;

namespace SpecOps.Web.Services;

public sealed record CategoryScripts(CategoryDefinition Category, IReadOnlyList<ScriptDefinition> Scripts);

/// <summary>Why a run didn't start.</summary>
public enum StartFailure
{
    /// <summary>No such script, or the user can't run it (they aren't told which).</summary>
    NotFound,

    /// <summary>Something the user entered: see the error and field errors.</summary>
    Invalid,

    /// <summary>The script can't run on this server as it's set up.</summary>
    Unavailable,

    /// <summary>A run limit, or SpecOps is shutting down. Trying again later can work.</summary>
    Refused,
}

public sealed record StartRunResult(
    ScriptRun? Run,
    string? Error,
    IReadOnlyDictionary<string, string> FieldErrors,
    StartFailure? Failure = null
)
{
    public static StartRunResult Fail(string error, StartFailure failure) =>
        new(null, error, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase), failure);

    public static StartRunResult Invalid(IReadOnlyDictionary<string, string> fieldErrors) =>
        new(null, "Some parameters need attention.", fieldErrors, StartFailure.Invalid);
}

/// <summary>What another system says about a run it starts: who it's for, and its own reference (a ticket number).</summary>
public sealed record RunOrigin(string? RequestedBy, string? Reference);

/// <summary>
/// The single place the UI asks "what can this user see/run" and starts runs.
/// Every check happens here, server-side, no matter what the browser sends, and every run is audited.
/// </summary>
public sealed class ScriptService(
    IScriptCatalog catalog,
    ISpecOpsAuthorizer authorizer,
    IScriptRunner runner,
    AuditLog audit,
    RunHistory history,
    CredentialVault vault,
    RunFiles? files = null,
    ChoiceLists? choices = null
)
{
    public const string TerminalScriptId = "terminal";

    public UserAccess GetAccess(ClaimsPrincipal user) => authorizer.GetAccess(user);

    public IReadOnlyList<CategoryScripts> GetVisibleScripts(ClaimsPrincipal user)
    {
        var access = authorizer.GetAccess(user);
        var scripts = catalog.Scripts;
        return
        [
            .. catalog
                .Categories.Select(c => new CategoryScripts(
                    c,
                    [
                        .. scripts
                            .Where(s =>
                                string.Equals(s.CategoryId, c.Id, StringComparison.OrdinalIgnoreCase)
                                && access.CanRun(s)
                            )
                            .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
                    ]
                ))
                .Where(c => c.Scripts.Count > 0),
        ];
    }

    public ScriptDefinition? GetScript(ClaimsPrincipal user, string scriptId) =>
        catalog.FindScript(scriptId) is { } script && authorizer.GetAccess(user).CanRun(script) ? script : null;

    public CategoryDefinition? GetCategory(string categoryId) =>
        catalog.Categories.FirstOrDefault(c => string.Equals(c.Id, categoryId, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<RunspaceProfile> RunspaceProfiles => catalog.RunspaceProfiles;

    /// <summary>
    /// The choices for a Select parameter: listed by its ChoicesFrom script (cached briefly), else its Options.
    /// <paramref name="refresh"/> runs the script again rather than using the cached list.
    /// </summary>
    public async Task<ChoiceListResult> ListChoicesAsync(
        ClaimsPrincipal user,
        string scriptId,
        string parameterName,
        string? clientIp,
        bool refresh = false,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(user);
        if (
            GetScript(user, scriptId) is not { } script
            || script.Parameters.FirstOrDefault(p =>
                string.Equals(p.Name, parameterName, StringComparison.OrdinalIgnoreCase)
            )
                is not { } parameter
        )
        {
            return ChoiceListResult.Fail("Script not found, or you don't have access to it.");
        }

        if (!parameter.HasDynamicChoices)
        {
            return new ChoiceListResult([.. parameter.Options], null);
        }

        if (!script.IsSupportedOnHost)
        {
            return ChoiceListResult.Fail($"This script requires {script.Platforms} and can't run on this server.");
        }

        return choices is null
            ? ChoiceListResult.Fail("Choices aren't available.")
            : await choices.GetAsync(user, script, parameter, clientIp, refresh, cancellationToken);
    }

    public async Task<StartRunResult> StartScriptAsync(
        ClaimsPrincipal user,
        string scriptId,
        IReadOnlyDictionary<string, string?> input,
        string? clientIp,
        RunOrigin? origin = null
    )
    {
        ArgumentNullException.ThrowIfNull(user);
        var script = GetScript(user, scriptId);
        if (script is null)
        {
            if (catalog.FindScript(scriptId) is not null)
            {
                // The script exists but the user isn't allowed to run it: worth knowing about.
                await audit.RecordAsync(user, AuditActions.ScriptDenied, scriptId, clientIp: clientIp);
            }

            return StartRunResult.Fail("Script not found, or you don't have access to it.", StartFailure.NotFound);
        }

        if (!script.IsSupportedOnHost)
        {
            return StartRunResult.Fail(
                $"This script requires {script.Platforms} and can't run on this server.",
                StartFailure.Unavailable
            );
        }

        // Drop-downs filled by a script: the value must be one it lists (usually from the cache, as the form just
        // listed them), so a hand-crafted value can't get past the drop-down.
        var listed = new Dictionary<string, IReadOnlyList<SelectOption>>(StringComparer.OrdinalIgnoreCase);
        var choiceErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (
            var parameter in script.Parameters.Where(p =>
                p.HasDynamicChoices && !string.IsNullOrWhiteSpace(input.GetValueOrDefault(p.Name))
            )
        )
        {
            var list = choices is null
                ? ChoiceListResult.Fail("Choices aren't available.")
                : await choices.GetAsync(user, script, parameter, clientIp);
            if (list.Succeeded)
            {
                listed[parameter.Name] = list.Options;
            }
            else
            {
                choiceErrors[parameter.Name] = list.Error!;
            }
        }

        var validation = ParameterValidator.Validate(script.Parameters, input, listed);
        if (choiceErrors.Count > 0)
        {
            var errors = new Dictionary<string, string>(validation.Errors, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, error) in choiceErrors)
            {
                errors[name] = error;
            }

            return StartRunResult.Invalid(errors);
        }

        if (!validation.IsValid)
        {
            return StartRunResult.Invalid(validation.Errors);
        }

        // Credential parameters: the validator checked the id is one the script allows; swap it for the real thing.
        var values = new Dictionary<string, object>(validation.Values, StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in script.Parameters.Where(p => p.Type == ParameterType.Credential))
        {
            if (values.TryGetValue(parameter.Name, out var value) && value is string credentialId)
            {
                if (await vault.GetCredentialAsync(credentialId) is not { } credential)
                {
                    return StartRunResult.Fail(
                        $"The credential '{credentialId}' for {parameter.DisplayLabel} doesn't exist any more; ask an administrator.",
                        StartFailure.Unavailable
                    );
                }

                values[parameter.Name] = credential;
            }
        }

        var request = ScriptRunRequest.ForScript(
            script,
            catalog.ResolveScriptPath(script),
            values,
            catalog.FindRunspaceProfile(script.RunspaceProfile)
        ) with
        {
            UserName = user.DisplayName(),
            UserId = user.UserId(),
            ClientIp = clientIp,
            RequestedBy = origin?.RequestedBy,
            Reference = origin?.Reference,
        };

        return await StartAsync(user, request, AuditActions.ScriptRun, run =>
            origin is null
                ? JsonSerializer.Serialize(run.Parameters)
                : JsonSerializer.Serialize(
                    new
                    {
                        run.Parameters,
                        run.RequestedBy,
                        run.Reference,
                    }
                )
        );
    }

    public async Task<StartRunResult> StartCodeAsync(
        ClaimsPrincipal user,
        string code,
        string? runspaceProfile,
        string? clientIp,
        ScriptLanguage language = ScriptLanguage.PowerShell
    )
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!authorizer.GetAccess(user).IsAdmin)
        {
            await audit.RecordAsync(user, AuditActions.ScriptDenied, TerminalScriptId, code, clientIp);
            return StartRunResult.Fail("Only administrators can use the Terminal.", StartFailure.NotFound);
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return StartRunResult.Fail("Enter some code to run.", StartFailure.Invalid);
        }

        var request = new ScriptRunRequest
        {
            ScriptId = TerminalScriptId,
            ScriptName = "Terminal",
            Code = code,
            Language = language,
            RunspaceProfile =
                language == ScriptLanguage.PowerShell ? catalog.FindRunspaceProfile(runspaceProfile) : null,
            UserName = user.DisplayName(),
            UserId = user.UserId(),
            ClientIp = clientIp,
        };

        return await StartAsync(user, request, AuditActions.TerminalRun, _ => code);
    }

    /// <summary>Owners see their own runs; admins see everyone's.</summary>
    public bool CanView(ClaimsPrincipal user, ScriptRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        return (run.UserId is not null && string.Equals(run.UserId, user.UserId(), StringComparison.Ordinal))
            || authorizer.GetAccess(user).IsAdmin;
    }

    /// <summary>A live run from the runner, or a finished one from run history; null if missing or not visible.</summary>
    public async Task<ScriptRun?> FindRunAsync(ClaimsPrincipal user, Guid runId)
    {
        ArgumentNullException.ThrowIfNull(user);
        var run = runner.Find(runId);
        if (run is null && await history.FindAsync(runId) is { } stored)
        {
            run = ScriptRun.FromSnapshot(stored);
        }

        return run is not null && CanView(user, run) ? run : null;
    }

    /// <summary>The user's most recent runs (everyone's for admins), newest first, with live status for active ones.</summary>
    public async Task<IReadOnlyList<RunSummary>> GetRunsAsync(ClaimsPrincipal user, int take, RunFilter? filter = null)
    {
        ArgumentNullException.ThrowIfNull(user);
        var isAdmin = authorizer.GetAccess(user).IsAdmin;
        if (!isAdmin && user.UserId() is null)
        {
            return [];
        }

        var stored = await history.ListAsync(isAdmin ? null : user.UserId(), take, filter);
        // The runner has the up-to-date status of active runs (and any not saved yet).
        var live = runner.Runs.Where(r => CanView(user, r)).ToDictionary(r => r.Id);
        return
        [
            .. stored
                .Where(s => !live.ContainsKey(s.Id))
                .Concat(live.Values.Where(r => filter?.Matches(r) ?? true).Select(RunSummary.From))
                .OrderByDescending(r => r.QueuedAt)
                .Take(take),
        ];
    }

    /// <summary>How many runs this user can see failed since <paramref name="since"/>.</summary>
    public async Task<int> CountFailedAsync(ClaimsPrincipal user, DateTimeOffset since)
    {
        ArgumentNullException.ThrowIfNull(user);
        var isAdmin = authorizer.GetAccess(user).IsAdmin;
        return !isAdmin && user.UserId() is null
            ? 0
            : await history.CountAsync(
                isAdmin ? null : user.UserId(),
                new RunFilter { Outcome = RunOutcome.Failed, Since = since }
            );
    }

    /// <summary>The scripts to filter this user's runs by: the ones with runs they can see.</summary>
    public async Task<IReadOnlyList<RunScript>> GetRunScriptsAsync(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        var isAdmin = authorizer.GetAccess(user).IsAdmin;
        if (!isAdmin && user.UserId() is null)
        {
            return [];
        }

        return
        [
            .. (await history.ScriptsAsync(isAdmin ? null : user.UserId()))
                .Select(s => s with { Name = catalog.FindScript(s.Id)?.Name ?? s.Name })
                .OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    /// <summary>How many runs this user can see are queued or running (cheap: the runner's memory only).</summary>
    public int CountActiveRuns(ClaimsPrincipal user) => runner.Runs.Count(r => !r.IsFinished && CanView(user, r));

    /// <summary>True while any run this user can see is queued or running (cheap: the runner's memory only).</summary>
    public bool HasActiveRuns(ClaimsPrincipal user) => runner.Runs.Any(r => !r.IsFinished && CanView(user, r));

    public async Task<bool> CancelAsync(ClaimsPrincipal user, Guid runId)
    {
        if (runner.Find(runId) is not { } run || !CanView(user, run) || !runner.Cancel(runId))
        {
            return false;
        }

        await audit.RecordAsync(user, AuditActions.RunCancelled, $"{run.ScriptId} {run.Id}");
        return true;
    }

    /// <summary>Admins only: deletes a finished run from run history. Returns false if it can't be deleted.</summary>
    public async Task<bool> DeleteRunAsync(ClaimsPrincipal user, Guid runId)
    {
        ArgumentNullException.ThrowIfNull(user);
        // Active until its final save, so the save can't bring a deleted run back.
        if (!authorizer.GetAccess(user).IsAdmin || runner.IsActive(runId))
        {
            return false;
        }

        var scriptId = runner.Find(runId)?.ScriptId ?? (await history.FindAsync(runId))?.ScriptId;
        var deleted = await history.DeleteAsync(runId);
        var forgotten = runner.Forget(r => r.Id == runId) > 0;
        if (!deleted && !forgotten)
        {
            return false;
        }

        files?.Delete(runId);

        await audit.RecordAsync(user, AuditActions.RunDeleted, $"{scriptId} {runId}");
        return true;
    }

    /// <summary>
    /// Admins only: deletes finished runs queued more than <paramref name="olderThan"/> ago, or all finished runs when
    /// it's null. Active runs are kept. Returns how many were deleted, or null if the user isn't an admin.
    /// </summary>
    public async Task<int?> ClearHistoryAsync(ClaimsPrincipal user, TimeSpan? olderThan)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!authorizer.GetAccess(user).IsAdmin)
        {
            return null;
        }

        DateTimeOffset? before = olderThan is { } age ? DateTimeOffset.UtcNow - age : null;
        var deleted = await history.DeleteFinishedAsync(before);
        // Finished runs still in memory are already saved, so they were counted above.
        runner.Forget(r => before is null || r.QueuedAt < before);
        if (files is not null)
        {
            await files.DeleteOrphansAsync();
        }

        await audit.RecordAsync(
            user,
            AuditActions.RunsCleared,
            details: $"{deleted} run(s) {(olderThan is { } days ? $"older than {days.TotalDays:0} days" : "(all finished)")}"
        );
        return deleted;
    }

    private async Task<StartRunResult> StartAsync(
        ClaimsPrincipal user,
        ScriptRunRequest request,
        string auditAction,
        Func<ScriptRun, string> auditDetails
    )
    {
        ScriptRun run;
        try
        {
            run = runner.Start(request);
        }
        catch (RunRejectedException ex)
        {
            return StartRunResult.Fail(ex.Message, StartFailure.Refused);
        }

        await audit.RecordAsync(user, auditAction, $"{request.ScriptId} {run.Id}", auditDetails(run), request.ClientIp);
        return new StartRunResult(run, null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }
}
