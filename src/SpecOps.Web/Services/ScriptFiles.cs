using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using SpecOps.Core.Configuration;
using SpecOps.Core.Scripts;
using SpecOps.Core.Security;

namespace SpecOps.Web.Services;

/// <summary>A file in the scripts folder, by its path relative to that folder (with '/' separators).</summary>
public sealed record ScriptFileInfo(string Path, long Size, DateTimeOffset Modified);

/// <summary>
/// Reads, writes, uploads and deletes script files (PowerShell, Python and Bash) under the scripts folder (ScriptsRoot) for the admin pages.
/// Paths are always resolved inside that folder: anything outside it (absolute paths, "..") is refused. Admin-only
/// and audited. Every change is kept as a version (<see cref="ScriptFileHistory"/>).
/// </summary>
public sealed class ScriptFiles(
    IOptionsMonitor<SpecOpsOptions> options,
    ISpecOpsAuthorizer authorizer,
    AuditLog audit,
    ScriptFileHistory history
) : IDisposable
{
    // One change at a time, so versions are in the order the files changed.
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Largest file the editor opens or saves.</summary>
    public const int MaxBytes = 1024 * 1024;

    /// <summary>Largest file that can be uploaded (modules can be bigger than scripts).</summary>
    public const int MaxUploadBytes = 10 * 1024 * 1024;

    /// <summary>Where Authenticode puts the signature in a signed script.</summary>
    public const string SignatureMarker = "# SIG # Begin signature block";

    private static readonly string[] Extensions = [".ps1", ".psm1", ".psd1", ".py", ".sh"];

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    /// <summary>The file types that can be uploaded, edited and run.</summary>
    public static IReadOnlyList<string> AllowedExtensions => Extensions;

    public string Root => options.CurrentValue.ScriptsRoot;

    /// <summary>Script files under the scripts folder, as paths relative to it (with '/' separators).</summary>
    public IReadOnlyList<string> List() => [.. ListDetails().Select(f => f.Path)];

    /// <summary>Script files under the scripts folder with their size and last change, ordered by path.</summary>
    public IReadOnlyList<ScriptFileInfo> ListDetails()
    {
        if (!Directory.Exists(Root))
        {
            return [];
        }

        return
        [
            .. new DirectoryInfo(Root)
                .EnumerateFiles("*", SearchOption.AllDirectories)
                .Where(f => Extensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase))
                .Select(f => new ScriptFileInfo(
                    Path.GetRelativePath(Root, f.FullName).Replace('\\', '/'),
                    f.Length,
                    new DateTimeOffset(f.LastWriteTimeUtc, TimeSpan.Zero)
                ))
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>
    /// The full path for <paramref name="relativePath"/>, or null if it isn't a script file inside the scripts
    /// folder.
    /// </summary>
    public string? Resolve(string? relativePath)
    {
        if (
            string.IsNullOrWhiteSpace(relativePath)
            || Path.IsPathRooted(relativePath)
            || !Extensions.Contains(Path.GetExtension(relativePath), StringComparer.OrdinalIgnoreCase)
        )
        {
            return null;
        }

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root)) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relativePath));
        return full.StartsWith(root, PathComparison) ? full : null;
    }

    /// <summary>The file's text, "" if it doesn't exist yet, or null if the path isn't allowed or the file is too big.</summary>
    public async Task<string?> ReadAsync(string relativePath)
    {
        if (Resolve(relativePath) is not { } path)
        {
            return null;
        }

        if (!File.Exists(path))
        {
            return "";
        }

        return new FileInfo(path).Length > MaxBytes ? null : await File.ReadAllTextAsync(path);
    }

    /// <summary>Saves text from the editor (creating folders as needed). Returns an error message, or null on success.</summary>
    public async Task<string?> SaveAsync(ClaimsPrincipal user, string relativePath, string content)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(content);
        if (Check(user, relativePath) is { } error)
        {
            return error;
        }

        // A BOM makes every PowerShell (Windows PowerShell 5.1 too) read non-ASCII text as UTF-8. Bash would run
        // the BOM as part of the first command, and a carriage return as part of every line.
        var bytes =
            ScriptLanguages.FromPath(relativePath) == ScriptLanguage.Bash
                ? Encoding.UTF8.GetBytes(ScriptText.NormalizeLineEndings(content))
                :
                [
                    .. new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetPreamble(),
                    .. Encoding.UTF8.GetBytes(content),
                ];
        if (bytes.Length > MaxBytes)
        {
            return "The file is too large to save from the editor (1 MB limit).";
        }

        return await WriteAsync(user, relativePath, bytes);
    }

    /// <summary>
    /// Stores an uploaded file exactly as it is (so a signed script keeps a valid signature), replacing any file with
    /// the same path. Returns an error message, or null on success.
    /// </summary>
    public async Task<string?> UploadAsync(ClaimsPrincipal user, string relativePath, Stream content)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(content);
        if (Check(user, relativePath) is { } error)
        {
            return error;
        }

        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer);
        return buffer.Length > MaxUploadBytes
            ? $"{relativePath} is larger than {MaxUploadBytes / 1024 / 1024} MB."
            : await WriteAsync(user, relativePath, buffer.ToArray(), "Uploaded");
    }

    /// <summary>Deletes a file from the scripts folder. Returns an error message, or null on success.</summary>
    public async Task<string?> DeleteAsync(ClaimsPrincipal user, string relativePath)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (Check(user, relativePath) is { } error)
        {
            return error;
        }

        var path = Resolve(relativePath)!;
        if (!File.Exists(path))
        {
            return $"{relativePath} doesn't exist.";
        }

        await _gate.WaitAsync();
        try
        {
            await CaptureAsync(path);
            File.Delete(path);
            await history.AddAsync(Key(path), user, "Deleted", null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't delete {relativePath}: {ex.Message}";
        }
        finally
        {
            _gate.Release();
        }

        await audit.RecordAsync(user, AuditActions.ScriptFileDeleted, relativePath);
        return null;
    }

    /// <summary>
    /// The file's versions, newest first (null if the path isn't allowed). The newest is what's on disk now, also if
    /// someone changed the file outside SpecOps.
    /// </summary>
    public async Task<IReadOnlyList<ScriptFileVersionInfo>?> ListVersionsAsync(string? relativePath)
    {
        if (Resolve(relativePath) is not { } path)
        {
            return null;
        }

        await _gate.WaitAsync();
        try
        {
            await CaptureAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file can't be read right now; its earlier versions still can.
        }
        finally
        {
            _gate.Release();
        }

        return await history.ListAsync(Key(path));
    }

    /// <summary>A version's text ("" if the file was deleted), or null if it doesn't exist or is too big to show.</summary>
    public async Task<string?> ReadVersionAsync(string relativePath, long versionId)
    {
        if (Resolve(relativePath) is not { } path || await history.FindAsync(Key(path), versionId) is not { } version)
        {
            return null;
        }

        if (version.Content is null)
        {
            return "";
        }

        if (version.Content.Length > MaxBytes)
        {
            return null;
        }

        using var reader = new StreamReader(new MemoryStream(version.Content));
        return await reader.ReadToEndAsync();
    }

    /// <summary>Files that were deleted and can be restored from their history.</summary>
    public async Task<IReadOnlyList<string>> ListDeletedAsync() =>
        [
            .. (await history.ListPathsAsync())
                .Where(p => Resolve(p) is { } path && !File.Exists(path))
                .Order(StringComparer.OrdinalIgnoreCase),
        ];

    /// <summary>
    /// Puts an earlier version back exactly as it was (as a new version, so that can be undone too). Returns an error
    /// message, or null on success.
    /// </summary>
    public async Task<string?> RestoreAsync(ClaimsPrincipal user, string relativePath, long versionId)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (Check(user, relativePath) is { } error)
        {
            return error;
        }

        var key = Key(Resolve(relativePath)!);
        var number = (await history.ListAsync(key)).FirstOrDefault(v => v.Id == versionId)?.Number;
        return number is null || (await history.FindAsync(key, versionId))?.Content is not { } content
            ? "That version doesn't exist."
            : await WriteAsync(user, relativePath, content, $"Restored version {number}");
    }

    public void Dispose() => _gate.Dispose();

    /// <summary>How a file is known in its history.</summary>
    private string Key(string fullPath) => Path.GetRelativePath(Root, fullPath).Replace('\\', '/');

    /// <summary>
    /// Keeps what's on disk if it isn't the newest version: a file from before SpecOps kept versions, or one that was
    /// changed on the server. That way nothing is overwritten without a copy.
    /// </summary>
    private async Task CaptureAsync(string path)
    {
        var file = new FileInfo(path);
        if (file.Exists && file.Length > MaxUploadBytes)
        {
            return;
        }

        var current = file.Exists ? await File.ReadAllBytesAsync(path) : null;
        var latest = await history.LatestAsync(Key(path));
        var known = current is null
            ? latest?.Content is null
            : latest?.Content is { } content && content.AsSpan().SequenceEqual(current);
        if (!known)
        {
            var change =
                latest is null ? "Original file"
                : current is null ? "Deleted outside SpecOps"
                : "Changed outside SpecOps";
            await history.AddAsync(Key(path), null, change, current);
        }
    }

    private string? Check(ClaimsPrincipal user, string relativePath)
    {
        if (!authorizer.GetAccess(user).IsAdmin)
        {
            return "Only administrators can change script files.";
        }

        return Resolve(relativePath) is null
            ? $"'{relativePath}' isn't a script file ({string.Join(", ", Extensions)}) inside the scripts folder."
            : null;
    }

    private async Task<string?> WriteAsync(
        ClaimsPrincipal user,
        string relativePath,
        byte[] bytes,
        string? change = null
    )
    {
        var path = Resolve(relativePath)!;
        bool existed;
        await _gate.WaitAsync();
        try
        {
            existed = File.Exists(path);
            change ??= existed ? "Saved" : "Created";
            await CaptureAsync(path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // Write next to the file, then swap it in, so a running script never sees half a file.
            var temp = path + ".specops-tmp";
            await File.WriteAllBytesAsync(temp, bytes);
            File.Move(temp, path, overwrite: true);
            if (
                (await history.LatestAsync(Key(path)))?.Content is not { } latest
                || !latest.AsSpan().SequenceEqual(bytes)
            )
            {
                await history.AddAsync(Key(path), user, change, bytes);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Couldn't save {relativePath}: {ex.Message}";
        }
        finally
        {
            _gate.Release();
        }

        await audit.RecordAsync(
            user,
            existed ? AuditActions.ScriptFileSaved : AuditActions.ScriptFileCreated,
            relativePath,
            $"{bytes.Length:N0} bytes, {change.ToLowerInvariant()}"
        );
        return null;
    }
}
