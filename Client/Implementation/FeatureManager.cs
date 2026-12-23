using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wookashi.FeatureSwitcher.Client.Abstraction;
using Wookashi.FeatureSwitcher.Client.Abstraction.Exceptions;
using Wookashi.FeatureSwitcher.Client.Abstraction.Models;
using Wookashi.FeatureSwitcher.Client.Implementation.Models;

namespace Wookashi.FeatureSwitcher.Client.Implementation;

/// <summary>
/// Manages feature flags for your application.
/// Communicates with a Feature Switcher Node to get feature states.
/// Falls back to cached local states when the node is unreachable.
/// </summary>
public class FeatureManager : IFeatureManager
{
    /// <summary>
    /// Name of the named <see cref="HttpClient"/> used to talk to the Node. Register it via
    /// <c>IServiceCollection.AddHttpClient(FeatureManager.NodeHttpClientName, ...)</c> to customize
    /// handler-level behavior (e.g. proxies). Request-level timeout is already enforced independently
    /// of this client's own <see cref="HttpClient.Timeout"/> — see <see cref="_requestTimeout"/>.
    /// </summary>
    internal const string NodeHttpClientName = "FeatureSwitcherNode";

    // The features with their names as read and checked once at construction; see RegisteredFeature.
    private readonly List<RegisteredFeature> _features;
    private readonly string _appName;
    private readonly string _environmentName;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly Uri _nodeAddress;
    private readonly ILogger<FeatureManager> _logger;
    private readonly TimeSpan _requestTimeout;
    private readonly TimeSpan _circuitBreakDuration;
    private long _circuitOpenUntilTicks;
    private volatile bool _isRegistered;
    private volatile bool _isNodeReachable;
    private long _lastNodeContactTicks;
    private long _statesFromFileSynchronizedAtTicks;

    // Features the Node answered 404 for, so the warning is logged once per feature, not on every read.
    private readonly ConcurrentDictionary<string, byte> _notRegisteredWarned = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether the features have been registered on the Node by this instance. <c>false</c> after a start
    /// without the Node (from the state file) until the background registration succeeds; until then,
    /// features that are new to the Node use their initial states.
    /// </summary>
    public bool IsRegistered => _isRegistered;

    /// <summary>
    /// Whether the last request to the Node (registration or state read) got a response. While
    /// <c>false</c>, feature checks return the last known states — or the initial states if the Node has
    /// not been reached since startup. Updated only by requests, so it reflects the latest feature check.
    /// </summary>
    public bool IsNodeReachable => _isNodeReachable;

