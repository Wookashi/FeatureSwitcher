using System.ComponentModel.DataAnnotations;

namespace Wookashi.FeatureSwitcher.Node.Database.Entities;

/// <summary>
/// A public key the Manager signs its requests with, as last fetched from the Manager. Public data:
/// stored so a restarted node can verify the Manager's requests even while it cannot reach the Manager.
/// </summary>
public class ManagerSigningKeyEntity
{
    [Key]
    [MaxLength(64)]
    public required string Kid { get; set; }

    [Required]
    [MaxLength(64)]
    public required string X { get; set; }

    [Required]
    [MaxLength(64)]
    public required string Y { get; set; }

    public DateTime FetchedAt { get; set; }
}

/// <summary>Small key/value settings the node learns at runtime (e.g. whether its Manager signs requests).</summary>
public class NodeSettingEntity
{
    [Key]
    [MaxLength(64)]
    public required string Key { get; set; }

    [Required]
    [MaxLength(256)]
    public required string Value { get; set; }

    public DateTime UpdatedAt { get; set; }
}
