using SpecOps.Core.Scripts;
using SpecOps.Core.Security;

namespace SpecOps.Core.Configuration;

/// <summary>
/// Root configuration for scripts, categories, security policies and the runner.
/// Bound from the "SpecOps" configuration section (specops.json), reloaded on change.
/// </summary>
public sealed class SpecOpsOptions
{
    public const string SectionName = "SpecOps";

    /// <summary>Folder that relative script paths are resolved against.</summary>
    public string ScriptsRoot { get; set; } = "scripts";

    public RunnerOptions Runner { get; set; } = new();

    public IList<CategoryDefinition> Categories { get; init; } = [];

    public IList<PolicyDefinition> Policies { get; init; } = [];

    public IList<RunspaceProfile> RunspaceProfiles { get; init; } = [];

    public IList<ScriptDefinition> Scripts { get; init; } = [];

    public IList<ScheduleDefinition> Schedules { get; init; } = [];
}

public sealed class RunnerOptions
{
    /// <summary>Maximum number of scripts executing at the same time across all users.</summary>
    public int MaxConcurrentRuns { get; set; } = 10;

    /// <summary>Default time limit for a run when the script doesn't set one.</summary>
    public TimeSpan DefaultTimeout { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>Output records kept per run; further output is dropped with a notice.</summary>
    public int MaxOutputRecords { get; set; } = 50_000;

    /// <summary>Runs one user can have queued or running at once.</summary>
    public int MaxActiveRunsPerUser { get; set; } = 5;

    /// <summary>Runs one user can start per minute.</summary>
    public int MaxRunsPerMinutePerUser { get; set; } = 20;

    /// <summary>Finished runs kept in memory in total; the oldest are dropped first.</summary>
    public int MaxRetainedRuns { get; set; } = 500;

    /// <summary>
    /// Output records kept in memory across all finished runs (roughly 250 bytes each, so the default is about
    /// 125 MB at most); the oldest finished runs are dropped first.
    /// </summary>
    public int MaxRetainedOutputRecords { get; set; } = 500_000;

    /// <summary>How long finished runs stay available in memory.</summary>
    public TimeSpan CompletedRunRetention { get; set; } = TimeSpan.FromHours(4);

    /// <summary>How long run history (status, parameters, output, results) is kept in the database.</summary>
    public TimeSpan HistoryRetention { get; set; } = TimeSpan.FromDays(90);

    /// <summary>Objects kept per run for the Results view and CSV/JSON export.</summary>
    public int MaxResultRows { get; set; } = 10_000;

    /// <summary>Files a run's script can leave in its output folder, in total; files past it are removed.</summary>
    public int MaxOutputFilesMegabytes { get; set; } = 100;

    /// <summary>Time limit for a script that lists a drop-down's choices (Select parameters with ChoicesFrom).</summary>
    public int ChoicesTimeoutSeconds { get; set; } = 15;

    /// <summary>How long a drop-down's listed choices are reused before the script runs again; 0 runs it every time.</summary>
    public int ChoicesCacheSeconds { get; set; } = 60;

    /// <summary>Console width used when formatting objects (tables, lists) to text.</summary>
    public int OutputWidth { get; set; } = 160;

    /// <summary>
    /// Execution policy for runs that don't use a runspace profile (Windows only; ignored elsewhere).
    /// Null keeps the machine's policy.
    /// </summary>
    public string? ExecutionPolicy { get; set; } = "RemoteSigned";

    /// <summary>
    /// The Python interpreter for .py scripts: a command on the PATH or a full path. Null uses <c>python3</c>
    /// (<c>python</c> on Windows).
    /// </summary>
    public string? Python { get; set; }

    internal string PythonCommand =>
        string.IsNullOrWhiteSpace(Python) ? (OperatingSystem.IsWindows() ? "python" : "python3") : Python;

    /// <summary>
    /// The bash for .sh scripts: a command on the PATH or a full path. Null uses <c>bash</c>, or on Windows Git Bash
    /// when it's installed in the usual place (never System32's bash.exe, which starts WSL).
    /// </summary>
    public string? Bash { get; set; }

    internal string? BashCommand =>
        !string.IsNullOrWhiteSpace(Bash) ? Bash
        : !OperatingSystem.IsWindows() ? "bash"
        : GitBash();

    private static string? GitBash()
    {
        foreach (
            var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
        )
        {
            var path = Path.Combine(Environment.GetFolderPath(root), "Git", "bin", "bash.exe");
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }
}