    /// <summary>
    /// When the Node last responded to this instance (UTC), or <c>null</c> if it never has.
    /// </summary>
    public DateTimeOffset? LastNodeContactAt
    {
        get
        {
            var ticks = Interlocked.Read(ref _lastNodeContactTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    /// <summary>
    /// When the states taken from the state file at startup were synchronized (UTC), or <c>null</c> if no
    /// state file was used (ADR 0009).
    /// </summary>
    internal DateTimeOffset? StatesFromFileSynchronizedAt
    {
        get
        {
            var ticks = Interlocked.Read(ref _statesFromFileSynchronizedAtTicks);
            return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }

    /// <summary>
    /// Creates a new FeatureManager.
    /// </summary>
    /// <param name="applicationName">Unique name for your application.</param>
    /// <param name="environmentName">Environment name (e.g., "Development", "Production").</param>
    /// <param name="nodeAddress">URI of the Feature Switcher Node service.</param>
    /// <param name="features">List of features to manage.</param>
    /// <param name="httpClientFactory">HTTP client factory for making requests.</param>
    /// <param name="logger">Optional logger. Defaults to NullLogger if not provided.</param>
    /// <param name="requestTimeout">
    /// Maximum time to wait for a single request to the Node before treating it as unreachable.
    /// Defaults to 3 seconds. Enforced independently of the underlying <see cref="HttpClient"/>'s own
    /// timeout, so it applies even if the factory hands back a client with a longer/default timeout.
    /// </param>
    /// <param name="circuitBreakDuration">
    /// After the Node is found unreachable, how long to serve cached state without contacting the Node
    /// again. Defaults to 30 seconds. Prevents a prolonged Node/Manager outage from costing every
    /// <see cref="IsFeatureEnabledAsync(string, CancellationToken)"/> call the full <paramref name="requestTimeout"/>.
    /// </param>
    /// <exception cref="ArgumentNullException">Thrown when required parameters are null.</exception>
    /// <exception cref="FeatureNameCollisionException">Thrown when feature names are not unique.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the application name or a feature name is outside the required format of
    /// <see cref="NameLimits"/> (feature names created with <see cref="FeatureStateModel.WithLegacyName"/>
    /// only have to keep the URL-safe rules), or when the details of a feature (<see cref="IFeatureDetails"/>)
    /// exceed <see cref="FeatureDetailsLimits"/>.
    /// </exception>
    public FeatureManager(
        string applicationName,
        string environmentName,
        Uri nodeAddress,
        List<IFeatureStateModel> features,
        IHttpClientFactory httpClientFactory,
        ILogger<FeatureManager>? logger = null,
        TimeSpan? requestTimeout = null,
        TimeSpan? circuitBreakDuration = null)
        : this(applicationName, environmentName, nodeAddress, features, httpClientFactory, logger,
            requestTimeout, circuitBreakDuration, allowLegacyApplicationName: false)
    {
    }

    /// <summary>
    /// Creates a FeatureManager for an existing application whose name is outside the required format of
    /// <see cref="NameLimits"/>, so its flags keep their states on the Node. Every use is a compiler warning
    /// (CS0618) and the client logs the name at startup; rename the application when you can — a renamed
    /// application gets new flags on the Node. The application name still has to keep the URL-safe rules.
    /// Parameters are the same as in the constructor.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when required parameters are null.</exception>
    /// <exception cref="FeatureNameCollisionException">Thrown when feature names are not unique.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the application name breaks the URL-safe rules of <see cref="NameLimits"/>, when a feature
    /// name is outside the required format, or when the details of a feature exceed
    /// <see cref="FeatureDetailsLimits"/>.
    /// </exception>
    [Obsolete(LegacyNames.ApplicationObsoleteMessage)]
    public static FeatureManager CreateWithLegacyApplicationName(
        string applicationName,
        string environmentName,
        Uri nodeAddress,
        List<IFeatureStateModel> features,
        IHttpClientFactory httpClientFactory,
        ILogger<FeatureManager>? logger = null,
        TimeSpan? requestTimeout = null,
        TimeSpan? circuitBreakDuration = null) =>
        new(applicationName, environmentName, nodeAddress, features, httpClientFactory, logger,
            requestTimeout, circuitBreakDuration, allowLegacyApplicationName: true);

    internal FeatureManager(
        string applicationName,
        string environmentName,
        Uri nodeAddress,
        List<IFeatureStateModel> features,
        IHttpClientFactory httpClientFactory,
        ILogger<FeatureManager>? logger,
        TimeSpan? requestTimeout,
        TimeSpan? circuitBreakDuration,
        bool allowLegacyApplicationName)
    {
        _appName = applicationName ?? throw new ArgumentNullException(nameof(applicationName));
        _environmentName = environmentName ?? throw new ArgumentNullException(nameof(environmentName));
        _nodeAddress = nodeAddress ?? throw new ArgumentNullException(nameof(nodeAddress));
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        _logger = logger ?? NullLogger<FeatureManager>.Instance;
        _requestTimeout = requestTimeout ?? TimeSpan.FromSeconds(3);
        _circuitBreakDuration = circuitBreakDuration ?? TimeSpan.FromSeconds(30);

        if (features is null)
        {
            throw new ArgumentNullException(nameof(features));
        }

        // Names are part of the Node's URLs: reject the ones that cannot work and the ones outside the
        // required format (custom IFeatureStateModel implementations bypass FeatureStateModel's check).
        // Names outside the format pass only through the explicit legacy-name exception and are logged.
        NameValidator.ValidateRequired("Application", applicationName, nameof(applicationName));
        if (!allowLegacyApplicationName)
        {
            NameValidator.ValidateFormat("Application", applicationName, nameof(applicationName), LegacyNames.ApplicationHint);
        }

        // Each name is read once and only that value is checked, registered and looked up, so a custom
        // implementation whose Name changes later cannot send an unchecked name to the Node. The initial
        // state is read at the same time, so every registration sends the same definition. The list is
        // copied: features added to the caller's list afterwards are not registered unchecked either.
        var registered = features
            .Select(feature => new RegisteredFeature(feature.Name, feature.InitialState, feature))
            .ToList();

        foreach (var feature in registered)
        {
            NameValidator.ValidateRequired("Feature", feature.Name, nameof(features));
            if (feature.Model is not FeatureStateModel { HasLegacyName: true })
            {
                NameValidator.ValidateFormat(
                    "Feature",
                    feature.Name,
                    nameof(features),
                    feature.Model is FeatureStateModel ? LegacyNames.FeatureHint : LegacyNames.CustomFeatureHint);
            }
        }

        // Validate feature names are unique
        if (registered.GroupBy(f => f.Name).Any(g => g.Count() > 1))
        {
            throw new FeatureNameCollisionException("Feature names must be unique.");
        }

        WarnAboutLegacyNames(registered);

        // Details are read once too, and only that checked copy is sent to the Node: FeatureStateModel
        // checks them when they are set, custom IFeatureDetails implementations are checked here, so an
        // invalid definition fails at startup instead of being sent to the Node, and a definition changed
        // after construction is not sent unchecked.
        foreach (var feature in registered)
        {
            if (feature.Model is IFeatureDetails details)
            {
                var description = FeatureDetailsValidator.NormalizeDescription(details.Description);
                var links = details.Links?.ToArray();
                FeatureDetailsValidator.ValidateDescription(feature.Name, description);
                FeatureDetailsValidator.ValidateLinks(feature.Name, links);
                feature.Description = description;
                feature.Links = links ?? [];
            }
        }

        _features = registered;
        LogFeaturesWithoutDescription(registered);

        _logger.LogInformation(
            "FeatureManager initialized for app '{AppName}' in environment '{Environment}' targeting node {NodeAddress} with {FeatureCount} feature(s)",
            _appName, _environmentName, _nodeAddress, _features.Count);
    }

    /// <summary>
    /// Checks if a feature is enabled.
    /// Queries the node first; falls back to cached state if unreachable.
    /// </summary>
    /// <param name="feature">Feature to check.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>True if the feature is enabled, false otherwise.</returns>
    /// <exception cref="FeatureNotRegisteredException">Thrown when the feature was not registered.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the operation is cancelled.</exception>
    public Task<bool> IsFeatureEnabledAsync(IFeatureStateModel feature, CancellationToken cancellationToken = default)
    {
        if (feature is null)
        {
            throw new ArgumentNullException(nameof(feature));
        }

        return IsFeatureEnabledAsync(feature.Name, cancellationToken);
    }

    /// <summary>
    /// Checks if a feature is enabled.
    /// Queries the node first; falls back to cached state if unreachable.
    /// </summary>
    /// <param name="featureName">Name of the feature to check.</param>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <returns>True if the feature is enabled, false otherwise.</returns>
    /// <exception cref="FeatureNotRegisteredException">Thrown when the feature was not registered.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the operation is cancelled.</exception>
    public async Task<bool> IsFeatureEnabledAsync(string featureName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var feature = _features.FirstOrDefault(f => f.Name == featureName)?.Model;
        if (feature is null)
        {
            _logger.LogWarning("Feature '{FeatureName}' is not registered", featureName);
            throw new FeatureNotRegisteredException($"Feature '{featureName}' is not registered.");
        }

        if (IsCircuitOpen())
        {
            _logger.LogDebug(
                "Node {NodeAddress} was recently unreachable — serving cached state for feature '{FeatureName}' without contacting the node",
                _nodeAddress, featureName);
            return feature.CurrentLocalState;
        }

        try
        {
            var nodeState = await GetFeatureStateFromNodeAsync(featureName, cancellationToken);
            CloseCircuit();
            if (nodeState is null)
            {
                // The Node is fine, but doesn't know this feature (e.g. registration hasn't succeeded yet,
                // or it was permanently deleted). Only this feature falls back; other features keep
                // reading their current state.
                if (_notRegisteredWarned.TryAdd(featureName, 0))
                {
                    _logger.LogWarning(
                        "Feature '{FeatureName}' is not registered on node {NodeAddress} — using its last known state ({State}) until it is registered",
                        featureName, _nodeAddress, feature.CurrentLocalState);
                }

                return feature.CurrentLocalState;
            }

            _notRegisteredWarned.TryRemove(featureName, out _);
            feature.CurrentLocalState = nodeState.Value;
            _logger.LogDebug("Feature '{FeatureName}' state retrieved from node: {State}", featureName, nodeState);
        }
        catch (NodeUnreachableException)
        {
            _isNodeReachable = false;
            OpenCircuit();
            _logger.LogWarning(
                "Node unreachable — falling back to cached state for feature '{FeatureName}': {CachedState}",
                featureName, feature.CurrentLocalState);
        }

        return feature.CurrentLocalState;
    }

    /// <summary>
    /// Registers all features with the node.
    /// Call this once during application startup.
    /// </summary>
    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <exception cref="NodeUnreachableException">Thrown when the node cannot be reached.</exception>
    /// <exception cref="EnvironmentMismatchException">Thrown when environments don't match.</exception>
    /// <exception cref="RegistrationException">Thrown when registration fails.</exception>
    /// <exception cref="OperationCanceledException">Thrown when the operation is cancelled.</exception>
    public Task RegisterFeaturesOnNodeAsync(CancellationToken cancellationToken = default)
        => RegisterFeaturesOnNodeAsync(cancellationToken, LogLevel.Error);

    /// <param name="cancellationToken">Token to cancel the operation.</param>
    /// <param name="transientFailureLevel">
    /// Log level for failures worth retrying (Node unreachable, 5xx). The background registration retries
    /// them and logs its own summary, so it passes a lower level to avoid an error on every attempt.
    /// </param>
    internal async Task RegisterFeaturesOnNodeAsync(CancellationToken cancellationToken, LogLevel transientFailureLevel)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _logger.LogDebug(
            "Registering {FeatureCount} feature(s) for app '{AppName}' on node {NodeAddress}",
            _features.Count, _appName, _nodeAddress);

        var httpClient = _httpClientFactory.CreateClient(NodeHttpClientName);
        var registrationModel = new AppRegistrationModel
        {
            AppName = _appName,
            Environment = _environmentName,
            Features = _features.Select(CreateRegistrationFeature).ToList(),
        };

        var content = new StringContent(
            JsonSerializer.Serialize(registrationModel),
            Encoding.UTF8,
            "application/json");

        using var cts = CreateRequestCts(cancellationToken);

        HttpResponseMessage response;
        try
        {
            response = await httpClient.PostAsync($"{_nodeAddress}applications", content, cts.Token);
        }
        catch (HttpRequestException ex)
        {
            // HttpClient throws HttpRequestException only when no HTTP answer came back: connection refused,
            // a connection accepted and then dropped (the socket error wrapped in an IOException), DNS or TLS
            // failures. None of them is an answer from the Node, so all of them count as an unreachable Node.
            _isNodeReachable = false;
            // Like a failed feature check: the next checks serve cached states (e.g. from the state file) without
            // waiting for the Node again; any answer from the Node closes the circuit (MarkNodeContact).
            OpenCircuit();
            _logger.Log(transientFailureLevel, ex, "Node unreachable at {NodeAddress} during feature registration", _nodeAddress);
            throw new NodeUnreachableException(ex.Message, SocketErrorCode(ex));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _isNodeReachable = false;
            OpenCircuit();
            _logger.Log(
                transientFailureLevel,
                "Node unreachable at {NodeAddress} during feature registration (no response within {Timeout})",
                _nodeAddress, _requestTimeout);
            throw new NodeUnreachableException($"Node did not respond within {_requestTimeout}.");
        }

        MarkNodeContact();

        if (response.StatusCode == (HttpStatusCode)422)
        {
            var reason = await ReadProblemDetailAsync(response)
                ?? $"Node environment doesn't match '{_environmentName}'.";
            _logger.LogError(
                "Feature registration refused because of an environment mismatch: {Reason}",
                reason);
            throw new EnvironmentMismatchException(reason);
        }

        if (!response.IsSuccessStatusCode)
        {
            // The Node explains why it refused (e.g. an invalid application name); fall back to the status text.
            var reason = await ReadProblemDetailAsync(response) ?? response.ReasonPhrase ?? "Registration failed.";
            _logger.Log(
                (int)response.StatusCode >= 500 ? transientFailureLevel : LogLevel.Error,
                "Feature registration failed with status {StatusCode}: {Reason}",
                (int)response.StatusCode, reason);
            throw new RegistrationException(reason, (int)response.StatusCode);
        }

        _isRegistered = true;
        _logger.LogInformation(
            "Successfully registered {FeatureCount} feature(s) for app '{AppName}' on node {NodeAddress}",
            _features.Count, _appName, _nodeAddress);
    }

    /// <summary>
    /// Takes the states read from the state file at startup as the last known states, so a start without the
    /// Node uses them instead of the initial states (ADR 0009). Features missing from the file keep their
    /// initial states; states of features no longer managed are ignored. Returns how many features took a state.
    /// </summary>
    internal int UseStatesFromFile(IReadOnlyDictionary<string, bool> states, DateTimeOffset synchronizedAt)
    {
        var applied = 0;
        foreach (var feature in _features)
        {
            if (states.TryGetValue(feature.Name, out var state))
            {
                feature.Model.CurrentLocalState = state;
                applied++;
            }
        }

        Interlocked.Exchange(ref _statesFromFileSynchronizedAtTicks, synchronizedAt.UtcTicks);
        return applied;
    }

    /// <summary>
    /// Asks the Node for the states of all managed features in one request that the Node does not count as a
    /// use (ADR 0009), and takes them as the last known states. Returns <c>null</c> when the Node has no such
    /// endpoint (an older Node).
    /// </summary>
    /// <exception cref="NodeUnreachableException">The Node did not respond or answered with an error.</exception>
    internal async Task<IReadOnlyDictionary<string, bool>?> SynchronizeStatesAsync(CancellationToken cancellationToken)
    {
        using var cts = CreateRequestCts(cancellationToken);
        HttpResponseMessage response;
        try
        {
            var httpClient = _httpClientFactory.CreateClient(NodeHttpClientName);
            var content = new StringContent(
                JsonSerializer.Serialize(_features.Select(f => f.Name).ToList()),
                Encoding.UTF8,
                "application/json");
            response = await httpClient.PostAsync(
                $"{_nodeAddress}applications/{Uri.EscapeDataString(_appName)}/states", content, cts.Token);
        }
        catch (HttpRequestException ex)
        {
            throw new NodeUnreachableException(ex.Message);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new NodeUnreachableException($"Node did not respond within {_requestTimeout}.");
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            MarkNodeContact();
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new NodeUnreachableException(
                $"Node answered {(int)response.StatusCode} {response.ReasonPhrase} to the state synchronization.");
        }

        Dictionary<string, bool>? states;
        try
        {
            states = JsonSerializer.Deserialize<Dictionary<string, bool>>(await response.Content.ReadAsStringAsync());
        }
        catch (JsonException ex)
        {
            throw new NodeUnreachableException($"Node answered the state synchronization with an unexpected body: {ex.Message}");
        }

        MarkNodeContact();
        states ??= new Dictionary<string, bool>();
        foreach (var feature in _features)
        {
            if (states.TryGetValue(feature.Name, out var state))
            {
                feature.Model.CurrentLocalState = state;
            }
        }

        return states;
    }

    /// <summary>
    /// Logs once at startup the names that passed only through the legacy-name exception, so they can be
    /// renamed as the flags are retired. Names that follow the format are not listed, even when created
    /// through the exception.
    /// </summary>
    private void WarnAboutLegacyNames(List<RegisteredFeature> features)
    {
        var legacy = new List<string>();
        if (NameValidator.FormatProblem(_appName) is { } appProblem)
        {
            legacy.Add($"application '{_appName}' ({appProblem})");
        }

        foreach (var feature in features)
        {
            if (NameValidator.FormatProblem(feature.Name) is { } problem)
            {
                legacy.Add($"feature '{feature.Name}' ({problem})");
            }
        }

        if (legacy.Count > 0)
        {
            _logger.LogWarning(
                "{Count} name(s) are outside the required format ({Format}) and work only through the legacy-name " +
                "exception (FeatureStateModel.WithLegacyName, AllowLegacyApplicationName). They may stop working " +
                "in a future major version of the client; rename them as the flags are retired — a renamed flag is " +
                "a new flag on the Node. Names: {Names}",
                legacy.Count, NameValidator.FormatDescription, string.Join("; ", legacy));
        }
    }

    /// <summary>
    /// Logs once at startup the features registered without a description, so it is visible where the code
    /// runs that whoever switches them in the Manager will not know what they do.
    /// </summary>
    private void LogFeaturesWithoutDescription(List<RegisteredFeature> features)
    {
        var undescribed = features.Where(f => f.Description is null).Select(f => f.Name).ToList();
        if (undescribed.Count > 0)
        {
            _logger.LogInformation(
                "{Count} feature(s) have no description: {Names}. The Manager shows the description and links to whoever " +
                "switches the flag, so say what the flag does and what happens when it is off. Add both in the constructor: " +
                "new FeatureStateModel(name, initialState, description: \"\"\" ... \"\"\", links: [\"https://...\", " +
                "new(\"Runbook\", \"https://...\")]). The description can span several lines in a raw string literal " +
                "(\"\"\" ... \"\"\"): a blank line starts a paragraph, lines starting with \"- \" form a bullet list and " +
                "http(s) URLs become links, up to {MaxLength} characters. Links can point to a ticket, documentation, a " +
                "runbook or a dashboard. See \"Describing features\" in the client README",
                undescribed.Count, string.Join(", ", undescribed), FeatureDetailsLimits.MaxDescriptionLength);
        }
    }

    private static AppRegistrationModel.RegisterFeatureStateModel CreateRegistrationFeature(RegisteredFeature feature)
    {
        var model = new AppRegistrationModel.RegisterFeatureStateModel(feature.Name, feature.InitialState)
        {
            Description = feature.Description,
        };
        if (feature.Links.Count > 0)
        {
            model.Links = feature.Links
                .Select(l => new AppRegistrationModel.RegisterFeatureLinkModel(l.Url.AbsoluteUri, l.Title))
                .ToList();
        }

        return model;
    }

    /// <summary>
    /// The socket error code anywhere in the exception chain, or 0. A dropped connection wraps it in an
    /// IOException, so it is not always the direct inner exception.
    /// </summary>
    private static int SocketErrorCode(Exception ex)
    {
        for (var inner = ex.InnerException; inner is not null; inner = inner.InnerException)
        {
            if (inner is SocketException socketEx)
            {
                return socketEx.ErrorCode;
            }
        }

        return 0;
    }

    private void MarkNodeContact()
    {
        _isNodeReachable = true;
        Interlocked.Exchange(ref _lastNodeContactTicks, DateTime.UtcNow.Ticks);
        // Any answer from the Node (registration, synchronization, a feature check) proves it is back, so
        // feature checks stop serving cached states right away instead of waiting out the circuit break.
        CloseCircuit();
    }

    /// <summary>
    /// Returns the feature's state on the Node, or <c>null</c> when the Node responded that the feature is
    /// not registered there (404) — the Node itself is fine in that case.
    /// </summary>
    private async Task<bool?> GetFeatureStateFromNodeAsync(string featureName, CancellationToken cancellationToken)
    {
        using var cts = CreateRequestCts(cancellationToken);
        try
        {
            var httpClient = _httpClientFactory.CreateClient(NodeHttpClientName);

            _logger.LogDebug(
                "Querying state of feature '{FeatureName}' for app '{AppName}' from node {NodeAddress}",
                featureName, _appName, _nodeAddress);

            var response = await httpClient.GetAsync(
                $"{_nodeAddress}applications/{Uri.EscapeDataString(_appName)}/features/{Uri.EscapeDataString(featureName)}/state/",
                cts.Token);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                MarkNodeContact();
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "Node returned non-success status {StatusCode} for feature '{FeatureName}'",
                    (int)response.StatusCode, featureName);
                throw new NodeUnreachableException(response.ReasonPhrase ?? "Node request failed.");
            }

            var responseBody = await response.Content.ReadAsStringAsync();
            var state = JsonSerializer.Deserialize<bool>(responseBody);
            MarkNodeContact();
            return state;
        }
        catch (HttpRequestException ex)
        {
            // No HTTP answer came back (refused, dropped, DNS, TLS); see RegisterFeaturesOnNodeAsync.
            _logger.LogWarning(ex, "No answer from the node while querying state of feature '{FeatureName}'", featureName);
            throw new NodeUnreachableException(ex.Message, SocketErrorCode(ex));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(
                "No response from node within {Timeout} while querying state of feature '{FeatureName}'",
                _requestTimeout, featureName);
            throw new NodeUnreachableException($"Node did not respond within {_requestTimeout}.");
        }
        catch (NodeUnreachableException)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unexpected error while querying state of feature '{FeatureName}'", featureName);
            throw new NodeUnreachableException(ex.Message);
        }
    }

