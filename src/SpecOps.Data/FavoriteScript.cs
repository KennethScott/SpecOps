namespace SpecOps.Data;

/// <summary>A script someone starred, shown at the top of their Scripts page. Deleted with their account.</summary>
public sealed class FavoriteScript
{
    public string UserId { get; set; } = "";

    public string ScriptId { get; set; } = "";
}
