namespace SpecOps.Core.Scripts;

/// <summary>What a script is written in, which follows from its file extension.</summary>
public enum ScriptLanguage
{
    PowerShell,
    Python,
    Bash,
}

public static class ScriptLanguages
{
    /// <summary><c>.py</c> files are Python, <c>.sh</c> files are Bash; everything else is PowerShell.</summary>
    public static ScriptLanguage FromPath(string? path) =>
        Path.GetExtension(path)?.ToUpperInvariant() switch
        {
            ".PY" => ScriptLanguage.Python,
            ".SH" => ScriptLanguage.Bash,
            _ => ScriptLanguage.PowerShell,
        };
}

public static class ScriptText
{
    /// <summary>
    /// LF line endings. Bash reads a carriage return as part of the command, so a script saved with Windows line
    /// endings fails with "$'\r': command not found".
    /// </summary>
    public static string NormalizeLineEndings(string? text) => (text ?? "").ReplaceLineEndings("\n");
}
