using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Management.Automation;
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

    public LocalExecutor(ILogger logger, TimeProvider time)
    {
        _powerShell = new PowerShellExecutor(logger, time);
        _python = new PythonExecutor(logger, time);
    }

    public Task ExecuteAsync(Guid runId, ScriptRunRequest request, ExecutionSettings settings, IRunReporter run) =>
        request.Language == ScriptLanguage.Python
            ? _python.ExecuteAsync(runId, request, settings, run)
            : _powerShell.ExecuteAsync(runId, request, settings, run);

    public void Dispose() => _powerShell.Dispose();
}

/// <summary>
/// Runs a Python script as its own process. Parameters and the run context go in as one line of JSON on stdin, read by
/// the <c>specops</c> module (Python/specops.py, put on PYTHONPATH). stdout is Output, except lines the module marks
/// as warnings, results etc.; stderr is Information. The exit code decides whether the run failed.
/// </summary>
internal sealed partial class PythonExecutor : IScriptExecutor
{
    internal const string Marker = "\u001eSPECOPS ";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string HelperFolder = Path.Combine(AppContext.BaseDirectory, "Python");

    /// <summary>
    /// What Windows' "python" placeholder (an App Execution Alias that offers the Microsoft Store) exits with when
    /// Python isn't really installed, or isn't on the PATH the app started with.
    /// </summary>
    private const int StoreAliasExitCode = 9009;

    private static string StoreAliasHint(string python) =>
        $"'{python}' may be the Microsoft Store placeholder rather than Python. Install Python 3 (and restart "
        + "SpecOps so it sees the new PATH), or set Runner:Python to the interpreter's full path.";

    private readonly ILogger _logger;
    private readonly TimeProvider _time;

    public PythonExecutor(ILogger logger, TimeProvider time)
    {
        _logger = logger;
        _time = time;
    }

