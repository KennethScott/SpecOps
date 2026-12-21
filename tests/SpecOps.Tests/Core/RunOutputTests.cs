using Microsoft.Extensions.Logging.Abstractions;
using SpecOps.Core.Execution;
using SpecOps.Core.Scripts;
using SpecOps.Testing;

namespace SpecOps.Tests.Core;

/// <summary>Files scripts leave in their run's output folder, in each language.</summary>
public sealed class RunOutputTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("specops-outputs-");
    private readonly DirectoryInfo _scripts = Directory.CreateTempSubdirectory("specops-output-scripts-");
    private readonly RunOutputs _outputs;

    public RunOutputTests() => _outputs = new RunOutputs(_root.FullName);

    public void Dispose()
    {
        _root.Delete(recursive: true);
        _scripts.Delete(recursive: true);
    }

    private ScriptRunner Runner(int maxMegabytes = 100) =>
        new(
            TestOptions.Create(o =>
            {
                o.Runner.Python = TestPython.Command;
                o.Runner.Bash = TestBash.Command;
                o.Runner.MaxOutputFilesMegabytes = maxMegabytes;
            }),
            NullLogger<ScriptRunner>.Instance,
            outputs: _outputs
        );

    private async Task<(ScriptRun Run, List<OutputRecord> Records)> RunAsync(
        ScriptRunner runner,
        string extension,
        string code
    )
    {
        var path = Path.Combine(_scripts.FullName, $"script-{Guid.NewGuid():N}{extension}");
        await File.WriteAllTextAsync(
            path,
            ScriptText.NormalizeLineEndings(code),
            TestContext.Current.CancellationToken
        );
        var run = runner.Start(
            new ScriptRunRequest
            {
                ScriptId = "files",
                ScriptName = "Files",
                ScriptPath = path,
                Language = ScriptLanguages.FromPath(path),
                UserName = "tester",
            }
        );
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var records = new List<OutputRecord>();
        await foreach (var record in run.WatchAsync(cts.Token))
        {
            records.Add(record);
        }

        return (run, records);
    }

    private string[] Files(Guid runId)
    {
        var folder = _outputs.FolderFor(runId);
        return Directory.Exists(folder)
            ?
            [
                .. Directory
                    .EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(folder, f).Replace('\\', '/'))
                    .Order(StringComparer.Ordinal),
            ]
            : [];
    }

    [Fact]
    public async Task PowerShell_scripts_write_to_SpecOps_OutputPath()
    {
        using var runner = Runner();

        var (run, _) = await RunAsync(
            runner,
            ".ps1",
            """
            'hello' | Set-Content (Join-Path $SpecOps.OutputPath 'hello.txt')
            New-Item -ItemType Directory (Join-Path $SpecOps.OutputPath 'logs') | Out-Null
            'detail' | Set-Content (Join-Path $SpecOps.OutputPath 'logs/detail.log')
            """
        );

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(["hello.txt", "logs/detail.log"], Files(run.Id));
    }

    [Fact]
    public async Task Python_scripts_write_to_context_output_dir()
    {
        TestPython.Require();
        using var runner = Runner();

        var (run, _) = await RunAsync(
            runner,
            ".py",
            """
            import os
            from specops import context
            with open(os.path.join(context.output_dir, "report.csv"), "w") as f:
                f.write("a,b\n1,2\n")
            """
        );

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(["report.csv"], Files(run.Id));
    }

    [Fact]
    public async Task Bash_scripts_write_to_SPECOPS_OUTPUT_DIR()
    {
        TestBash.Require();
        using var runner = Runner();

        var (run, _) = await RunAsync(runner, ".sh", "echo hi > \"$SPECOPS_OUTPUT_DIR/out.txt\"");

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.Equal(["out.txt"], Files(run.Id));
    }

    [Fact]
    public async Task A_run_that_writes_no_files_leaves_no_folder()
    {
        using var runner = Runner();

        var (run, _) = await RunAsync(runner, ".ps1", "'nothing to see'");

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.False(Directory.Exists(_outputs.FolderFor(run.Id)));
    }

    [Fact]
    public async Task Files_past_the_size_limit_are_removed_with_a_warning()
    {
        using var runner = Runner(maxMegabytes: 1);

        var (run, records) = await RunAsync(
            runner,
            ".ps1",
            """
            $bytes = [byte[]]::new(600KB)
            [IO.File]::WriteAllBytes((Join-Path $SpecOps.OutputPath 'a.bin'), $bytes)
            [IO.File]::WriteAllBytes((Join-Path $SpecOps.OutputPath 'b.bin'), $bytes)
            [IO.File]::WriteAllBytes((Join-Path $SpecOps.OutputPath 'c.txt'), [byte[]]::new(10))
            """
        );

        Assert.Equal(["a.bin"], Files(run.Id));
        var warning = Assert.Single(records, r => r.Stream == OutputKind.Warning);
        Assert.Contains("removed b.bin, c.txt", warning.Text, StringComparison.Ordinal);
    }
}