    // Longer explanations are cut, so a misbehaving server cannot flood the log.
    private const int MaxProblemDetailLength = 500;

    /// <summary>
    /// The "detail" (or else "title") of a problem details response, without control characters, or
    /// <c>null</c> when the body is not one. Never throws.
    /// </summary>
    internal static async Task<string?> ReadProblemDetailAsync(HttpResponseMessage response)
    {
        try
        {
            var body = await response.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? text = null;
            foreach (var name in new[] { "detail", "title" })
            {
                if (document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(value.GetString()))
                {
                    text = value.GetString();
                    break;
                }
            }

            if (text is null)
            {
                return null;
            }

            var clean = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            return clean.Length > MaxProblemDetailLength ? clean.Substring(0, MaxProblemDetailLength) + "…" : clean;
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException or InvalidOperationException or ObjectDisposedException)
        {
            return null;
        }
    }

    private CancellationTokenSource CreateRequestCts(CancellationToken cancellationToken)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(_requestTimeout);
        return cts;
    }

    private bool IsCircuitOpen()
    {
        var openUntilTicks = Interlocked.Read(ref _circuitOpenUntilTicks);
        return openUntilTicks != 0 && DateTime.UtcNow.Ticks < openUntilTicks;
    }

    private void OpenCircuit()
    {
        Interlocked.Exchange(ref _circuitOpenUntilTicks, DateTime.UtcNow.Add(_circuitBreakDuration).Ticks);
    }

    private void CloseCircuit()
    {
        Interlocked.Exchange(ref _circuitOpenUntilTicks, 0);
    }

    /// <summary>
    /// A managed feature with its name, initial state and details as read and checked at construction.
    /// Registration and lookups use these values, never <see cref="IFeatureStateModel.Name"/>,
    /// <see cref="IFeatureStateModel.InitialState"/> or <see cref="IFeatureDetails"/> again.
    /// </summary>
    private sealed class RegisteredFeature(string name, bool initialState, IFeatureStateModel model)
    {
        public string Name { get; } = name;

        public bool InitialState { get; } = initialState;

        public IFeatureStateModel Model { get; } = model;

        /// <summary>Normalized, checked description; <c>null</c> when none or not an <see cref="IFeatureDetails"/>.</summary>
        public string? Description { get; set; }

        /// <summary>Checked copy of the links; empty when none or not an <see cref="IFeatureDetails"/>.</summary>
        public IReadOnlyList<FeatureLink> Links { get; set; } = [];
    }
}
