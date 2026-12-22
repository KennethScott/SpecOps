using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using SpecOps.Core.Configuration;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;
using SpecOps.Web.Auth;

namespace SpecOps.Web.Services;

/// <summary>
/// Choices for Select parameters with ChoicesFrom: runs the choices script and keeps a successful list for
/// <see cref="RunnerOptions.ChoicesCacheSeconds"/>. Lists are kept per user, since the script knows who asked and
/// may list different things for different people. Failures aren't kept, so trying again runs the script again.
/// </summary>
public sealed class ChoiceLists(
    IScriptCatalog catalog,
    IScriptRunner runner,
    IOptionsMonitor<SpecOpsOptions> options,
    TimeProvider time
)
{
    private sealed record Entry(Lazy<Task<ChoiceListResult>> List, DateTimeOffset Started);

    /// <summary>Past this many cached lists, expired ones are dropped.</summary>
    private const int MaxEntries = 1000;

    private readonly ConcurrentDictionary<string, Entry> _cache = new(StringComparer.Ordinal);

    /// <summary>The caller must already have checked that the user may run <paramref name="script"/>.</summary>
    public async Task<ChoiceListResult> GetAsync(
        ClaimsPrincipal user,
        ScriptDefinition script,
        ScriptParameterDefinition parameter,
        string? clientIp,
        bool refresh = false,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(script);
        ArgumentNullException.ThrowIfNull(parameter);
        if (!parameter.HasDynamicChoices)
        {
            return new ChoiceListResult([.. parameter.Options], null);
        }

        var path = catalog.ResolvePath(parameter.ChoicesFrom!);
        // The path is part of the key, so editing ChoicesFrom takes effect straight away.
        var key = string.Join('\0', user.UserId() ?? user.DisplayName(), script.Id, parameter.Name, path);
        var maxAge = TimeSpan.FromSeconds(options.CurrentValue.Runner.ChoicesCacheSeconds);
        var now = time.GetUtcNow();

        if (_cache.Count > MaxEntries)
        {
            foreach (
                var (staleKey, stale) in _cache.Where(e =>
                    e.Value.List.IsValueCreated && e.Value.List.Value.IsCompleted && now - e.Value.Started >= maxAge
                )
            )
            {
                _cache.TryRemove(new KeyValuePair<string, Entry>(staleKey, stale));
            }
        }

        // Lazy, so only the entry that ends up in the cache starts the script; anyone asking while it runs (refresh
        // or not) shares that run.
        var entry = _cache.AddOrUpdate(
            key,
            _ => NewEntry(),
            (_, existing) => Reusable(existing) ? existing : NewEntry()
        );
        return await entry.List.Value.WaitAsync(cancellationToken).ConfigureAwait(false);

        Entry NewEntry() => new(new(() => ListAsync(user, script, parameter, path, clientIp)), now);

        bool Reusable(Entry existing) =>
            !existing.List.IsValueCreated
            || !existing.List.Value.IsCompleted
            || (!refresh && existing.List.Value.Result.Succeeded && now - existing.Started < maxAge);
    }

    private Task<ChoiceListResult> ListAsync(
        ClaimsPrincipal user,
        ScriptDefinition script,
        ScriptParameterDefinition parameter,
        string path,
        string? clientIp
    )
    {
        var language = ScriptLanguages.FromPath(path);
        var request = new ScriptRunRequest
        {
            ScriptId = script.Id,
            ScriptName = $"{script.Name}: {parameter.DisplayLabel} choices",
            ScriptPath = path,
            Language = language,
            // Same modules as the script itself (say, ActiveDirectory), when both are PowerShell.
            RunspaceProfile =
                language == ScriptLanguage.PowerShell ? catalog.FindRunspaceProfile(script.RunspaceProfile) : null,
            UserName = user.DisplayName(),
            UserId = user.UserId(),
            ClientIp = clientIp,
        };

        // Not tied to one caller's cancellation: other callers may be waiting for the same list.
        return Task.Run(() => runner.ListChoicesAsync(request, CancellationToken.None));
    }
}
