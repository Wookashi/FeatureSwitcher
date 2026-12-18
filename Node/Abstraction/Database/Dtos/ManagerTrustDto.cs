namespace Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;

/// <summary>What the node last learned about whether its Manager signs requests.</summary>
public enum ManagerSignatureMode
{
    /// <summary>Never learned (fresh node, Manager not reached yet).</summary>
    Unknown = 0,

    /// <summary>The Manager publishes signing keys; requests from it must carry a valid signature.</summary>
    Signing = 1,

    /// <summary>The Manager predates request signing; its requests come unsigned.</summary>
    Legacy = 2,
}

/// <summary>A public P-256 key of the Manager: the JWK coordinates, base64url-encoded.</summary>
public sealed record ManagerPublicKeyDto(string Kid, string X, string Y);

/// <summary>The last known Manager signature mode and its keys, kept so a restarted node needs no Manager to verify.</summary>
public sealed record ManagerTrustDto(ManagerSignatureMode Mode, IReadOnlyList<ManagerPublicKeyDto> Keys, DateTime UpdatedAt);
