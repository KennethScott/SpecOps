using System.Diagnostics;
using System.Globalization;
using System.Management.Automation;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace SpecOps.Core.Execution;

/// <summary>
/// Runs a Python script as its own process. Parameters and the run context go in as one line of JSON on stdin, read by
/// the <c>specops</c> module (Python/specops.py, put on PYTHONPATH).
/// </summary>
internal sealed class PythonExecutor(ILogger logger, TimeProvider time) : ProcessExecutor(logger, time)
{
    private static readonly string HelperFolder = Path.Combine(AppContext.BaseDirectory, "Python");

    /// <summary>
    /// What Windows' "python" placeholder (an App Execution Alias that offers the Microsoft Store) exits with when
    /// Python isn't really installed, or isn't on the PATH the app started with.
    /// </summary>
    private const int StoreAliasExitCode = 9009;

    protected override string LanguageName => "Python";

    protected override string CodeFileExtension => ".py";

    protected override string StartFailureHint =>
        "Install Python 3, or set the Python interpreter under Configure > Settings to its full path.";

    protected override string? Interpreter(ExecutionSettings settings, out string? problem)
    {
        problem = null;
        return settings.PythonCommand;
    }

    protected override string? ExitHint(int exitCode, string interpreter) =>
        OperatingSystem.IsWindows() && exitCode == StoreAliasExitCode
            ? $"'{interpreter}' may be the Microsoft Store placeholder rather than Python. Install Python 3 (and "
                + "restart SpecOps so it sees the new PATH), or set the Python interpreter under Configure > Settings "
                + "to its full path."
            : null;

    protected override void Configure(ProcessStartInfo start, string scriptPath, Guid runId, ScriptRunRequest request)
    {
        start.ArgumentList.Add("-u");
        start.ArgumentList.Add(scriptPath);
        start.Environment["PYTHONUNBUFFERED"] = "1";
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        start.Environment["PYTHONUTF8"] = "1";
        // No __pycache__ folders in the scripts folder.
        start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
        Prepend(start, "PYTHONPATH", HelperFolder);
    }

    /// <summary>One line of JSON: {"context": {...}, "params": {...}}, then end of input.</summary>
    protected override async Task WriteInputAsync(Process process, Guid runId, ScriptRunRequest request)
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

        await process.StandardInput.WriteLineAsync(Utf8.GetString(buffer.ToArray())).ConfigureAwait(false);
        await process.StandardInput.FlushAsync().ConfigureAwait(false);
        process.StandardInput.Close();
    }

    /// <summary>Values Python can't take from plain JSON are {"$type": ..., ...}; the specops module converts them.</summary>
    private static void WriteValue(Utf8JsonWriter json, object value)
    {
        switch (value)
        {
            case string text:
                json.WriteStringValue(text);
                break;
            case string[] list:
                json.WriteStartArray();
                foreach (var item in list)
                {
                    json.WriteStringValue(item);
                }

                json.WriteEndArray();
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
}
