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
    /// When true, the host starts even if the Node is unreachable during startup registration (or answers
    /// with a server error). Features then use their initial states — not the states set in the Manager —
    /// until the Node becomes reachable, and registration is retried in the background. Use it only when
    /// running with the initial states is better than not starting.
    /// </summary>
    bool AllowStartWithoutNode { get; }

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
    /// File where the client saves the feature states it synchronizes from the Node every
    /// <see cref="StateSyncInterval"/>, and from which it takes the states at startup until the Node
    /// answers. <c>null</c> (default): nothing is saved, as before. In a container, put the file on a volume.
    /// </summary>
    string? StateFilePath { get; }

    /// <summary>
    /// A state file synchronized longer ago than this is ignored at startup, and features use their initial
    /// states. <c>null</c> (default): a file of any age is used; its age is logged.
    /// </summary>
    TimeSpan? MaxStateFileAge { get; }

    /// <summary>
    /// How often the states are synchronized from the Node into <see cref="StateFilePath"/>. Default 1 hour.
    /// </summary>
    TimeSpan StateSyncInterval { get; }
}
