using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using Wookashi.FeatureSwitcher.Node.Database.Repositories;

namespace Wookashi.FeatureSwitcher.Node.Database.Entities;

[Index(nameof(ApplicationId), nameof(FeatureId), IsUnique = true)]
public sealed class ApplicationFeatureEntity : IUsageTrackedEntity
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int ApplicationId { get; set; }

    [ForeignKey(nameof(ApplicationId))]
    public ApplicationEntity Application { get; set; } = null!;

    [Required]
    public int FeatureId { get; set; }

    [ForeignKey(nameof(FeatureId))]
    public FeatureEntity Feature { get; set; } = null!;

    [Required]
    public EntityStatus Status { get; set; } = EntityStatus.Active;

    public DateTime? PendingDeletionSince { get; set; }

    /// <summary>
    /// When the link became <see cref="EntityStatus.NotInCode"/>: the first registration of the
    /// application without this feature. <c>null</c> in any other status.
    /// </summary>
    public DateTime? NotInCodeSince { get; set; }

    [Required]
    public DateTime LastUsedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// When the application first registered the feature. Set once and never updated, so the Manager
    /// does not report a recently added feature as unread. Links that existed before this column was
    /// added carry the time of the upgrade.
    /// </summary>
    [Required]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Description registered by the application for this feature; replaced on every registration.
    /// </summary>
    [MaxLength(FeatureDetailsSanitizer.MaxDescriptionLength)]
    public string? Description { get; set; }

    /// <summary>
    /// Links registered by the application for this feature, as a JSON array of <c>{ url, title }</c>;
    /// <c>null</c> when there are none. Replaced on every registration.
    /// </summary>
    public string? LinksJson { get; set; }
}
