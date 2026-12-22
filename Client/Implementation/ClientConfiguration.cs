using Wookashi.FeatureSwitcher.Client.Abstraction;

namespace Wookashi.FeatureSwitcher.Client.Implementation;

/// <summary>
/// Settings used to connect the application to its Feature Switcher Node; pass it to
/// <c>AddFeatureFlags</c>.
/// </summary>
/// <param name="applicationName">Name under which the application registers on the Node and appears in the Manager.</param>
/// <param name="environmentName">Environment of the application; must match the Node's environment.</param>
/// <param name="nodeAddress">Address of the Feature Switcher Node for this environment.</param>
/// <param name="requestTimeout">Maximum time to wait for a single request to the Node. Defaults to 3 seconds.</param>
/// <param name="circuitBreakDuration">How long to serve cached states without contacting an unreachable Node. Defaults to 30 seconds.</param>
/// <param name="useStateFile">Keep a state file, so the application can start without the Node (ADR 0009). Defaults to <c>true</c>.</param>
/// <param name="stateFilePath">Where the state file is kept. Defaults to <c>null</c>: the default location.</param>
/// <param name="maxStateFileAge">Do not use a state file synchronized longer ago than this. Defaults to 3 days.</param>
/// <param name="stateSyncInterval">How often states are synchronized into the state file, from 1 minute to 24 hours. Defaults to 30 minutes.</param>
/// <exception cref="ArgumentNullException"><paramref name="nodeAddress"/> is null.</exception>
/// <exception cref="ArgumentException">
/// <paramref name="stateFilePath"/> is empty or set while <paramref name="useStateFile"/> is <c>false</c>,
/// <paramref name="stateSyncInterval"/> is outside 1 minute to 24 hours, or <paramref name="maxStateFileAge"/>
/// is shorter than <paramref name="stateSyncInterval"/>.
/// </exception>
public sealed class FeatureSwitcherBasicClientConfiguration(
    string applicationName,
    string environmentName,
    Uri? nodeAddress,
    TimeSpan? requestTimeout = null,
    TimeSpan? circuitBreakDuration = null,
    bool useStateFile = true,
    string? stateFilePath = null,
    TimeSpan? maxStateFileAge = null,
    TimeSpan? stateSyncInterval = null)
    : IFeatureSwitcherBasicClientConfiguration
{
    /// <inheritdoc />
    public string ApplicationName { get; } = applicationName;

    /// <inheritdoc />
    public string EnvironmentName { get; } = environmentName;

    /// <inheritdoc />
    public Uri NodeAddress { get; } = nodeAddress ?? throw new ArgumentNullException(nameof(nodeAddress));

    /// <inheritdoc />
    public TimeSpan RequestTimeout { get; } = requestTimeout ?? TimeSpan.FromSeconds(3);

    /// <inheritdoc />
    public TimeSpan CircuitBreakDuration { get; } = circuitBreakDuration ?? TimeSpan.FromSeconds(30);

    /// <summary>Shortest allowed <see cref="StateSyncInterval"/>.</summary>
    public static readonly TimeSpan MinStateSyncInterval = TimeSpan.FromMinutes(1);

    /// <summary>Longest allowed <see cref="StateSyncInterval"/>.</summary>
    public static readonly TimeSpan MaxStateSyncInterval = TimeSpan.FromHours(24);

    /// <summary>Default <see cref="MaxStateFileAge"/>.</summary>
    public static readonly TimeSpan DefaultMaxStateFileAge = TimeSpan.FromDays(3);

    /// <summary>Default <see cref="StateSyncInterval"/>.</summary>
    public static readonly TimeSpan DefaultStateSyncInterval = TimeSpan.FromMinutes(30);

    /// <inheritdoc />
    public bool UseStateFile { get; } = useStateFile;

    /// <inheritdoc />
    public string? StateFilePath { get; } = ValidateStateFilePath(stateFilePath, useStateFile);

    /// <inheritdoc />
    public TimeSpan StateSyncInterval { get; } = ValidateSyncInterval(stateSyncInterval ?? DefaultStateSyncInterval);

    /// <inheritdoc />
    public TimeSpan MaxStateFileAge { get; } =
        ValidateMaxAge(maxStateFileAge ?? DefaultMaxStateFileAge, ValidateSyncInterval(stateSyncInterval ?? DefaultStateSyncInterval));

    private static string? ValidateStateFilePath(string? path, bool useStateFile)
    {
        if (path is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException(
                "The state file path must not be empty; pass null for the default location.", "stateFilePath");
        }

        if (!useStateFile)
        {
            throw new ArgumentException(
                "The state file path is set, but useStateFile is false; remove one of them.", "stateFilePath");
        }

        return path;
    }

    private static TimeSpan ValidateSyncInterval(TimeSpan interval) =>
        interval < MinStateSyncInterval || interval > MaxStateSyncInterval
            ? throw new ArgumentException(
                $"The state sync interval must be between {MinStateSyncInterval} and {MaxStateSyncInterval}; it is {interval}.",
                "stateSyncInterval")
            : interval;

    // A limit shorter than the interval would make the file too old most of the time.
    private static TimeSpan ValidateMaxAge(TimeSpan maxAge, TimeSpan interval) =>
        maxAge < interval
            ? throw new ArgumentException(
                $"The maximum state file age ({maxAge}) must not be shorter than the state sync interval ({interval}), " +
                "otherwise the file would be too old most of the time.",
                "maxStateFileAge")
            : maxAge;

    /// <summary>
    /// Accepts an <see cref="ApplicationName"/> outside the required format of
    /// <see cref="Abstraction.Models.NameLimits"/> for an existing application, so its flags keep their
    /// states on the Node. Every use is a compiler warning (CS0618) and the client logs the name at startup;
    /// rename the application when you can — a renamed application gets new flags on the Node. The name still
    /// has to keep the URL-safe rules. Defaults to <c>false</c>.
    /// </summary>
    /// <example>
    /// <code>
    /// #pragma warning disable CS0618 // existing application, rename when possible
    /// var configuration = new FeatureSwitcherBasicClientConfiguration("Sklep internetowy", "production", nodeAddress)
    /// {
    ///     AllowLegacyApplicationName = true,
    /// };
    /// #pragma warning restore CS0618
    /// </code>
    /// </example>
    [Obsolete(LegacyNames.ApplicationObsoleteMessage)]
    public bool AllowLegacyApplicationName
    {
        get => LegacyApplicationNameAllowed;
        set => LegacyApplicationNameAllowed = value;
    }

    /// <summary>
    /// Value of <see cref="AllowLegacyApplicationName"/>, read by the client without the obsolete warning.
    /// </summary>
    internal bool LegacyApplicationNameAllowed { get; private set; }
}
