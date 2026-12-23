namespace SpecOps.Data;

/// <summary>
/// A key another system (a ticketing system, say) uses to start scripts through the API. Only a hash of the key is
/// stored, so it's shown once, when it's created.
/// </summary>
public sealed class ApiKey
{
    public Guid Id { get; set; }

    /// <summary>The system that uses it, e.g. "ServiceNow". Its runs show this name.</summary>
    public string Name { get; set; } = "";

    /// <summary>SHA-256 of the key, in hex. The key is 256 random bits, so it needs no salt or slow hash.</summary>
    public string Hash { get; set; } = "";

    /// <summary>The start of the key, to tell keys apart.</summary>
    public string Hint { get; set; } = "";

    /// <summary>The only scripts it can run: their ids, one per line.</summary>
    public string ScriptIds { get; set; } = "";

    /// <summary>IP addresses or ranges (10.0.0.0/24) it can be used from, one per line; empty for anywhere.</summary>
    public string AllowedAddresses { get; set; } = "";

    public bool Enabled { get; set; } = true;

    public DateTime ExpiresAtUtc { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    /// <summary>Display name or email of whoever created it.</summary>
    public string CreatedBy { get; set; } = "";

    /// <summary>To the nearest minute.</summary>
    public DateTime? LastUsedAtUtc { get; set; }
}
