using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using SpecOps.Data;
using SpecOps.Web.Auth;

namespace SpecOps.Web.Services;

/// <summary>A version of a script file, without its content. Numbers count from 1 for each file.</summary>
public sealed record ScriptFileVersionInfo(
    long Id,
    int Number,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    string Change,
    bool IsDeleted
);

/// <summary>The stored versions of script files. <see cref="ScriptFiles"/> decides when to add one.</summary>
public sealed class ScriptFileHistory(IServiceScopeFactory scopes, TimeProvider time)
{
    /// <summary>A file's versions, newest first.</summary>
    public async Task<IReadOnlyList<ScriptFileVersionInfo>> ListAsync(string path)
    {
        await using var scope = scopes.CreateAsyncScope();
        var rows = await Versions(scope, path)
            .OrderByDescending(v => v.Id)
            .Select(v => new
            {
                v.Id,
                v.CreatedAtUtc,
                v.CreatedBy,
                v.Change,
                IsDeleted = v.Content == null,
            })
            .ToListAsync();
        return
        [
            .. rows.Select(
                (v, i) =>
                    new ScriptFileVersionInfo(
                        v.Id,
                        rows.Count - i,
                        new DateTimeOffset(DateTime.SpecifyKind(v.CreatedAtUtc, DateTimeKind.Utc)),
                        v.CreatedBy,
                        v.Change,
                        v.IsDeleted
                    )
            ),
        ];
    }

    /// <summary>Every path that has versions.</summary>
    public async Task<IReadOnlyList<string>> ListPathsAsync()
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        return await db.ScriptFileVersions.Select(v => v.Path).Distinct().ToListAsync();
    }

    public async Task<ScriptFileVersion?> FindAsync(string path, long id)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await Versions(scope, path).FirstOrDefaultAsync(v => v.Id == id);
    }

    public async Task<ScriptFileVersion?> LatestAsync(string path)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await Versions(scope, path).OrderByDescending(v => v.Id).FirstOrDefaultAsync();
    }

    /// <summary>Adds a version. <paramref name="user"/> is null for a change made outside SpecOps.</summary>
    public async Task AddAsync(string path, ClaimsPrincipal? user, string change, byte[]? content)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        db.ScriptFileVersions.Add(
            new ScriptFileVersion
            {
                Path = path,
                CreatedAtUtc = time.GetUtcNow().UtcDateTime,
                CreatedById = user?.UserId(),
                CreatedBy = user?.DisplayName() ?? "",
                Change = change,
                Content = content,
            }
        );
        await db.SaveChangesAsync();
    }

    /// <summary>File names ignore case on Windows, so a file's history does too.</summary>
    private static IQueryable<ScriptFileVersion> Versions(AsyncServiceScope scope, string path)
    {
        var versions = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>().ScriptFileVersions.AsNoTracking();
        return OperatingSystem.IsWindows()
            ? versions.Where(v => EF.Functions.Collate(v.Path, "NOCASE") == path)
            : versions.Where(v => v.Path == path);
    }
}
