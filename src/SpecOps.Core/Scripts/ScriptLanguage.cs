namespace SpecOps.Core.Scripts;

/// <summary>What a script is written in, which follows from its file extension.</summary>
public enum ScriptLanguage
{
    PowerShell,
    Python,
}

public static class ScriptLanguages
{
    /// <summary><c>.py</c> files are Python; everything else is PowerShell.</summary>
    public static ScriptLanguage FromPath(string? path) =>
        string.Equals(Path.GetExtension(path), ".py", StringComparison.OrdinalIgnoreCase)
            ? ScriptLanguage.Python
            : ScriptLanguage.PowerShell;
}
