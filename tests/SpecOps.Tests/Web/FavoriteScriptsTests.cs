using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SpecOps.Data;
using SpecOps.Web.Services;

namespace SpecOps.Tests.Web;

/// <summary>The shortcuts on the Scripts page: starred scripts and recently used ones.</summary>
public sealed class FavoriteScriptsTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _services;
    private readonly FavoriteScripts _favorites;

    public FavoriteScriptsTests()
    {
        _connection.Open();
        _services = new ServiceCollection()
            .AddDbContext<SpecOpsDbContext>(o => o.UseSqlite(_connection))
            .BuildServiceProvider();
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        db.Database.EnsureCreated();
        db.Users.AddRange(
            new SpecOpsUser { Id = "ann", UserName = "ann" },
            new SpecOpsUser { Id = "bob", UserName = "bob" }
        );
        db.SaveChanges();
        _favorites = new FavoriteScripts(Scopes, NullLogger<FavoriteScripts>.Instance);
    }

    private IServiceScopeFactory Scopes => _services.GetRequiredService<IServiceScopeFactory>();

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task Everyone_has_their_own_favorites()
    {
        await _favorites.SetAsync("ann", "reset-password", favorite: true);
        await _favorites.SetAsync("ann", "reset-password", favorite: true);
        await _favorites.SetAsync("ann", "unlock", favorite: true);
        await _favorites.SetAsync("bob", "unlock", favorite: true);
        await _favorites.SetAsync("ann", "unlock", favorite: false);

        Assert.Equal(["reset-password"], await _favorites.ListAsync("ann"));
        Assert.Equal(["unlock"], await _favorites.ListAsync("bob"));
    }

    [Fact]
    public async Task Favorites_go_with_the_account()
    {
        var ct = TestContext.Current.CancellationToken;
        await _favorites.SetAsync("ann", "unlock", favorite: true);

        await using var scope = _services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        db.Users.Remove(await db.Users.SingleAsync(u => u.Id == "ann", ct));
        await db.SaveChangesAsync(ct);
        Assert.Empty(await _favorites.ListAsync("ann"));

        // A page still open for the deleted account: logged, not an error page.
        await _favorites.SetAsync("ann", "unlock", favorite: true);
        Assert.Empty(await _favorites.ListAsync("ann"));
    }

    [Fact]
    public async Task Recent_scripts_are_your_own_once_each_last_used_first()
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var scope = _services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
            var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            (string User, string Script)[] runs =
            [
                ("ann", "unlock"),
                ("ann", "restart"),
                ("bob", "secret"),
                ("ann", "unlock"),
                ("ann", "info"),
                ("ann", "restart"),
            ];
            db.Runs.AddRange(
                runs.Select(
                    (r, i) =>
                        new RunRecord
                        {
                            Id = Guid.NewGuid(),
                            UserId = r.User,
                            ScriptId = r.Script,
                            QueuedAtUtc = start.AddMinutes(i),
                        }
                )
            );
            await db.SaveChangesAsync(ct);
        }

        var history = new RunHistory(
            Scopes,
            TestOptions.Create(),
            TimeProvider.System,
            NullLogger<RunHistory>.Instance
        );

        Assert.Equal(["restart", "info", "unlock"], await history.RecentScriptIdsAsync("ann"));
    }
}