    public async Task ExecuteAsync(Guid runId, ScriptRunRequest request, ExecutionSettings settings, IRunReporter run)
    {
        using var timeoutCts = new CancellationTokenSource(settings.Timeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(run.CancellationToken, timeoutCts.Token);

        var started = _time.GetTimestamp();
        run.MarkRunning();
        run.Append(OutputKind.System, "Starting...");

        RunStatus status;
        string? codeFile = null;
        try
        {
            var scriptPath = request.ScriptPath;
            if (scriptPath is not null && !File.Exists(scriptPath))
            {
                throw new FileNotFoundException($"Script file not found: {scriptPath}");
            }

            if (scriptPath is null)
            {
                // Terminal code: a file rather than -c, so tracebacks show line numbers and length isn't limited.
                codeFile = Path.Combine(Path.GetTempPath(), $"specops-{runId:N}.py");
                await File.WriteAllTextAsync(codeFile, request.Code, Utf8).ConfigureAwait(false);
                scriptPath = codeFile;
            }

            linked.Token.ThrowIfCancellationRequested();
            using var process = new Process
            {
                StartInfo = StartInfo(settings.PythonCommand, scriptPath, request.ScriptPath is not null),
            };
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
            await WriteInputAsync(process, runId, request).ConfigureAwait(false);

            try
            {
                await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Kill(process);
                // Also waits for the rest of the output to be read.
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }

            if (linked.IsCancellationRequested)
            {
                status = PowerShellExecutor.CancelledStatus(timeoutCts, run, settings.Timeout);
            }
            else if (process.ExitCode != 0)
            {
                run.Append(OutputKind.Error, $"Exited with code {process.ExitCode}.");
                if (OperatingSystem.IsWindows() && process.ExitCode == StoreAliasExitCode)
                {
                    run.Append(OutputKind.Error, StoreAliasHint(settings.PythonCommand));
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
        catch (Win32Exception ex)
        {
            // Process.Start: the interpreter isn't there (or can't be run).
            run.Append(
                OutputKind.Error,
                $"Couldn't start Python ('{settings.PythonCommand}'): {ex.Message}. Install Python 3, or set "
                    + "Runner:Python to the interpreter's full path."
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

        run.Append(OutputKind.System, $"Finished: {status} in {_time.GetElapsedTime(started):hh\\:mm\\:ss\\.f}.");
        run.Complete(status);
    }

    private static ProcessStartInfo StartInfo(string python, string scriptPath, bool isFile)
    {
        var start = new ProcessStartInfo(python)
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

        start.ArgumentList.Add("-u");
        start.ArgumentList.Add(scriptPath);
        start.Environment["PYTHONUNBUFFERED"] = "1";
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        start.Environment["PYTHONUTF8"] = "1";
        // No __pycache__ folders in the scripts folder.
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        start.Environment["PYTHONPATH"] =
            start.Environment.TryGetValue("PYTHONPATH", out var existing) && !string.IsNullOrEmpty(existing)
                ? HelperFolder + Path.PathSeparator + existing
                : HelperFolder;
        return start;
    }

    /// <summary>One line of JSON: {"context": {...}, "params": {...}}, then end of input.</summary>
    private static async Task WriteInputAsync(Process process, Guid runId, ScriptRunRequest request)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartObject("context");
            json.WriteString("run_id", runId);
            json.WriteString("script_id", request.ScriptId);
            json.WriteString("script_name", request.ScriptName);
            json.WriteString("user", request.UserName);
            json.WriteString("client_ip", request.ClientIp);
            json.WriteEndObject();
            json.WriteStartObject("params");
            foreach (var (name, value) in request.Parameters)
            {
                json.WritePropertyName(name);
                WriteValue(json, value);
            }

            json.WriteEndObject();
            json.WriteEndObject();
        }

        try
        {
            await process.StandardInput.WriteLineAsync(Utf8.GetString(buffer.ToArray())).ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The script ended without reading its input; its exit code says how it went.
        }
    }

    /// <summary>Values Python can't take from plain JSON are {"$type": ..., ...}; the specops module converts them.</summary>
    private static void WriteValue(Utf8JsonWriter json, object value)
    {
        switch (value)
        {
            case string text:
                json.WriteStringValue(text);
                break;
            case int number:
                json.WriteNumberValue(number);
                break;
            case double number:
                json.WriteNumberValue(number);
                break;
            case bool flag:
                json.WriteBooleanValue(flag);
                break;
            case DateTime dateTime:
                WriteTyped(
                    json,
                    "datetime",
                    dateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff", CultureInfo.InvariantCulture)
                );
                break;
            case TimeSpan time when time >= TimeSpan.Zero && time < TimeSpan.FromDays(1):
                WriteTyped(json, "time", time.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture));
                break;
            case TimeSpan duration:
                json.WriteStartObject();
                json.WriteString("$type", "timedelta");
                json.WriteNumber("value", duration.TotalSeconds);
                json.WriteEndObject();
                break;
            case PSCredential credential:
                json.WriteStartObject();
                json.WriteString("$type", "credential");
                json.WriteString("username", credential.UserName);
                json.WriteString("password", credential.GetNetworkCredential().Password);
                json.WriteEndObject();
                break;
            default:
                json.WriteStringValue(Convert.ToString(value, CultureInfo.InvariantCulture));
                break;
        }
    }

    private static void WriteTyped(Utf8JsonWriter json, string type, string value)
    {
        json.WriteStartObject();
        json.WriteString("$type", type);
        json.WriteString("value", value);
        json.WriteEndObject();
    }

    /// <summary>A line of stdout: plain output, or a message from the specops module.</summary>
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
            run.AddResult(new ResultRow(type ?? "Object", columns, values));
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

    [LoggerMessage(Level = LogLevel.Error, Message = "Run {RunId}: unexpected failure")]
    private partial void LogRunCrashed(Exception ex, Guid runId);
}
