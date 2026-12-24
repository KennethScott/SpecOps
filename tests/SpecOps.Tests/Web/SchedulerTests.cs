using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SpecOps.Core.Configuration;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;
using SpecOps.Core.Security;
using SpecOps.Data;
using SpecOps.Web.Services;

namespace SpecOps.Tests.Web;

/// <summary>Scheduled runs: when they start, what's remembered about them, and alerts when they fail.</summary>
public sealed class SchedulerTests : IDisposable
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2027, 1, 4, 1, 59, 58, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Stands in for the webhook.</summary>
    private sealed class Webhook : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Received { get; } = [];

        public HttpStatusCode Answer { get; set; } = HttpStatusCode.OK;

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Received.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new HttpResponseMessage(Answer);
        }
    }

    private readonly string _database = Path.Combine(Path.GetTempPath(), $"specops-scheduler-{Guid.NewGuid():N}.db");
    private readonly DirectoryInfo _scripts = Directory.CreateTempSubdirectory("specops-scheduler-tests-");
    private readonly Clock _clock = new();
    private readonly Webhook _webhook = new();
    private readonly ServiceProvider _services;
    private readonly IOptionsMonitor<SpecOpsOptions> _options;
    private readonly ScriptRunner _runner;
    private readonly Scheduler _scheduler;
    private readonly ScheduleDefinition _nightly = new()
    {
        Id = "nightly",
        Name = "Nightly",
        ScriptId = "report",
        Cron = "0 2 * * *",
        TimeZone = "UTC",
        Parameters = { ["Text"] = "hello" },
    };

    public SchedulerTests()
    {
        _services = new ServiceCollection()
            .AddDbContext<SpecOpsDbContext>(o => o.UseSqlite($"Data Source={_database}"))
            .BuildServiceProvider();
        using (var scope = _services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<SpecOpsDbContext>().Database.EnsureCreated();
        }

        File.WriteAllText(
            Path.Combine(_scripts.FullName, "report.ps1"),
            """
            param([string]$Text)
            if ($Text -eq 'fail') { throw 'The report server is down' }
            if ($Text -eq 'wait') { Start-Sleep -Seconds 60 }
            "$Text from $($SpecOps.User)"
            """
        );
        _options = TestOptions.Create(o =>
        {
            o.ScriptsRoot = _scripts.FullName;
            o.Scripts.Add(
                new ScriptDefinition
                {
                    Id = "report",
                    Name = "Report",
                    CategoryId = "reports",
                    Path = "report.ps1",
                    Parameters = [new ScriptParameterDefinition { Name = "Text", Required = true }],
                }
            );
            o.Schedules.Add(_nightly);
        });
        _runner = new ScriptRunner(_options, NullLogger<ScriptRunner>.Instance);
        _scheduler = NewScheduler();
    }

    public void Dispose()
    {
        _scheduler.Dispose();
        _runner.Dispose();
        _services.Dispose();
        _webhook.Dispose();
        SqliteConnection.ClearAllPools();
        File.Delete(_database);
        _scripts.Delete(recursive: true);
    }

    /// <summary>A second one stands for SpecOps after a restart.</summary>
    private Scheduler NewScheduler()
    {
        var scopes = _services.GetRequiredService<IServiceScopeFactory>();
        var authorizer = new SpecOpsAuthorizer(_options);
        var audit = new AuditLog(scopes, NullLogger<AuditLog>.Instance);
        var service = new ScriptService(
            new ConfigurationScriptCatalog(_options),
            authorizer,
            _runner,
            audit,
            new RunHistory(scopes, _options, TimeProvider.System, NullLogger<RunHistory>.Instance),
            new CredentialVault(scopes, new EphemeralDataProtectionProvider(), authorizer, audit, TimeProvider.System)
        );
        return new Scheduler(
            _options,
            service,
            Alerts("https://hooks.example.com/abc"),
            audit,
            authorizer,
            scopes,
            _clock,
            NullLogger<Scheduler>.Instance
        );
    }

    private FailureAlerts Alerts(string webhook)
    {
        var settings = new AlertSettings { WebhookUrl = new Uri(webhook), SiteUrl = new Uri("https://specops.test/") };
        return new FailureAlerts(
            new TestOptions<AlertSettings>(settings),
            _webhook,
            NullLogger<FailureAlerts>.Instance
        );
    }

    private async Task CheckAtAsync(Scheduler scheduler, DateTimeOffset now)
    {
        _clock.Now = now;
        await scheduler.CheckAsync();
    }

    private static DateTimeOffset January(int day, int hour, int minute = 0) =>
        new(2027, 1, day, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public async Task Runs_when_due_and_remembers_how_it_went()
    {
        await _scheduler.CheckAsync();
        Assert.Empty(_runner.Runs);

        await CheckAtAsync(_scheduler, January(4, 2));
        await CheckAtAsync(_scheduler, January(4, 2, 1));
        await _scheduler.WhenIdleAsync();

        var run = Assert.Single(_runner.Runs);
        Assert.Equal("Schedule: Nightly", run.UserName);
        Assert.StartsWith(RunFilter.ScheduleUserPrefix, run.UserId, StringComparison.Ordinal);
        Assert.Contains(run.Snapshot(), r => r.Text == "hello from Schedule: Nightly");
        var state = (await _scheduler.GetStatesAsync())["nightly"];
        Assert.Equal((run.Id, "Succeeded", null), (state.LastRunId, state.LastStatus, state.LastProblem));
        Assert.Empty(_webhook.Received);
    }

    [Fact]
    public async Task Schedules_that_are_off_dont_run()
    {
        _nightly.Enabled = false;
        await _scheduler.CheckAsync();
        await CheckAtAsync(_scheduler, January(4, 2));
        Assert.Empty(_runner.Runs);

        // Turning it on doesn't make up for the time it was off.
        _nightly.Enabled = true;
        _nightly.RunIfMissed = true;
        await CheckAtAsync(_scheduler, January(4, 3));
        Assert.Empty(_runner.Runs);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public async Task A_run_missed_while_stopped_happens_once_only_if_asked(bool runIfMissed, int runs)
    {
        _nightly.RunIfMissed = runIfMissed;
        await _scheduler.CheckAsync();

        // Stopped for three nights.
        using var restarted = NewScheduler();
        await CheckAtAsync(restarted, January(7, 9));
        await CheckAtAsync(restarted, January(7, 10));
        await restarted.WhenIdleAsync();

        Assert.Equal(runs, _runner.Runs.Count);
    }

    [Fact]
    public async Task A_failed_run_sends_an_alert_unless_its_turned_off()
    {
        _nightly.Parameters["Text"] = "fail";
        await _scheduler.CheckAsync();
        await CheckAtAsync(_scheduler, January(4, 2));
        await _scheduler.WhenIdleAsync();

        var alert = Assert.Single(_webhook.Received);
        Assert.Contains("Nightly", alert, StringComparison.Ordinal);
        Assert.Contains("The report server is down", alert, StringComparison.Ordinal);
        Assert.Contains($"https://specops.test/runs/{_runner.Runs.Single().Id}", alert, StringComparison.Ordinal);

        _nightly.AlertOnFailure = false;
        await CheckAtAsync(_scheduler, January(5, 2));
        await _scheduler.WhenIdleAsync();
        Assert.Equal(2, _runner.Runs.Count);
        Assert.Single(_webhook.Received);
    }

    [Fact]
    public async Task A_schedule_that_cant_start_says_why()
    {
        _nightly.Parameters.Clear();
        await _scheduler.CheckAsync();
        await CheckAtAsync(_scheduler, January(4, 2));

        var state = (await _scheduler.GetStatesAsync())["nightly"];
        Assert.Null(state.LastRunId);
        Assert.Equal("Text: Required.", state.LastProblem);
        Assert.Contains("Text: Required.", Assert.Single(_webhook.Received), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_is_skipped_while_the_previous_one_is_going()
    {
        _nightly.Parameters["Text"] = "wait";
        await _scheduler.CheckAsync();
        await CheckAtAsync(_scheduler, January(4, 2));
        Assert.True(_scheduler.IsActive("nightly"));

        await CheckAtAsync(_scheduler, January(5, 2));

        var run = Assert.Single(_runner.Runs);
        Assert.Contains(
            "Skipped",
            (await _scheduler.GetStatesAsync())["nightly"].LastProblem,
            StringComparison.Ordinal
        );
        _runner.Cancel(run.Id);
        await _scheduler.WhenIdleAsync();
        Assert.False(_scheduler.IsActive("nightly"));
        Assert.Equal("Cancelled", (await _scheduler.GetStatesAsync())["nightly"].LastStatus);
        Assert.Empty(_webhook.Received);
    }

    [Fact]
    public async Task Only_admins_can_run_a_schedule_now()
    {
        ClaimsPrincipal User(string role) => new(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "test"));

        Assert.NotNull(await _scheduler.RunNowAsync(User("HelpDesk"), "nightly"));
        Assert.Empty(_runner.Runs);
        Assert.Null(await _scheduler.RunNowAsync(User(SpecOpsAuthorizer.AdminRole), "nightly"));
        await _scheduler.WhenIdleAsync();
        Assert.Single(_runner.Runs);
    }

    [Theory]
    [InlineData("https://hooks.slack.com/services/x", "{\"text\":\"Title\\nDetails\"}")]
    [InlineData("https://prod-1.westus.logic.azure.com/workflows/x", "AdaptiveCard")]
    [InlineData("https://notslack.com/x", "\"title\":\"Title\"")]
    public async Task Alerts_suit_where_they_go(string address, string expected)
    {
        Assert.Null(await Alerts(address).SendAsync(new FailureAlert("Title", "Details", null)));

        Assert.Contains(expected, Assert.Single(_webhook.Received), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_alert_is_reported_not_thrown()
    {
        _webhook.Answer = HttpStatusCode.NotFound;

        var problem = await Alerts("https://hooks.example.com/secret").SendAsync(new FailureAlert("T", "D", null));

        Assert.Contains("404", problem, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", problem, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Alerts_can_go_by_email()
    {
        using var server = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var received = ReceiveMailAsync(server);
        var settings = new AlertSettings
        {
            Email = new AlertEmailSettings
            {
                Host = "127.0.0.1",
                Port = ((IPEndPoint)server.LocalEndpoint).Port,
                From = "specops@contoso.com",
                To = ["servicedesk@contoso.com"],
            },
        };

        var alerts = new FailureAlerts(
            new TestOptions<AlertSettings>(settings),
            _webhook,
            NullLogger<FailureAlerts>.Instance
        );
        Assert.Null(await alerts.SendAsync(new FailureAlert("Nightly failed", "The server is down", null)));

        var mail = await received;
        Assert.Contains("RCPT TO:<servicedesk@contoso.com>", mail, StringComparison.Ordinal);
        Assert.Contains("Subject: [SpecOps] Nightly failed", mail, StringComparison.Ordinal);
        Assert.Contains("The server is down", mail, StringComparison.Ordinal);
        Assert.Empty(_webhook.Received);
    }

    /// <summary>Just enough of a mail server to accept one message; returns everything it was sent.</summary>
    private static async Task<string> ReceiveMailAsync(System.Net.Sockets.TcpListener server)
    {
        using var client = await server.AcceptTcpClientAsync();
        using var reader = new StreamReader(client.GetStream());
        await using var writer = new StreamWriter(client.GetStream()) { NewLine = "\r\n", AutoFlush = true };
        var received = new System.Text.StringBuilder();
        var inMessage = false;
        await writer.WriteLineAsync("220 test");
        while (await reader.ReadLineAsync() is { } line)
        {
            received.AppendLine(line);
            if (inMessage && line != ".")
            {
                continue;
            }

            inMessage = line == "DATA";
            await writer.WriteLineAsync(
                inMessage ? "354 go on"
                : line == "QUIT" ? "221 bye"
                : "250 ok"
            );
            if (line is "." or "QUIT")
            {
                break;
            }
        }

        return received.ToString();
    }
}
