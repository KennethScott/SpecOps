using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SpecOps.Core.Scripts;

namespace SpecOps.Core.Execution;

/// <summary>Picks the executor for the script's language.</summary>
internal sealed class LocalExecutor : IScriptExecutor
{
    private readonly PowerShellExecutor _powerShell;
    private readonly PythonExecutor _python;
    private readonly BashExecutor _bash;

    public LocalExecutor(ILogger logger, TimeProvider time)
    {
        _powerShell = new PowerShellExecutor(logger, time);
        _python = new PythonExecutor(logger, time);
        _bash = new BashExecutor(logger, time);
    }

    public Task ExecuteAsync(Guid runId, ScriptRunRequest request, ExecutionSettings settings, IRunReporter run) =>
        request.Language switch
        {
            ScriptLanguage.Python => _python.ExecuteAsync(runId, request, settings, run),
            ScriptLanguage.Bash => _bash.ExecuteAsync(runId, request, settings, run),
            _ => _powerShell.ExecuteAsync(runId, request, settings, run),
        };

    public void Dispose() => _powerShell.Dispose();
}

/// <summary>
/// Runs a script as its own process (Python, Bash). stdout is Output, except lines a SpecOps helper marks as warnings,
/// results etc.; stderr is Information. The exit code decides whether the run failed. Cancelling or timing out kills
/// the process and everything it started.
/// </summary>
internal abstract partial class ProcessExecutor : IScriptExecutor
{
    /// <summary>Lines starting with this go to SpecOps instead of Output (the record separator never appears in text).</summary>
    internal const string Marker = "\u001eSPECOPS ";

    protected static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly ILogger _logger;
    private readonly TimeProvider _time;

    protected ProcessExecutor(ILogger logger, TimeProvider time)
    {
        _logger = logger;
        _time = time;
    }

    /// <summary>The language's name, for messages ("Python").</summary>
    protected abstract string LanguageName { get; }

    /// <summary>The extension for Terminal code written to a temp file (".py").</summary>
    protected abstract string CodeFileExtension { get; }

    /// <summary>The interpreter to start, or null with <paramref name="problem"/> saying why it can't run here.</summary>
    protected abstract string? Interpreter(ExecutionSettings settings, out string? problem);

    /// <summary>Arguments and environment: the script, its parameters and the run context.</summary>
    protected abstract void Configure(ProcessStartInfo start, string scriptPath, Guid runId, ScriptRunRequest request);

    /// <summary>Writes the script's standard input, then closes it.</summary>
    protected virtual Task WriteInputAsync(Process process, Guid runId, ScriptRunRequest request)
    {
        process.StandardInput.Close();
        return Task.CompletedTask;
    }

    /// <summary>Extra advice for a non-zero exit code, or null.</summary>
    protected virtual string? ExitHint(int exitCode, string interpreter) => null;

    /// <summary>What to do when the interpreter can't be started at all.</summary>
    protected abstract string StartFailureHint { get; }

    public async Task ExecuteAsync(Guid runId, ScriptRunRequest request, ExecutionSettings settings, IRunReporter run)
    {
        using var timeoutCts = new CancellationTokenSource(settings.Timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(run.CancellationToken, timeoutCts.Token);

        var started = _time.GetTimestamp();
        run.MarkRunning();
        run.Append(OutputKind.System, "Starting...");

        RunStatus status;
        string? codeFile = null;
        var interpreter = "";
        try
        {
            if (Interpreter(settings, out var problem) is not { } command)
            {
                throw new NotSupportedException(problem);
            }

            interpreter = command;
            var scriptPath = request.ScriptPath;
            if (scriptPath is not null && !File.Exists(scriptPath))
            {
                throw new FileNotFoundException($"Script file not found: {scriptPath}");
            }

            if (scriptPath is null)
            {
                // Terminal code: a file rather than an argument, so errors show line numbers and length isn't limited.
                codeFile = Path.Combine(Path.GetTempPath(), $"specops-{runId:N}{CodeFileExtension}");
                await File.WriteAllTextAsync(codeFile, ScriptText.NormalizeLineEndings(request.Code), Utf8)
                    .ConfigureAwait(false);
                scriptPath = codeFile;
            }

            linked.Token.ThrowIfCancellationRequested();
            using var process = new Process
            {
                StartInfo = StartInfo(interpreter, scriptPath, request.ScriptPath is not null),
            };
            Configure(process.StartInfo, scriptPath, runId, request);
            // The run's folder for files to download from the run page; empty when there isn't one.
            process.StartInfo.Environment["SPECOPS_OUTPUT_DIR"] = settings.OutputPath ?? "";
            process.OutputDataReceived += (_, e) => OnOutput(run, e.Data, settings.MaxResultRows);
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not null)
                {
                    run.Append(OutputKind.Information, e.Data);
                }
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try
            {
                await WriteInputAsync(process, runId, request).ConfigureAwait(false);
            }
            catch (IOException)
            {
                // The script ended without reading its input; its exit code says how it went.
            }

            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                // Also waits for the rest of the output to be read, but not forever: a process that escaped the kill
                // (one that detached from the tree, say) could hold the output open long after the script is gone.
                using var drain = new CancellationTokenSource(TimeSpan.FromSeconds(5), _time);
                try
                {
                    await process.WaitForExitAsync(drain.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    LogOutputNotClosed(runId);
                }
            }

            if (linked.IsCancellationRequested)
            {
                status = PowerShellExecutor.CancelledStatus(timeoutCts, run, settings.Timeout);
            }
            else if (process.ExitCode != 0)
            {
                run.Append(OutputKind.Error, $"Exited with code {process.ExitCode}.");
                if (ExitHint(process.ExitCode, interpreter) is { } hint)
                {
                    run.Append(OutputKind.Error, hint);
                }

                status = RunStatus.Failed;
            }
            else
            {
                status = run.ErrorCount > 0 ? RunStatus.CompletedWithErrors : RunStatus.Succeeded;
            }
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            status = PowerShellExecutor.CancelledStatus(timeoutCts, run, settings.Timeout);
        }
        catch (NotSupportedException ex)
        {
            run.Append(OutputKind.Error, ex.Message);
            status = RunStatus.Failed;
        }
        catch (Win32Exception ex)
        {
            // Process.Start: the interpreter isn't there (or can't be run).
            run.Append(
                OutputKind.Error,
                $"Couldn't start {LanguageName} ('{interpreter}'): {ex.Message}. {StartFailureHint}"
            );
            status = RunStatus.Failed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            run.Append(OutputKind.Error, ex.Message);
            status = RunStatus.Failed;
        }
#pragma warning disable CA1031 // A run must always reach a final status; anything unexpected is reported as a failure.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogRunCrashed(ex, runId);
            run.Append(OutputKind.Error, $"Unexpected error: {ex.Message}");
            status = RunStatus.Failed;
        }
        finally
        {
            if (codeFile is not null)
            {
                TryDelete(codeFile);
            }
        }

