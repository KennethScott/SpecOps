using System.Globalization;

namespace SpecOps.Core.Execution;

/// <summary>
/// Where runs keep the files their scripts write: one folder per run, created when it starts. Scripts find theirs as
/// <c>$SpecOps.OutputPath</c> (PowerShell), <c>context.output_dir</c> (Python) or <c>$SPECOPS_OUTPUT_DIR</c> (Bash).
/// </summary>
public sealed class RunOutputs(string root)
{
    public string Root { get; } = Path.GetFullPath(root);

    public string FolderFor(Guid runId) => Path.Combine(Root, runId.ToString("N", CultureInfo.InvariantCulture));

    /// <summary>The run whose folder this is, or null for anything else in <see cref="Root"/>.</summary>
    public static Guid? RunIdOf(string folder) =>
        Guid.TryParseExact(Path.GetFileName(folder), "N", out var id) ? id : null;

    /// <summary>
    /// When a run finishes: removes an empty folder, and removes files past the size limit (keeping the first ones
    /// by path), with a warning naming them.
    /// </summary>
    internal static void Finish(string? folder, long maxBytes, IRunReporter run)
    {
        if (folder is null || !Directory.Exists(folder))
        {
            return;
        }

        try
        {
            var files = Directory
                .EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(path => new FileInfo(path))
                .ToList();
            if (files.Count == 0)
            {
                Directory.Delete(folder, recursive: true);
                return;
            }

            long total = 0;
            var removed = new List<string>();
            foreach (var file in files)
            {
                total += file.Length;
                if (total > maxBytes)
                {
                    file.Delete();
                    removed.Add(Path.GetRelativePath(folder, file.FullName).Replace('\\', '/'));
                }
            }

            if (removed.Count > 0)
            {
                run.Append(
                    OutputKind.Warning,
                    $"Output files are limited to {maxBytes / (1024 * 1024)} MB per run; removed {string.Join(", ", removed)}."
                );
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            run.Append(OutputKind.Warning, $"Couldn't check the run's output files: {ex.Message}");
        }
    }
}
