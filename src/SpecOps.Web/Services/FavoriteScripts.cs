using Microsoft.EntityFrameworkCore;
using SpecOps.Data;

namespace SpecOps.Web.Services;

/// <summary>
/// The scripts each person starred. Only a shortcut: a favorite never gives access, so callers show the ones the
/// person can still run. One they lose access to stays stored, and is back if they get access again.
/// </summary>
public sealed partial class FavoriteScripts(IServiceScopeFactory scopes, ILogger<FavoriteScripts> logger)
{
    /// <summary>The ids of the scripts <paramref name="userId"/> starred.</summary>
    public async Task<IReadOnlySet<string>> ListAsync(string userId)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        var ids = await db.FavoriteScripts.Where(f => f.UserId == userId).Select(f => f.ScriptId).ToListAsync();
        return ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Stars or unstars a script. A failed write is logged; the list then still has the old state.</summary>
    public async Task SetAsync(string userId, string scriptId, bool favorite)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        var existing = db.FavoriteScripts.Where(f => f.UserId == userId && f.ScriptId == scriptId);
        if (!favorite)
        {
            await existing.ExecuteDeleteAsync();
            return;
        }

        if (await existing.AnyAsync())
        {
            return;
        }

        db.FavoriteScripts.Add(new FavoriteScript { UserId = userId, ScriptId = scriptId });
        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
        {
            // Starred in another tab at the same moment, or the account was just deleted.
            LogWriteFailed(ex, scriptId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to save script {ScriptId} as a favorite")]
    private partial void LogWriteFailed(Exception ex, string scriptId);
}
