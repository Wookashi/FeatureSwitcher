namespace Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Dtos;

/// <summary>
/// A key pair the Manager signs its requests to nodes with. <see cref="RetiredAt"/> is null for the
/// newest key and set once a newer key replaces it (possibly in the future, while the old key still signs).
/// </summary>
public sealed class NodeSigningKeyDto(string kid, byte[] privateKeyPkcs8, DateTime createdAt, DateTime? retiredAt)
{
    public string Kid { get; } = kid;
    public byte[] PrivateKeyPkcs8 { get; } = privateKeyPkcs8;
    public DateTime CreatedAt { get; } = createdAt;
    public DateTime? RetiredAt { get; } = retiredAt;
}
