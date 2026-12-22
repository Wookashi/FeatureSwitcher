namespace Wookashi.FeatureSwitcher.Client.Abstraction;

/// <summary>
/// Settings used to connect the application to its Feature Switcher Node.
/// </summary>
public interface IFeatureSwitcherBasicClientConfiguration
{
    /// <summary>
    /// Name under which the application registers on the Node and appears in the Manager.
    /// </summary>
    string ApplicationName { get; }

    /// <summary>
    /// Environment of the application (e.g. "Development", "Production"); must match the Node's environment.
    /// </summary>
    string EnvironmentName { get; }

    /// <summary>
    /// Address of the Feature Switcher Node for this environment.
    /// </summary>
    Uri NodeAddress { get; }

    /// <summary>
    /// Maximum time to wait for a single request to the Node before treating it as unreachable and
    /// falling back to the cached feature state. Keep this short — the Node is expected to run close
    /// to the application, so a slow response is itself a sign it's degraded.
    /// </summary>
    TimeSpan RequestTimeout { get; }

    /// <summary>
    /// After the Node is found unreachable, how long to keep serving cached state without contacting
    /// the Node again. Acts as a simple circuit breaker so a prolonged Node/Manager outage doesn't cost
    /// every feature check the full <see cref="RequestTimeout"/>.
    /// </summary>
    TimeSpan CircuitBreakDuration { get; }

    /// <summary>
    /// Whether the client keeps a state file: it saves the feature states it synchronizes from the Node every
    /// <see cref="StateSyncInterval"/>, and when the Node is unavailable at startup the application starts on
    /// the states from the file. Without a usable file the application does not start until the Node answers.
    /// <c>false</c>: no file is read or written, and the application never starts without the Node.
    /// </summary>
    bool UseStateFile { get; }

    /// <summary>
    /// Where the state file is kept. <c>null</c>: the default location,
    /// <c>&lt;LocalApplicationData&gt;/FeatureSwitcher/&lt;application&gt;-&lt;environment&gt;.json</c>, writable only
    /// by the account running the application. In a container, put the file on a volume.
    /// </summary>
    string? StateFilePath { get; }

    /// <summary>
    /// A state file synchronized longer ago than this is not used at startup.
    /// </summary>
    TimeSpan MaxStateFileAge { get; }

    /// <summary>
    /// How often the states are synchronized from the Node into <see cref="StateFilePath"/>. Default 30 minutes.
    /// </summary>
    TimeSpan StateSyncInterval { get; }
}
