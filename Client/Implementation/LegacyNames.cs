namespace Wookashi.FeatureSwitcher.Client.Implementation;

/// <summary>
/// Texts of the legacy-name exception: names outside the required format (see
/// <see cref="Abstraction.Models.NameLimits"/>) are accepted only when the code asks for it explicitly,
/// through members marked <c>[Obsolete]</c>, so every use shows up as a compiler warning.
/// </summary>
internal static class LegacyNames
{
    /// <summary>
    /// <c>[Obsolete]</c> message of <see cref="FeatureStateModel.WithLegacyName"/>.
    /// </summary>
    internal const string FeatureObsoleteMessage =
        "Feature names longer than 50 characters or outside the format (ASCII letters, digits, '_', '-', '.', " +
        "starting with a letter) are kept only for existing flags and will stop working in a future major " +
        "version. Rename the flag when you can: a renamed flag is a new flag on the Node.";

    /// <summary>
    /// <c>[Obsolete]</c> message of the application-name exception.
    /// </summary>
    internal const string ApplicationObsoleteMessage =
        "Application names longer than 50 characters or outside the format (ASCII letters, digits, '_', '-', '.', " +
        "starting with a letter) are kept only for existing applications and will stop working in a future " +
        "major version. Rename the application when you can: a renamed application gets new flags on the Node.";

    /// <summary>
    /// How to keep the name of an existing flag, for <see cref="FeatureStateModel"/>.
    /// </summary>
    internal const string FeatureHint =
        "To keep the name of an existing flag (a renamed flag is a new flag on the Node, starting from its " +
        "initial state), create it with FeatureStateModel.WithLegacyName(...).";

    /// <summary>
    /// How to keep the name of an existing flag, for custom <c>IFeatureStateModel</c> implementations.
    /// </summary>
    internal const string CustomFeatureHint =
        "Custom IFeatureStateModel implementations must follow the format; to keep the name of an existing " +
        "flag, create it with FeatureStateModel.WithLegacyName(...).";

    /// <summary>
    /// How to keep the name of an existing application.
    /// </summary>
    internal const string ApplicationHint =
        "To keep the name of an existing application (a renamed application gets new flags on the Node), set " +
        "AllowLegacyApplicationName on FeatureSwitcherBasicClientConfiguration or create the manager with " +
        "FeatureManager.CreateWithLegacyApplicationName(...).";
}
