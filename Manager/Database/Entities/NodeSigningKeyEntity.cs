using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;

namespace Wookashi.FeatureSwitcher.Manager.Database.Entities;

/// <summary>
/// ECDSA P-256 key pair the Manager signs its requests to nodes with. Nodes fetch the public part
/// themselves, so a lost or replaced key heals without any action on the node side.
/// </summary>
[Index(nameof(Kid), IsUnique = true)]
public class NodeSigningKeyEntity
{
    [Key]
    public int Id { get; set; }

    [Required]
    [MaxLength(64)]
    public required string Kid { get; set; }

    /// <summary>PKCS#8-encoded private key.</summary>
    [Required]
    public required byte[] PrivateKey { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>Null for the newest key; set (possibly in the future) when a newer key replaces it.</summary>
    public DateTime? RetiredAt { get; set; }
}
