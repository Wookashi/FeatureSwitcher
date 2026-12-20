namespace Wookashi.FeatureSwitcher.Client.Abstraction.Models;

/// <summary>
/// Rules for feature and application names. Both are part of the Node's URLs and are shown in the
/// Manager's feature matrix.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>
/// <b>Required format</b>: at most <see cref="RecommendedMaxLength"/> characters, ASCII letters, digits,
/// <c>_</c>, <c>-</c> and <c>.</c>, starting with a letter (e.g. <c>NewCheckout</c>, <c>billing.retry-v2</c>).
/// Names outside it throw <see cref="ArgumentException"/> when the feature or the feature manager is
/// created. Put details in <see cref="IFeatureDetails.Description"/> instead of the name.
/// </description></item>
/// <item><description>
/// <b>Legacy names</b>: an existing flag or application whose name is outside the format can keep it (a
/// renamed flag is a new flag on the Node) through an explicit exception marked obsolete, so every use is a
/// compiler warning (CS0618): <c>FeatureStateModel.WithLegacyName</c> for features,
/// <c>FeatureSwitcherBasicClientConfiguration.AllowLegacyApplicationName</c> or
/// <c>FeatureManager.CreateWithLegacyApplicationName</c> for the application. The client logs these names at
/// startup; a future major version will remove the exception.
/// </description></item>
/// <item><description>
/// <b>Always</b>, legacy names included: not empty, no leading or trailing whitespace, at most
/// <see cref="MaxLength"/> characters, and none of <c>/ \ ? # %</c> or control characters, which break the
/// Node's URLs.
/// </description></item>
/// </list>
/// </remarks>
public static class NameLimits
{
    /// <summary>
    /// Maximum length of feature and application names in the required format. Longer names are accepted
    /// only through the legacy-name exception, up to <see cref="MaxLength"/>.
    /// </summary>
    public const int RecommendedMaxLength = 50;

    /// <summary>
    /// Absolute maximum length of feature and application names, legacy names included (the Node's
    /// database limit).
    /// </summary>
    public const int MaxLength = 100;
}
