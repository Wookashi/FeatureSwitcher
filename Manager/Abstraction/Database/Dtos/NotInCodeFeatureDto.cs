namespace Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Dtos;

/// <summary>
/// A feature hidden on a node because its application registered without it (ADR 0011).
/// </summary>
public sealed class NotInCodeFeatureDto
{
    public string ApplicationName { get; set; } = string.Empty;
    public string FeatureName { get; set; } = string.Empty;

    /// <summary>The flag's state; fixed while the feature is not in the application's code.</summary>
    public bool State { get; set; }

    public DateTime NotInCodeSince { get; set; }
    public DateTime LastUsedAt { get; set; }
    public DateTime? LastReadAt { get; set; }
}
