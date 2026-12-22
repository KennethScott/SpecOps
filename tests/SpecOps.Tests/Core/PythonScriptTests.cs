using Microsoft.Extensions.Logging.Abstractions;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;
using SpecOps.Testing;

namespace SpecOps.Tests.Core;

/// <summary>Python scripts run in this process; <see cref="WorkerPythonScriptTests"/> runs them through the worker.</summary>
/// <remarks>Skipped where Python 3 isn't installed, except on CI (see <see cref="TestPython"/>).</remarks>
public class PythonScriptTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("specops-python-");
    private readonly ScriptRunner _runner;

    public PythonScriptTests()
        : this(worker: null) { }

    protected PythonScriptTests(ScriptWorkerCommand? worker) =>
        _runner = new(
            TestOptions.Create(o => o.Runner.Python = TestPython.Command),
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
        TestPython.Require();
        var path = Path.Combine(_folder.FullName, $"script-{Guid.NewGuid():N}.py");
        File.WriteAllText(path, code);
        return new ScriptRunRequest
        {
            ScriptId = "py",
            ScriptName = "Python test",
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
    public async Task A_multi_select_arrives_as_a_list()
    {
        var run = _runner.Start(
            Script(
                "from specops import params\nprint(type(params.Names).__name__, len(params.Names), '|'.join(params.Names))",
                new Dictionary<string, object> { ["Names"] = TwoNames }
            )
        );

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(["list 2 web 01|db01"], Lines(records, OutputKind.Output));
    }

    [Fact]
    public async Task Passes_typed_parameters_credentials_and_context()
    {
        var password = new System.Net.NetworkCredential("", "Pa55word!").SecurePassword;
        var run = _runner.Start(
            Script(
                """
                from specops import params, context
                print(f"{params.Name} x {params.Count + 1} ratio={params.Ratio} flag={params.Flag}")
                print(params.When.isoformat(), params.At.isoformat())
                print(f"{params.Account.username}:{params.Account.password} shown as {params.Account}")
                print(f"user={context.user} ip={context.client_ip} script={context.script_id}")
                """,
                new Dictionary<string, object>
                {
                    ["Name"] = "Widget",
                    ["Count"] = 2,
                    ["Ratio"] = 0.25,
                    ["Flag"] = true,
                    ["When"] = new DateTime(2026, 12, 5, 9, 30, 0, DateTimeKind.Unspecified),
                    ["At"] = new TimeSpan(14, 5, 0),
                    ["Account"] = new System.Management.Automation.PSCredential("svc-account", password),
                }
            )
        );

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(
            [
                "Widget x 3 ratio=0.25 flag=True",
                "2026-12-05T09:30:00 14:05:00",
                "svc-account:Pa55word! shown as svc-account",
                "user=tester ip=127.0.0.1 script=py",
            ],
            Lines(records, OutputKind.Output)
        );
        Assert.Equal("svc-account", run.Parameters["Account"]);
    }

    [Fact]
    public async Task Maps_helper_messages_and_stderr_to_streams()
    {
        var run = _runner.Start(
            Script(
                """
                import sys
                from specops import warning, verbose, debug, information, progress
                print("plain")
                warning("careful")
                verbose("detail")
                debug("internals")
                information("fyi")
                progress("Copying", "file 1", 50)
                print("logged", file=sys.stderr)
                """
            )
        );

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(["plain"], Lines(records, OutputKind.Output));
        Assert.Equal(["careful"], Lines(records, OutputKind.Warning));
        Assert.Equal(["detail"], Lines(records, OutputKind.Verbose));
        Assert.Equal(["internals"], Lines(records, OutputKind.Debug));
        Assert.Equal(["Copying: file 1 (50%)"], Lines(records, OutputKind.Progress));
        Assert.Equal(["fyi", "logged"], Lines(records, OutputKind.Information).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Reported_errors_complete_with_errors()
    {
        var run = _runner.Start(Script("from specops import error\nerror('one thing failed')\nprint('carried on')"));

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
                from specops import result
                result([{"Name": "alpha", "Size": 42}, {"Name": "beta", "Size": None}], type_name="File")
                result({"Count": 2})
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
        var run = _runner.Start(Script("import sys\nprint('before')\nsys.exit(3)"));

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Failed, run.Status);
        Assert.Contains("Exited with code 3.", Lines(records, OutputKind.Error));
    }

    [Fact]
    public async Task An_uncaught_exception_fails_the_run_with_its_traceback()
    {
        var run = _runner.Start(Script("raise ValueError('boom')"));

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Failed, run.Status);
        Assert.Contains(Lines(records, OutputKind.Information), l =>
            l.Contains("ValueError: boom", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task Cancel_stops_the_script()
    {
        var run = _runner.Start(Script("import time\nprint('started', flush=True)\ntime.sleep(30)\nprint('too late')"));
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
        var run = _runner.Start(Script("import time\ntime.sleep(30)", timeout: TimeSpan.FromSeconds(2)));

        await CompleteAsync(run);

        Assert.Equal(RunStatus.TimedOut, run.Status);
    }

    [Fact]
    public async Task Terminal_code_runs_as_python()
    {
        TestPython.Require();
        var run = _runner.Start(
            new ScriptRunRequest
            {
                ScriptId = "terminal",
                ScriptName = "Terminal",
                Code = "print(6 * 7)",
                Language = ScriptLanguage.Python,
                UserName = "tester",
            }
        );

        Assert.Equal(["42"], Lines(await CompleteAsync(run), OutputKind.Output));
    }

    [Fact]
    public async Task A_missing_interpreter_fails_the_run_with_a_hint()
    {
        using var runner = new ScriptRunner(
            TestOptions.Create(o => o.Runner.Python = "no-such-python-interpreter"),
            NullLogger<ScriptRunner>.Instance
        );
        var path = Path.Combine(_folder.FullName, "missing.py");
        File.WriteAllText(path, "print('hi')");
        var run = runner.Start(
            new ScriptRunRequest
            {
                ScriptId = "py",
                ScriptName = "Python test",
                ScriptPath = path,
                Language = ScriptLanguage.Python,
                UserName = "tester",
            }
        );

        var records = await CompleteAsync(run);

        Assert.Equal(RunStatus.Failed, run.Status);
        Assert.Contains(Lines(records, OutputKind.Error), l =>
            l.Contains("Python interpreter", StringComparison.Ordinal)
        );
    }

    [Fact]
    public async Task Choices_are_printed_lines_or_result_rows_with_a_value()
    {
        var printed = await _runner.ListChoicesAsync(
            Script("print('alpha')\nprint('beta\\tBeta')"),
            TestContext.Current.CancellationToken
        );
        var rows = await _runner.ListChoicesAsync(
            Script(
                """
                from specops import result
                print("ignored when there are rows with a Value")
                result([{"Value": "a", "Label": "Alpha"}, {"Value": "b"}])
                """
            ),
            TestContext.Current.CancellationToken
        );

        Assert.Equal(["alpha", "beta"], printed.Options.Select(o => o.Value));
        Assert.Equal("Beta", printed.Options[1].Label);
        Assert.Equal(["a", "b"], rows.Options.Select(o => o.Value));
        Assert.Equal(["Alpha", "b"], rows.Options.Select(o => o.DisplayLabel));
    }
}

/// <summary>Every <see cref="PythonScriptTests"/> test again, through the script worker.</summary>
public sealed class WorkerPythonScriptTests : PythonScriptTests
{
    public WorkerPythonScriptTests()
        : base(SpecOps.Web.Infrastructure.ScriptWorkerSetup.Command()) { }
}
