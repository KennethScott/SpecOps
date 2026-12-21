using System.IO.Compression;
using SpecOps.Core.Execution;

namespace SpecOps.Web.Services;

/// <summary>A file a run's script left in its output folder; <see cref="Path"/> uses "/" and is relative to it.</summary>
public sealed record RunFile(string Path, long Size, DateTimeOffset Modified);

/// <summary>
/// The files runs' scripts write to their output folders (see <see cref="RunOutputs"/>): listing, downloading one or
/// all of them as a zip, and deleting them along with their run. Callers check the user may see the run first.
/// </summary>
public sealed partial class RunFiles(
    RunOutputs outputs,
    RunHistory history,
    IScriptRunner runner,
    ILogger<RunFiles> logger
)
{
    public IReadOnlyList<RunFile> List(Guid runId)
    {
        var folder = outputs.FolderFor(runId);
        try
        {
            return Directory.Exists(folder)
                ?
                [
                    .. new DirectoryInfo(folder)
                        .EnumerateFiles("*", SearchOption.AllDirectories)
                        .Select(f => new RunFile(
                            Relative(folder, f.FullName),
                            f.Length,
                            new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero)
                        ))
                        .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase),
                ]
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The script may be writing or deleting files right now; the next refresh shows them.
            return [];
        }
    }

    /// <summary>Opens one of the run's files, or null if <paramref name="path"/> isn't a file in its folder.</summary>
    public Stream? Open(Guid runId, string path)
    {
        if (FullPath(runId, path) is not { } file || !File.Exists(file))
        {
            return null;
        }

        try
        {
            return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Writes all of the run's files to <paramref name="destination"/> as a zip, keeping their folders.</summary>
    public async Task WriteZipAsync(Guid runId, Stream destination, CancellationToken cancellationToken)
    {
        await using var zip = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var file in List(runId))
        {
            await using var source = Open(runId, file.Path);
            if (source is null)
            {
                continue;
            }

            var entry = zip.CreateEntry(file.Path, CompressionLevel.Fastest);
            entry.LastWriteTime = file.Modified;
            await using var target = await entry.OpenAsync(cancellationToken);
            await source.CopyToAsync(target, cancellationToken);
        }
    }

    /// <summary>Deletes a run's files (when the run is deleted).</summary>
    public void Delete(Guid runId) => TryDelete(outputs.FolderFor(runId));

    /// <summary>
    /// Deletes the folders of runs that are no longer in run history (after retention or Clear history), keeping any
    /// the runner still has in memory. Returns how many were deleted.
    /// </summary>
    public async Task<int> DeleteOrphansAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(outputs.Root))
        {
            return 0;
        }

        var folders = Directory
            .EnumerateDirectories(outputs.Root)
            .Select(f => (Folder: f, RunId: RunOutputs.RunIdOf(f)))
            .Where(f => f.RunId is { } id && runner.Find(id) is null)
            .ToList();
        if (folders.Count == 0)
        {
            return 0;
        }

        var kept = await history.ExistingAsync([.. folders.Select(f => f.RunId!.Value)], cancellationToken);
        var deleted = 0;
        foreach (var (folder, runId) in folders)
        {
            if (!kept.Contains(runId!.Value) && TryDelete(folder))
            {
                deleted++;
            }
        }

        return deleted;
    }

    /// <summary>The full path of <paramref name="path"/> inside the run's folder, or null if it would be outside it.</summary>
    private string? FullPath(Guid runId, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var folder = outputs.FolderFor(runId) + System.IO.Path.DirectorySeparatorChar;
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(folder, path));
        return full.StartsWith(folder, StringComparison.Ordinal) ? full : null;
    }

    private static string Relative(string folder, string file) =>
        System.IO.Path.GetRelativePath(folder, file).Replace('\\', '/');

    private bool TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogDeleteFailed(ex, folder);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Couldn't delete run files in {Folder}")]
    private partial void LogDeleteFailed(Exception ex, string folder);
}
