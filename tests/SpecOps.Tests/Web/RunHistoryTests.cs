using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SpecOps.Core.Configuration;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;
using SpecOps.Core.Security;
using SpecOps.Data;
using SpecOps.Web.Services;

namespace SpecOps.Tests.Web;

/// <summary>Runs saved to the database: written by the runner, read back by the pages, cleaned up by retention.</summary>
public sealed class RunHistoryTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _services;
    private readonly TestOptions<SpecOpsOptions> _options = TestOptions.Create();
    private readonly RunHistory _history;

    public RunHistoryTests()
    {
        _connection.Open();
        _services = new ServiceCollection()
            .AddDbContext<SpecOpsDbContext>(o => o.UseSqlite(_connection))
            .BuildServiceProvider();
        using (var scope = _services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>().Database.EnsureCreated();
        }

        _history = new RunHistory(Scopes, _options, TimeProvider.System, NullLogger<RunHistory>.Instance);
    }

    private IServiceScopeFactory Scopes => _services.GetRequiredService<IServiceScopeFactory>();

    public void Dispose()
    {
        _services.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task A_finished_run_is_stored_with_its_output_and_results()
    {
        var ct = TestContext.Current.CancellationToken;
        var runner = new ScriptRunner(_options, NullLogger<ScriptRunner>.Instance, history: _history);
        var run = runner.Start(
            new ScriptRunRequest
            {
                ScriptId = "terminal",
                ScriptName = "Terminal",
                Code = "Write-Warning 'careful'; [pscustomobject]@{ Name = 'alpha'; Size = 1 }",
                UserName = "admin@contoso.com",
                UserId = "user-1",
                ClientIp = "10.0.0.5",
            }
        );
        await foreach (var _ in run.WatchAsync(ct)) { }

        // Waits for the final history write, then the runner (and its memory) is gone.
        await runner.StopAsync(ct);
        runner.Dispose();

        var stored = await _history.FindAsync(run.Id);
        Assert.NotNull(stored);
        Assert.Equal(RunStatus.Succeeded, stored.Status);
        Assert.Equal("admin@contoso.com", stored.UserName);
        Assert.Equal("10.0.0.5", stored.ClientIp);
        Assert.Equal(run.Code, stored.Code);
        Assert.Equal(1, stored.WarningCount);
        Assert.Contains(stored.Output, r => r.Stream == OutputKind.Warning && r.Text == "careful");
        var row = Assert.Single(stored.Results);
        Assert.Equal("alpha", row["Name"]);

        var reopened = ScriptRun.FromSnapshot(stored);
        Assert.True(reopened.IsFinished);
        Assert.Equal(run.Snapshot().Select(r => r.Text), reopened.Snapshot().Select(r => r.Text));
        Assert.Equal(1, reopened.ResultCount);
    }

    [Fact]
    public async Task Runs_cut_off_by_a_restart_are_marked_interrupted()
    {
        var queuedAt = DateTime.UtcNow.AddMinutes(-5);
        await AddAsync(Record("user-1", queuedAt, status: RunStatus.Running));

        Assert.Equal(1, await _history.MarkInterruptedAsync());

        var stored = (await _history.ListAsync(null, 10)).Single();
        Assert.Equal(RunStatus.Interrupted, stored.Status);
        var snapshot = await _history.FindAsync(stored.Id);
        Assert.Contains("wasn't saved", Assert.Single(snapshot!.Output).Text, StringComparison.Ordinal);
        Assert.Equal(0, await _history.MarkInterruptedAsync());
    }

    [Fact]
    public async Task Cleanup_deletes_finished_runs_past_retention()
    {
        _options.Update(o => o.Runner.HistoryRetention = TimeSpan.FromDays(30));
        var old = DateTime.UtcNow.AddDays(-31);
        await AddAsync(
            Record("user-1", old),
            Record("user-1", old, status: RunStatus.Running),
            Record("user-1", DateTime.UtcNow.AddDays(-29))
        );

        Assert.Equal(1, await _history.PruneAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, (await _history.ListAsync(null, 10)).Count);
    }

    [Fact]
    public async Task Users_see_their_own_history_and_admins_see_everyones()
    {
        await AddAsync(
            Record("user-1", DateTime.UtcNow.AddMinutes(-2)),
            Record("user-2", DateTime.UtcNow.AddMinutes(-1))
        );
        using var runner = new ScriptRunner(_options, NullLogger<ScriptRunner>.Instance, history: _history);
        var service = Service(runner);

        var mine = await service.GetRunsAsync(User("user-1"), 10);
        var all = await service.GetRunsAsync(User("user-9", SpecOpsAuthorizer.AdminRole), 10);

        var only = Assert.Single(mine);
        Assert.NotNull(await service.FindRunAsync(User("user-1"), only.Id));
        Assert.Null(await service.FindRunAsync(User("user-2"), only.Id));
        Assert.Equal(["user-2", "user-1"], all.Select(r => r.UserName));
    }

    [Fact]
    public async Task Admins_can_delete_a_finished_run_but_not_an_active_one()
    {
        var finished = Record("user-1", DateTime.UtcNow.AddMinutes(-2));
        var running = Record("user-1", DateTime.UtcNow.AddMinutes(-1), status: RunStatus.Running);
        await AddAsync(finished, running);
        using var runner = new ScriptRunner(_options, NullLogger<ScriptRunner>.Instance, history: _history);
        var service = Service(runner);
        var admin = User("admin-1", SpecOpsAuthorizer.AdminRole);

        Assert.False(await service.DeleteRunAsync(User("user-1"), finished.Id));
        Assert.False(await service.DeleteRunAsync(admin, running.Id));
        Assert.True(await service.DeleteRunAsync(admin, finished.Id));
        Assert.False(await service.DeleteRunAsync(admin, finished.Id));

        Assert.Null(await _history.FindAsync(finished.Id));
        Assert.NotNull(await _history.FindAsync(running.Id));
        Assert.Contains(await AuditActionsAsync(), a => a == AuditActions.RunDeleted);
    }

    [Fact]
    public async Task Clearing_history_deletes_old_or_all_finished_runs_and_keeps_active_ones()
    {
        var old = Record("user-1", DateTime.UtcNow.AddDays(-40));
        var recent = Record("user-2", DateTime.UtcNow.AddDays(-1));
        var running = Record("user-1", DateTime.UtcNow.AddDays(-50), status: RunStatus.Running);
        await AddAsync(old, recent, running);
        using var runner = new ScriptRunner(_options, NullLogger<ScriptRunner>.Instance, history: _history);
        var service = Service(runner);
        var admin = User("admin-1", SpecOpsAuthorizer.AdminRole);

        Assert.Null(await service.ClearHistoryAsync(User("user-1"), null));
        Assert.Equal(1, await service.ClearHistoryAsync(admin, TimeSpan.FromDays(30)));
        Assert.Equal(
            new[] { recent.Id, running.Id }.Order(),
            (await _history.ListAsync(null, 10)).Select(r => r.Id).Order()
        );

        Assert.Equal(1, await service.ClearHistoryAsync(admin, null));
        Assert.Equal(running.Id, Assert.Single(await _history.ListAsync(null, 10)).Id);
        Assert.Equal(2, (await AuditActionsAsync()).Count(a => a == AuditActions.RunsCleared));
    }

    [Fact]
    public async Task Deleting_a_run_also_removes_it_from_the_runners_memory()
    {
        var ct = TestContext.Current.CancellationToken;
        using var runner = new ScriptRunner(_options, NullLogger<ScriptRunner>.Instance, history: _history);
        var service = Service(runner);
        var admin = User("admin-1", SpecOpsAuthorizer.AdminRole);
        var run = runner.Start(
            new ScriptRunRequest
            {
                ScriptId = "terminal",
                ScriptName = "Terminal",
                Code = "'hello'",
                UserName = "admin-1",
                UserId = "admin-1",
            }
        );
        await foreach (var _ in run.WatchAsync(ct)) { }
        while (runner.IsActive(run.Id))
        {
            await Task.Delay(10, ct);
        }

        Assert.True(await service.DeleteRunAsync(admin, run.Id));
        Assert.Null(runner.Find(run.Id));
        Assert.Null(await service.FindRunAsync(admin, run.Id));
    }

    [Fact]
    public async Task A_runs_files_go_with_it_and_cleanup_removes_files_of_runs_no_longer_in_history()
    {
        var kept = Record("user-1", DateTime.UtcNow.AddMinutes(-2));
        var deleted = Record("user-1", DateTime.UtcNow.AddMinutes(-1));
        var orphan = Guid.NewGuid();
        await AddAsync(kept, deleted);
        var root = Directory.CreateTempSubdirectory("specops-run-files-");
        try
        {
            var outputs = new RunOutputs(root.FullName);
            using var runner = new ScriptRunner(_options, NullLogger<ScriptRunner>.Instance, history: _history);
            var files = new RunFiles(outputs, _history, runner, NullLogger<RunFiles>.Instance);
            var service = Service(runner, files);
            foreach (var id in new[] { kept.Id, deleted.Id, orphan })
            {
                Directory.CreateDirectory(outputs.FolderFor(id));
                await File.WriteAllTextAsync(
                    Path.Combine(outputs.FolderFor(id), "report.csv"),
                    "a,b",
                    TestContext.Current.CancellationToken
                );
            }

            Directory.CreateDirectory(Path.Combine(root.FullName, "not-a-run"));

            Assert.True(await service.DeleteRunAsync(User("admin-1", SpecOpsAuthorizer.AdminRole), deleted.Id));
            Assert.False(Directory.Exists(outputs.FolderFor(deleted.Id)));

            Assert.Equal(1, await files.DeleteOrphansAsync(TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(outputs.FolderFor(orphan)));
            Assert.True(Directory.Exists(Path.Combine(root.FullName, "not-a-run")));
            Assert.Equal("report.csv", Assert.Single(files.List(kept.Id)).Path);
            Assert.Null(files.Open(kept.Id, "../not-a-run"));
            Assert.Null(files.Open(kept.Id, root.FullName));
            await using var stream = files.Open(kept.Id, "report.csv");
            Assert.NotNull(stream);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private ScriptService Service(IScriptRunner runner, RunFiles? files = null) =>
        new(
            new ConfigurationScriptCatalog(_options),
            new SpecOpsAuthorizer(_options),
            runner,
            new AuditLog(Scopes, NullLogger<AuditLog>.Instance),
            _history,
            new CredentialVault(
                Scopes,
                new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(),
                new SpecOpsAuthorizer(_options),
                new AuditLog(Scopes, NullLogger<AuditLog>.Instance),
                TimeProvider.System
            ),
            files
        );

    private async Task<List<string>> AuditActionsAsync()
    {
        await using var scope = Scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        return await db.AuditEvents.Select(e => e.Action).ToListAsync();
    }

    private async Task AddAsync(params RunRecord[] records)
    {
        await using var scope = Scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>();
        db.Runs.AddRange(records);
        await db.SaveChangesAsync();
    }

    private static RunRecord Record(string userId, DateTime queuedAt, RunStatus status = RunStatus.Succeeded) =>
        new()
        {
            Id = Guid.NewGuid(),
            ScriptId = "demo",
            ScriptName = "Demo",
            UserId = userId,
            UserName = userId,
            QueuedAtUtc = queuedAt,
            StartedAtUtc = queuedAt,
            EndedAtUtc = status is RunStatus.Running ? null : queuedAt.AddSeconds(3),
            Status = status.ToString(),
            OutputJson = "[]",
        };

    private static ClaimsPrincipal User(string id, params string[] roles) =>
        new(
            new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, id), .. roles.Select(r => new Claim(ClaimTypes.Role, r))],
                "test"
            )
        );
}
