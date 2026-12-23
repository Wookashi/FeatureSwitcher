namespace Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;

/// <summary>
/// An application-feature link hidden as no longer in the application's code (ADR 0011).
/// </summary>
public sealed class NotInCodeFeatureDto(
    string applicationName,
    string featureName,
    bool state,
    DateTime notInCodeSince,
    DateTime lastUsedAt)
{
    public string ApplicationName { get; } = applicationName;
    public string FeatureName { get; } = featureName;

    /// <summary>The flag's state; it cannot be changed through this link while it is not in code.</summary>
    public bool State { get; } = state;

    /// <summary>When the application first registered without the feature.</summary>
    public DateTime NotInCodeSince { get; } = notInCodeSince;

    /// <summary>Last registration with or read of the feature by the application.</summary>
    public DateTime LastUsedAt { get; } = lastUsedAt;

    /// <summary>
    /// UTC day of the application's last read of the feature within the retained read history;
    /// <c>null</c> when there is none.
    /// </summary>
    public DateTime? LastReadAt { get; init; }
}
