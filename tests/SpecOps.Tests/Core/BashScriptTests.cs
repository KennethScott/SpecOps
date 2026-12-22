using Microsoft.Extensions.Logging.Abstractions;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;
using SpecOps.Testing;

namespace SpecOps.Tests.Core;

/// <summary>Bash scripts run in this process; <see cref="WorkerBashScriptTests"/> runs them through the worker.</summary>
/// <remarks>Skipped where there's no bash (Git Bash on Windows), except on CI (see <see cref="TestBash"/>).</remarks>
public class BashScriptTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("specops-bash-");
    private readonly ScriptRunner _runner;

    public BashScriptTests()
        : this(worker: null) { }

    protected BashScriptTests(ScriptWorkerCommand? worker) =>
        _runner = new(
            TestOptions.Create(o => o.Runner.Bash = TestBash.Command),
            NullLogger<ScriptRunner>.Instance,
            worker: worker
        );

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _runner.Dispose();
            _folder.Delete(recursive: true);
        }
    }

    private ScriptRunRequest Script(
        string code,
        IReadOnlyDictionary<string, object>? parameters = null,
        TimeSpan? timeout = null
    )
    {
        TestBash.Require();
        var path = Path.Combine(_folder.FullName, $"script-{Guid.NewGuid():N}.sh");
        File.WriteAllText(path, ScriptText.NormalizeLineEndings(code));
        return new ScriptRunRequest
        {
            ScriptId = "sh",
            ScriptName = "Bash test",
            ScriptPath = path,
            Language = ScriptLanguages.FromPath(path),
            Parameters = parameters ?? new Dictionary<string, object>(),
            UserName = "tester",
            ClientIp = "127.0.0.1",
            Timeout = timeout,
        };
    }

    private static async Task<IReadOnlyList<OutputRecord>> CompleteAsync(ScriptRun run)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var records = new List<OutputRecord>();
        await foreach (var record in run.WatchAsync(cts.Token))
        {
            records.Add(record);
        }

        return records;
    }

    private static string[] Lines(IEnumerable<OutputRecord> records, OutputKind kind) =>
        [.. records.Where(r => r.Stream == kind).Select(r => r.Text)];

    private static readonly string[] TwoNames = ["web 01", "db01"];

    [Fact]
    public async Task A_multi_select_arrives_one_choice_per_line()
    {
        var run = _runner.Start(
            Script(
                "mapfile -t names <<< \"$PARAM_Names\"\necho \"${#names[@]}: ${names[0]}|${names[1]}\"",
                new Dictionary<string, object> { ["Names"] = TwoNames }
            )
        );

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(["2: web 01|db01"], Lines(records, OutputKind.Output));
    }

    [Fact]
    public async Task Passes_parameters_credentials_and_context_as_environment_variables()
    {
        var password = new System.Net.NetworkCredential("", "Pa55word!").SecurePassword;
        var run = _runner.Start(
            Script(
                """
                echo "$PARAM_Name x $((PARAM_Count + 1)) ratio=$PARAM_Ratio flag=$PARAM_Flag"
                echo "$PARAM_When $PARAM_Day $PARAM_At"
                echo "$PARAM_Account_USERNAME:$PARAM_Account_PASSWORD shown as $PARAM_Account"
                echo "user=$SPECOPS_USER ip=$SPECOPS_CLIENT_IP script=$SPECOPS_SCRIPT_ID"
                """,
                new Dictionary<string, object>
                {
                    ["Name"] = "Widget",
                    ["Count"] = 2,
                    ["Ratio"] = 0.25,
                    ["Flag"] = true,
                    ["When"] = new DateTime(2026, 12, 5, 9, 30, 0, DateTimeKind.Unspecified),
                    ["Day"] = new DateTime(2026, 12, 5, 0, 0, 0, DateTimeKind.Unspecified),
                    ["At"] = new TimeSpan(14, 5, 0),
                    ["Account"] = new System.Management.Automation.PSCredential("svc-account", password),
                }
            )
        );

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(
            [
                "Widget x 3 ratio=0.25 flag=true",
                "2026-12-05T09:30:00 2026-12-05 14:05:00",
                "svc-account:Pa55word! shown as svc-account",
                "user=tester ip=127.0.0.1 script=sh",
            ],
            Lines(records, OutputKind.Output)
        );
    }

    [Fact]
    public async Task Parameter_values_are_never_run_as_code()
    {
        var marker = Path.Combine(_folder.FullName, "pwned");
        var value = $"$(touch '{marker}'); `touch '{marker}'` & echo hacked";
        var run = _runner.Start(
            Script("echo \"Got: $PARAM_Text\"", new Dictionary<string, object> { ["Text"] = value })
        );

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal([$"Got: {value}"], Lines(records, OutputKind.Output));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Maps_helper_messages_and_stderr_to_streams()
    {
        var run = _runner.Start(
            Script(
                """
                source specops.sh
                echo plain
                warning "careful: \"quoted\" and a \\ backslash"
                verbose detail
                debug internals
                information fyi
                progress Copying "file 1" 50
                echo logged >&2
                """
            )
        );

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(["plain"], Lines(records, OutputKind.Output));
        Assert.Equal(["careful: \"quoted\" and a \\ backslash"], Lines(records, OutputKind.Warning));
        Assert.Equal(["detail"], Lines(records, OutputKind.Verbose));
        Assert.Equal(["internals"], Lines(records, OutputKind.Debug));
        Assert.Equal(["Copying: file 1 (50%)"], Lines(records, OutputKind.Progress));
        Assert.Equal(["fyi", "logged"], Lines(records, OutputKind.Information).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Reported_errors_complete_with_errors()
    {
        var run = _runner.Start(Script("source specops.sh\nerror 'one thing failed'\necho 'carried on'"));

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.CompletedWithErrors, run.Status);
        Assert.Equal(["one thing failed"], Lines(records, OutputKind.Error));
    }

    [Fact]
    public async Task Results_become_rows()
    {
        var run = _runner.Start(
            Script(
                """
                source specops.sh
                result --type File Name alpha Size 42
                result --type File '{"Name": "beta", "Size": null}'
                result Count 2
                """
            )
        );

        await CompleteAsync(run);

        var rows = run.Results();
        Assert.Equal(3, rows.Count);
        Assert.Equal("File", rows[0].TypeName);
        Assert.Equal(["Name", "Size"], rows[0].Columns);
        Assert.Equal("42", rows[0]["Size"]);
        Assert.Null(rows[1]["Size"]);
        Assert.Equal("Object", rows[2].TypeName);
        Assert.Equal("2", rows[2]["Count"]);
    }

    [Fact]
    public async Task A_non_zero_exit_code_fails_the_run()
    {
        var run = _runner.Start(Script("echo before\nexit 3"));

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Failed, run.Status);
        Assert.Contains("Exited with code 3.", Lines(records, OutputKind.Error));
    }

    [Fact]
    public async Task Cancel_stops_the_script()
    {
        var run = _runner.Start(Script("echo started\nsleep 30\necho 'too late'"));
        await foreach (var record in run.WatchAsync(TestContext.Current.CancellationToken))
        {
            if (record.Text == "started")
            {
                break;
            }
        }

        Assert.True(_runner.Cancel(run.Id));
        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Cancelled, run.Status);
        Assert.DoesNotContain("too late", Lines(records, OutputKind.Output));
    }

    [Fact]
    public async Task Timeout_stops_the_script()
    {
        var run = _runner.Start(Script("sleep 30", timeout: TimeSpan.FromSeconds(2)));

        await CompleteAsync(run);

        Assert.Equal(RunStatus.TimedOut, run.Status);
    }

    [Fact]
    public async Task Terminal_code_runs_as_bash_even_with_windows_line_endings()
    {
        TestBash.Require();
        var run = _runner.Start(
            new ScriptRunRequest
            {
                ScriptId = "terminal",
                ScriptName = "Terminal",
                Code = "x=6\r\necho $((x * 7))\r\n",
                Language = ScriptLanguage.Bash,
                UserName = "tester",
            }
        );

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(["42"], Lines(records, OutputKind.Output));
    }

    [Fact]
    public async Task A_missing_interpreter_fails_the_run_with_a_hint()
    {
        using var runner = new ScriptRunner(
            TestOptions.Create(o => o.Runner.Bash = "no-such-bash-interpreter"),
            NullLogger<ScriptRunner>.Instance
        );
        var path = Path.Combine(_folder.FullName, "missing.sh");
        File.WriteAllText(path, "echo hi");
        var run = runner.Start(
            new ScriptRunRequest
            {
                ScriptId = "sh",
                ScriptName = "Bash test",
                ScriptPath = path,
                Language = ScriptLanguage.Bash,
                UserName = "tester",
            }
        );

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Failed, run.Status);
        Assert.Contains(Lines(records, OutputKind.Error), l =>
            l.Contains("Bash interpreter", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task Choices_are_echoed_lines_with_optional_tab_separated_labels()
    {
        var result = await _runner.ListChoicesAsync(
            Script(
                """
                echo "web01"
                printf 'web02\tWeb server 2 (%s)\n' "$SPECOPS_USER"
                """
            ),
            TestContext.Current.CancellationToken
        );

        Assert.Null(result.Error);
        Assert.Equal(["web01", "web02"], result.Options.Select(o => o.Value));
        Assert.Equal("Web server 2 (tester)", result.Options[1].Label);
    }
}

/// <summary>Every <see cref="BashScriptTests"/> test again, through the script worker.</summary>
public sealed class WorkerBashScriptTests : BashScriptTests
{
    public WorkerBashScriptTests()
        : base(SpecOps.Web.Infrastructure.ScriptWorkerSetup.Command()) { }
}
