namespace Wookashi.FeatureSwitcher.Client.Abstraction.Models;

/// <summary>
/// Length limits of feature and application names, which are part of the Node's URLs.
/// </summary>
/// <remarks>
/// A name in the required format has at most <see cref="FormatMaxLength"/> characters: ASCII letters, digits,
/// <c>_</c>, <c>-</c> and <c>.</c>, starting with a letter (e.g. <c>NewCheckout</c>, <c>billing.retry-v2</c>).
/// Put details in the description, not in the name. Other names throw <see cref="ArgumentException"/>, unless an
/// existing flag or application keeps its name (a renamed flag is a new flag on the Node) through
/// <c>FeatureStateModel.WithLegacyName</c> or <c>AllowLegacyApplicationName</c>; both are obsolete and may be
/// removed in a future major version. Every name, legacy names included, is not empty, has no leading or
/// trailing whitespace, has at most <see cref="LegacyMaxLength"/> characters and contains none of
/// <c>/ \ ? # %</c> or control characters.
/// </remarks>
public static class NameLimits
{
    /// <summary>Maximum length of a name in the required format.</summary>
    public const int FormatMaxLength = 50;

    /// <summary>Maximum length of any name, legacy names included (the Node's database limit).</summary>
    public const int LegacyMaxLength = 100;
}