        RunOutputs.Finish(settings.OutputPath, settings.MaxOutputFileBytes, run);
        run.Append(OutputKind.System, $"Finished: {status} in {_time.GetElapsedTime(started):hh\\:mm\\:ss\\.f}.");
        run.Complete(status);
    }

    private static ProcessStartInfo StartInfo(string interpreter, string scriptPath, bool isFile)
    {
        var start = new ProcessStartInfo(interpreter)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        if (isFile && Path.GetDirectoryName(scriptPath) is { Length: > 0 } folder)
        {
            // Like $PSScriptRoot: scripts can open files next to them by relative path.
            start.WorkingDirectory = folder;
        }

        return start;
    }

    /// <summary>Puts <paramref name="folder"/> first on an environment variable that holds a list of folders.</summary>
    protected static void Prepend(ProcessStartInfo start, string variable, string folder)
    {
        ArgumentNullException.ThrowIfNull(start);
        // PATH is "Path" on Windows; the environment block's keys are case-insensitive there.
        start.Environment[variable] =
            start.Environment.TryGetValue(variable, out var existing) && !string.IsNullOrEmpty(existing)
                ? folder + Path.PathSeparator + existing
                : folder;
    }

    /// <summary>A line of stdout: plain output, or a message from the language's SpecOps helper.</summary>
    private static void OnOutput(IRunReporter run, string? line, int maxResultRows)
    {
        if (line is null)
        {
            return;
        }

        if (!line.StartsWith(Marker, StringComparison.Ordinal))
        {
            run.Append(OutputKind.Output, line);
            return;
        }

        try
        {
            using var message = JsonDocument.Parse(line.AsMemory(Marker.Length));
            var root = message.RootElement;
            switch (root.GetProperty("kind").GetString())
            {
                case "warning":
                    run.Append(OutputKind.Warning, Text(root));
                    break;
                case "information":
                    run.Append(OutputKind.Information, Text(root));
                    break;
                case "verbose":
                    run.Append(OutputKind.Verbose, Text(root));
                    break;
                case "debug":
                    run.Append(OutputKind.Debug, Text(root));
                    break;
                case "error":
                    run.Append(OutputKind.Error, Text(root));
                    break;
                case "progress":
                    run.Append(OutputKind.Progress, Progress(root));
                    break;
                case "result":
                    AddResult(run, root, maxResultRows);
                    break;
                default:
                    run.Append(OutputKind.Output, line[Marker.Length..]);
                    break;
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            run.Append(OutputKind.Output, line[Marker.Length..]);
        }
    }

    private static string? Text(JsonElement root) =>
        root.TryGetProperty("text", out var text) ? text.GetString() : null;

    private static string Progress(JsonElement root)
    {
        var activity = root.GetProperty("activity").GetString();
        var status = root.TryGetProperty("status", out var s) ? s.GetString() : null;
        var text = string.IsNullOrEmpty(status) ? activity : $"{activity}: {status}";
        return root.TryGetProperty("percent", out var percent) && percent.ValueKind == JsonValueKind.Number
            ? $"{text} ({percent.GetDouble().ToString("0.#", CultureInfo.InvariantCulture)}%)"
            : text ?? "";
    }

    private static void AddResult(IRunReporter run, JsonElement root, int maxResultRows)
    {
        if (run.ResultCount >= maxResultRows)
        {
            run.MarkResultsTruncated();
            return;
        }

        var columns = new List<string>();
        var values = new List<string?>();
        foreach (var property in root.GetProperty("row").EnumerateObject())
        {
            columns.Add(property.Name);
            values.Add(property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.ToString());
        }

        if (columns.Count > 0)
        {
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            run.AddResult(new ResultRow(string.IsNullOrEmpty(type) ? "Object" : type, columns, values));
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A temp file; the OS cleans these up eventually.
        }
    }

    public void Dispose() { }

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Run {RunId}: stopped, but a process it started still holds its output open; not waiting for it"
    )]
    private partial void LogOutputNotClosed(Guid runId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Run {RunId}: unexpected failure")]
    private partial void LogRunCrashed(Exception ex, Guid runId);
}
