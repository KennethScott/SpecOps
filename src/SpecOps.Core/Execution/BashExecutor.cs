using System.Diagnostics;
using System.Globalization;
using System.Management.Automation;
using Microsoft.Extensions.Logging;

namespace SpecOps.Core.Execution;

/// <summary>
/// Runs a Bash script as its own process. Parameters arrive as environment variables (<c>PARAM_Name</c>) and the run
/// context as <c>SPECOPS_*</c>, never as command-line text, so a value can't be run as shell code. The folder holding
/// specops.sh is first on PATH, so scripts can <c>source specops.sh</c> for warnings, progress and result rows.
/// </summary>
internal sealed class BashExecutor(ILogger logger, TimeProvider time) : ProcessExecutor(logger, time)
{
    internal const string ParameterPrefix = "PARAM_";

    private static readonly string HelperFolder = Path.Combine(AppContext.BaseDirectory, "Bash");

    protected override string LanguageName => "Bash";

    protected override string CodeFileExtension => ".sh";

    protected override string StartFailureHint =>
        "Install bash, or set the Bash interpreter under Configure > Settings to its full path.";

    protected override string? Interpreter(ExecutionSettings settings, out string? problem)
    {
        problem = settings.BashCommand is null
            ? "Bash scripts need bash. On Windows, install Git for Windows (Git Bash) or set the Bash interpreter under "
                + "Configure > Settings to its full path. (System32's bash.exe starts WSL, which SpecOps doesn't use.)"
            : null;
        return settings.BashCommand;
    }

    protected override void Configure(ProcessStartInfo start, string scriptPath, Guid runId, ScriptRunRequest request)
    {
        start.ArgumentList.Add(scriptPath);
        Prepend(start, "PATH", HelperFolder);
        start.Environment["SPECOPS_RUN_ID"] = runId.ToString();
        start.Environment["SPECOPS_SCRIPT_ID"] = request.ScriptId;
        start.Environment["SPECOPS_SCRIPT_NAME"] = request.ScriptName;
        start.Environment["SPECOPS_USER"] = request.UserName;
        start.Environment["SPECOPS_CLIENT_IP"] = request.ClientIp ?? "";
        foreach (var (name, value) in request.Parameters)
        {
            var variable = ParameterPrefix + name;
            if (value is PSCredential credential)
            {
                start.Environment[variable] = credential.UserName;
                start.Environment[variable + "_USERNAME"] = credential.UserName;
                start.Environment[variable + "_PASSWORD"] = credential.GetNetworkCredential().Password;
            }
            else
            {
                start.Environment[variable] = Format(value);
            }
        }
    }

    /// <summary>
    /// Every value is text in Bash: numbers in invariant form, true/false, ISO dates and times, and a multi-select's
    /// choices one per line.
    /// </summary>
    internal static string Format(object value) =>
        value switch
        {
            string[] list => string.Join('\n', list),
            bool flag => flag ? "true" : "false",
            DateTime dateTime => dateTime.ToString(
                dateTime.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd'T'HH:mm:ss",
                CultureInfo.InvariantCulture
            ),
            TimeSpan time when time >= TimeSpan.Zero && time < TimeSpan.FromDays(1) => time.ToString(
                @"hh\:mm\:ss",
                CultureInfo.InvariantCulture
            ),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
        };
}
