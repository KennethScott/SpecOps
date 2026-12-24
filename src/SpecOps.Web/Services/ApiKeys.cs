using System.Buffers.Text;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SpecOps.Core.Scripts;
using SpecOps.Core.Security;
using SpecOps.Data;
using SpecOps.Web.Auth;

namespace SpecOps.Web.Services;

/// <summary>What an admin can change about an API key.</summary>
public sealed record ApiKeySettings(
    string Name,
    IReadOnlyList<string> ScriptIds,
    IReadOnlyList<string> AllowedAddresses,
    bool Enabled = true
);

/// <summary>An API key as the UI sees it: everything except the key.</summary>
public sealed record ApiKeyInfo(
    Guid Id,
    ApiKeySettings Settings,
    string Hint,
    DateTime ExpiresAtUtc,
    DateTime CreatedAtUtc,
    string CreatedBy,
    DateTime? LastUsedAtUtc
);

/// <summary>A new key (shown once), or the problems that stopped it being created.</summary>
public sealed record NewApiKeyResult(string? Key, IReadOnlyList<string> Errors);

/// <summary>Who a key belongs to, or why it was refused (safe to tell the caller).</summary>
public sealed record ApiKeyCheck(ClaimsPrincipal? Principal, string? Problem);

/// <summary>
/// Keys for other systems to call the API with. Each belongs to a system rather than a person, and can only run the
/// scripts ticked for it: see <see cref="SpecOpsAuthorizer"/>. Only admins manage them, and every change is audited.
/// </summary>
public sealed partial class ApiKeys(
    IServiceScopeFactory scopes,
    IScriptCatalog catalog,
    ISpecOpsAuthorizer authorizer,
    AuditLog audit,
    TimeProvider time,
    ILogger<ApiKeys> logger
)
{
    public const string AuthenticationType = "ApiKey";

    /// <summary>Starts every key, so secret scanners (and people) can recognize one.</summary>
    public const string KeyPrefix = "specops_";

    public const int MaxDays = 365;

    private const string AdminsOnly = "Only administrators can manage API keys.";
    private const string Gone = "That API key no longer exists.";

    public async Task<IReadOnlyList<ApiKeyInfo>> ListAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        var rows = await db.ApiKeys.AsNoTracking().ToListAsync();
        return [.. rows.OrderBy(k => k.Name, StringComparer.CurrentCultureIgnoreCase).Select(ToInfo)];
    }

    public async Task<NewApiKeyResult> CreateAsync(
        ClaimsPrincipal actor,
        ApiKeySettings settings,
        int days,
        string? clientIp = null
    )
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(settings);
        if (!authorizer.GetAccess(actor).IsAdmin)
        {
            return new NewApiKeyResult(null, [AdminsOnly]);
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        var row = new ApiKey
        {
            Id = Guid.NewGuid(),
            CreatedAtUtc = time.GetUtcNow().UtcDateTime,
            CreatedBy = actor.DisplayName(),
        };
        var errors = await ApplyAsync(db, row, settings);
        errors.AddRange(CheckDays(days));
        if (errors.Count > 0)
        {
            return new NewApiKeyResult(null, errors);
        }

        var key = Issue(row, days);
        db.ApiKeys.Add(row);
        await db.SaveChangesAsync();
        await audit.RecordAsync(actor, AuditActions.ApiKeyCreated, row.Name, Describe(row), clientIp);
        return new NewApiKeyResult(key, []);
    }

    /// <summary>Changes a key's settings; the key itself stays the same. Returns the problems, empty when saved.</summary>
    public async Task<IReadOnlyList<string>> UpdateAsync(
        ClaimsPrincipal actor,
        Guid id,
        ApiKeySettings settings,
        string? clientIp = null
    )
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(settings);
        if (!authorizer.GetAccess(actor).IsAdmin)
        {
            return [AdminsOnly];
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        if (await db.ApiKeys.FindAsync(id) is not { } row)
        {
            return [Gone];
        }

        var errors = await ApplyAsync(db, row, settings);
        if (errors.Count > 0)
        {
            return errors;
        }

        await db.SaveChangesAsync();
        await audit.RecordAsync(actor, AuditActions.ApiKeyUpdated, row.Name, Describe(row), clientIp);
        return [];
    }

    /// <summary>Gives it a new key and expiry, keeping its settings and runs. The old key stops working at once.</summary>
    public async Task<NewApiKeyResult> ReplaceAsync(ClaimsPrincipal actor, Guid id, int days, string? clientIp = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!authorizer.GetAccess(actor).IsAdmin)
        {
            return new NewApiKeyResult(null, [AdminsOnly]);
        }

        if (CheckDays(days) is { Count: > 0 } errors)
        {
            return new NewApiKeyResult(null, errors);
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        if (await db.ApiKeys.FindAsync(id) is not { } row)
        {
            return new NewApiKeyResult(null, [Gone]);
        }

        var key = Issue(row, days);
        await db.SaveChangesAsync();
        await audit.RecordAsync(actor, AuditActions.ApiKeyReplaced, row.Name, Describe(row), clientIp);
        return new NewApiKeyResult(key, []);
    }

    /// <summary>Returns an error message, or null when deleted. Its runs stay in run history.</summary>
    public async Task<string?> DeleteAsync(ClaimsPrincipal actor, Guid id, string? clientIp = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!authorizer.GetAccess(actor).IsAdmin)
        {
            return AdminsOnly;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        if (await db.ApiKeys.FindAsync(id) is not { } row)
        {
            return Gone;
        }

        db.ApiKeys.Remove(row);
        await db.SaveChangesAsync();
        await audit.RecordAsync(actor, AuditActions.ApiKeyDeleted, row.Name, null, clientIp);
        return null;
    }

    /// <summary>Checks a key sent with a request. Changes to a key apply to its next request.</summary>
    public async Task<ApiKeyCheck> CheckAsync(string key, IPAddress? address)
    {
        ArgumentNullException.ThrowIfNull(key);
        const string unknown = "That API key isn't valid.";
        if (!key.StartsWith(KeyPrefix, StringComparison.Ordinal) || key.Length > 200)
        {
            return new ApiKeyCheck(null, unknown);
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        var hash = Hash(key);
        if (await db.ApiKeys.AsNoTracking().FirstOrDefaultAsync(k => k.Hash == hash) is not { } row)
        {
            LogUnknownKey(address);
            return new ApiKeyCheck(null, unknown);
        }

        // Whoever gets this far has the real key, so saying what's wrong with it gives nothing away.
        var now = time.GetUtcNow().UtcDateTime;
        var problem =
            !row.Enabled ? "This API key is turned off."
            : row.ExpiresAtUtc <= now ? "This API key has expired."
            : !IsAllowed(address, Lines(row.AllowedAddresses))
                ? $"This API key can't be used from {address?.ToString() ?? "an unknown address"}."
            : null;
        if (problem is not null)
        {
            LogRefused(row.Name, address, problem);
            return new ApiKeyCheck(null, problem);
        }

        var minuteAgo = now.AddMinutes(-1);
        if (row.LastUsedAtUtc is not { } used || used < minuteAgo)
        {
            await db
                .ApiKeys.Where(k => k.Id == row.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedAtUtc, now));
        }

        return new ApiKeyCheck(ToPrincipal(row), null);
    }

    private static ClaimsPrincipal ToPrincipal(ApiKey row) =>
        new(
            new ClaimsIdentity(
                [
                    // Runs belong to the key: it sees its own, admins see them all, and run limits count per key.
                    new Claim(ClaimTypes.NameIdentifier, $"{RunFilter.ApiUserPrefix}{row.Id}"),
                    new Claim(AuthenticationSetup.DisplayNameClaim, $"API: {row.Name}"),
                    new Claim(SpecOpsAuthorizer.ApiKeyClaimType, row.Id.ToString()),
                    .. Lines(row.ScriptIds).Select(s => new Claim(SpecOpsAuthorizer.ApiScriptClaimType, s)),
                ],
                AuthenticationType
            )
        );

    /// <summary>Copies valid settings to <paramref name="row"/>, or returns what's wrong with them.</summary>
    private async Task<List<string>> ApplyAsync(SpecOpsDbContext db, ApiKey row, ApiKeySettings settings)
    {
        var name = settings.Name.Trim();
        var errors = new List<string>();
        if (name.Length is 0 or > 100 || name.Any(char.IsControl))
        {
            errors.Add("Name is required (up to 100 characters).");
        }
        else if (
            (await db.ApiKeys.AsNoTracking().Where(k => k.Id != row.Id).Select(k => k.Name).ToListAsync()).Contains(
                name,
                StringComparer.OrdinalIgnoreCase
            )
        )
        {
            errors.Add($"There's already an API key called '{name}'.");
        }

        if (settings.ScriptIds.Count == 0)
        {
            errors.Add("Choose at least one script.");
        }

        errors.AddRange(
            settings.ScriptIds.Where(s => catalog.FindScript(s) is null).Select(s => $"There's no script '{s}'.")
        );
        var addresses = settings.AllowedAddresses.Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        errors.AddRange(
            addresses
                .Where(a => !IPAddress.TryParse(a, out _) && !IPNetwork.TryParse(a, out _))
                .Select(a => $"'{a}' isn't an IP address (10.0.0.5) or range (10.0.0.0/24).")
        );

        if (errors.Count == 0)
        {
            row.Name = name;
            row.ScriptIds = string.Join('\n', settings.ScriptIds);
            row.AllowedAddresses = string.Join('\n', addresses);
            row.Enabled = settings.Enabled;
        }

        return errors;
    }

    private static List<string> CheckDays(int days) =>
        days is < 1 or > MaxDays ? [$"A key can last from 1 to {MaxDays} days."] : [];

    private string Issue(ApiKey row, int days)
    {
        var key = KeyPrefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        row.Hash = Hash(key);
        row.Hint = key[..(KeyPrefix.Length + 4)];
        row.ExpiresAtUtc = time.GetUtcNow().UtcDateTime.AddDays(days);
        return key;
    }

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static bool IsAllowed(IPAddress? address, string[] allowed)
    {
        if (allowed.Length == 0)
        {
            return true;
        }

        if (address is null)
        {
            return false;
        }

        // An IPv4 caller shows up as ::ffff:10.0.0.5 on a server that listens on IPv6 as well.
        var caller = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return allowed.Any(a =>
            IPAddress.TryParse(a, out var single)
                ? single.Equals(caller)
                : IPNetwork.TryParse(a, out var range) && range.Contains(caller)
        );
    }

    private static string[] Lines(string value) => value.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    private static ApiKeyInfo ToInfo(ApiKey row) =>
        new(
            row.Id,
            new ApiKeySettings(row.Name, Lines(row.ScriptIds), Lines(row.AllowedAddresses), row.Enabled),
            row.Hint,
            row.ExpiresAtUtc,
            row.CreatedAtUtc,
            row.CreatedBy,
            row.LastUsedAtUtc
        );

    private static string Describe(ApiKey row) =>
        $"{row.Hint}…; {(row.Enabled ? "on" : "off")}; expires {row.ExpiresAtUtc:yyyy-MM-dd}; "
        + $"scripts: {string.Join(", ", Lines(row.ScriptIds))}; "
        + $"from: {(row.AllowedAddresses.Length == 0 ? "anywhere" : string.Join(", ", Lines(row.AllowedAddresses)))}";

    [LoggerMessage(Level = LogLevel.Warning, Message = "API request from {Address} with an unknown key")]
    private partial void LogUnknownKey(IPAddress? address);

    [LoggerMessage(Level = LogLevel.Warning, Message = "API key '{Name}' refused from {Address}: {Problem}")]
    private partial void LogRefused(string name, IPAddress? address, string problem);
}
