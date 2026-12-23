namespace SpecOps.Data;

/// <summary>One version of a file in the scripts folder. The newest row for a path is what's on disk.</summary>
public sealed class ScriptFileVersion
{
    public long Id { get; set; }

    /// <summary>Relative to the scripts folder, with '/' separators.</summary>
    public string Path { get; set; } = "";

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Identity user id of whoever changed it (null if it changed outside SpecOps).</summary>
    public string? CreatedById { get; set; }

    /// <summary>Display name or email at the time ("" if it changed outside SpecOps).</summary>
    public string CreatedBy { get; set; } = "";

    /// <summary>What happened, e.g. "Saved" or "Restored version 3".</summary>
    public string Change { get; set; } = "";

    /// <summary>The file exactly as it was, so a signature stays valid; null if it was deleted.</summary>
    public byte[]? Content { get; set; }
}
