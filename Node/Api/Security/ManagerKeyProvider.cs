using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Node.Api.Configuration;

namespace Wookashi.FeatureSwitcher.Node.Api.Security;

/// <summary>
/// Knows the Manager's public signing keys and whether the Manager signs at all. Everything is
/// learned from <c>{ManagerSettings:Url}/api/node-auth/keys</c> — the same Manager the node already
/// trusts with its registration — so nothing has to be configured, and any lost or rotated key heals
/// on the next request:
/// <list type="bullet">
/// <item>a token with an unknown key id triggers a fetch,</item>
/// <item>the keys are fetched again every <see cref="KeyRefreshInterval"/>, so keys the Manager retired stop being trusted,</item>
/// <item>200 with keys = the Manager signs; 404 or its web UI page (HTML) = the Manager predates signing,</item>
/// <item>any other outcome keeps what was known before (the Manager being down changes nothing),</item>
/// <item>what was learned is stored in the node database, so a restarted node verifies without the Manager.</item>
/// </list>
/// Fetches are limited to one per <see cref="MinFetchInterval"/>; concurrent callers share it.
/// </summary>
internal sealed class ManagerKeyProvider
{
    internal const string KeysPath = "api/node-auth/keys";
    internal const string HttpClientName = "ManagerKeys";
    /// <summary>
    /// Fetches for an unknown key id are at most this often, so requests with made-up key ids cannot
    /// flood the Manager. A request never gives up because of this limit: it waits for the next fetch.
    /// </summary>
    internal static readonly TimeSpan MinFetchInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// How often a request without a token may re-check whether the Manager signs, so the node notices
    /// a Manager that was downgraded. Such requests do not wait: they use what is known.
    /// </summary>
    internal static readonly TimeSpan UnsignedRecheckInterval = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How often the keys are fetched without a reason. Without it a node would trust a retired key until the
    /// Manager's next rotation; with it, at most this long after the Manager stops publishing the key.
    /// </summary>
    internal static readonly TimeSpan KeyRefreshInterval = TimeSpan.FromDays(1);

    /// <summary>Kept well under the Manager's 5 s request timeout: a fetch can run inside a Manager request.</summary>
    internal static readonly TimeSpan FetchTimeout = TimeSpan.FromSeconds(3);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ManagerKeyProvider> _logger;
    private readonly string? _keysUrl;
    private readonly SemaphoreSlim _fetchLock = new(1, 1);
    private readonly Lock _loadLock = new();

    private volatile TrustState _state = TrustState.Empty;
    private bool _loaded;
    private DateTimeOffset _lastFetchStarted = DateTimeOffset.MinValue;

    public ManagerKeyProvider(
        IOptions<ManagerSettings> managerSettings,
        IHttpClientFactory httpClientFactory,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<ManagerKeyProvider> logger)
    {
        _httpClientFactory = httpClientFactory;
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _logger = logger;
        _keysUrl = BuildKeysUrl(managerSettings.Value.Url);
        AllowUnsignedRequestsUntilManagerSigns = managerSettings.Value.AllowUnsignedRequestsUntilManagerSigns;
    }

    /// <summary>False when no Manager URL is configured: no key can be learned, so no signature can be verified.</summary>
    public bool CanFetchKeys => _keysUrl is not null;

    /// <summary><c>ManagerSettings:AllowUnsignedRequestsUntilManagerSigns</c>: unsigned requests from a non-signing Manager are accepted.</summary>
    public bool AllowUnsignedRequestsUntilManagerSigns { get; }

    /// <summary>
    /// True when Manager requests without a valid signature are rejected: always, unless
    /// <see cref="AllowUnsignedRequestsUntilManagerSigns"/> is on and the Manager has not been seen signing.
    /// </summary>
    public bool IsSignatureRequired => !AllowUnsignedRequestsUntilManagerSigns || Mode == ManagerSignatureMode.Signing;

    public ManagerSignatureMode Mode
    {
        get
        {
            EnsureLoaded();
            return _state.Mode;
        }
    }

    /// <summary>The key with this id, fetching the Manager's current keys once if it is not known yet.</summary>
    public async Task<ManagerPublicKeyDto?> FindKeyAsync(string kid)
    {
        EnsureLoaded();
        if (_state.Keys.TryGetValue(kid, out var key))
        {
            return key;
        }

        await RefreshAsync(RefreshKind.UnknownKey, _timeProvider.GetUtcNow());
        return _state.Keys.GetValueOrDefault(kid);
    }

    /// <summary>
    /// Whether a request that came without a token is accepted: only with <see cref="AllowUnsignedRequestsUntilManagerSigns"/>
    /// on and while the Manager is not known to sign. With the flag on, the Manager is re-checked now and
    /// then (see <see cref="UnsignedRecheckInterval"/>); with it off, nothing is fetched.
    /// </summary>
    public async Task<bool> AcceptsUnsignedRequestAsync()
    {
        if (!AllowUnsignedRequestsUntilManagerSigns)
        {
            return false;
        }

        EnsureLoaded();
        await RefreshAsync(RefreshKind.UnsignedRecheck, _timeProvider.GetUtcNow());
        return _state.Mode != ManagerSignatureMode.Signing;
    }

    /// <summary>Loads the stored state (once) and fetches the Manager's keys; used at startup.</summary>
    public Task InitializeAsync()
    {
        EnsureLoaded();
        return RefreshAsync(RefreshKind.Startup, _timeProvider.GetUtcNow());
    }

    /// <summary>
    /// Fetches the Manager's current keys, so keys it no longer publishes are dropped. Only a list of keys is
    /// taken: an answer that looks like a Manager without signing (404, its web page) or no answer keeps what
    /// is known, so a proxy error or a deployment never changes how the node verifies.
    /// </summary>
    public Task RefreshKeysAsync()
    {
        EnsureLoaded();
        return RefreshAsync(RefreshKind.Scheduled, _timeProvider.GetUtcNow());
    }

    private async Task RefreshAsync(RefreshKind kind, DateTimeOffset requestedAt)
    {
        if (_keysUrl is null)
        {
            return;
        }

        await _fetchLock.WaitAsync();
        try
        {
            var sinceLastFetch = _timeProvider.GetUtcNow() - _lastFetchStarted;
            switch (kind)
            {
                // A fetch that started after this request arrived already saw everything the Manager
                // could have signed it with (waiting callers are served by the fetch before them).
                case RefreshKind.UnknownKey when _lastFetchStarted >= requestedAt:
                    return;
                case RefreshKind.UnknownKey when sinceLastFetch < MinFetchInterval:
                    await Task.Delay(MinFetchInterval - sinceLastFetch, _timeProvider);
                    break;
                case RefreshKind.UnsignedRecheck when sinceLastFetch < UnsignedRecheckInterval:
                    return;
            }

            _lastFetchStarted = _timeProvider.GetUtcNow();
            var fetched = await FetchAsync();
            if (fetched is null)
            {
                return;
            }

            if (kind == RefreshKind.Scheduled && fetched.Mode != ManagerSignatureMode.Signing)
            {
                _logger.LogWarning("The scheduled fetch of the Manager signing keys from {Url} got no keys; keeping the known keys", _keysUrl);
                return;
            }

            var previous = _state;
            _state = fetched;
            LogChange(previous, fetched);
            Persist(fetched);
        }
        finally
        {
            _fetchLock.Release();
        }
    }

    private async Task<TrustState?> FetchAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(FetchTimeout);
            var client = _httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(_keysUrl, cts.Token);

            // A Manager that predates signing has no keys endpoint: depending on the version it answers
            // 404, or 200 with the web UI's index.html (its SPA fallback serves unknown paths).
            if (response.StatusCode == HttpStatusCode.NotFound || IsHtml(response))
            {
                return new TrustState(ManagerSignatureMode.Legacy, new Dictionary<string, ManagerPublicKeyDto>());
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Fetching Manager signing keys from {Url} failed with HTTP {StatusCode}; keeping the known keys",
                    _keysUrl, (int)response.StatusCode);
                return null;
            }

            var body = await response.Content.ReadAsStringAsync(cts.Token);
            var keys = ParseKeys(body);
            if (keys is null)
            {
                _logger.LogWarning("Manager signing keys from {Url} could not be read; keeping the known keys", _keysUrl);
                return null;
            }

            return new TrustState(ManagerSignatureMode.Signing, keys);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            _logger.LogWarning("Manager at {Url} not reachable for its signing keys ({Error}); keeping the known keys",
                _keysUrl, ex.Message);
            return null;
        }
        catch (Exception ex)
        {
            // Anything unexpected must not fail the Manager request that triggered the fetch: the node
            // keeps verifying with the keys it knows, exactly as when the Manager is unreachable.
            _logger.LogError(ex, "Fetching Manager signing keys from {Url} failed unexpectedly; keeping the known keys", _keysUrl);
            return null;
        }
    }

    private static bool IsHtml(HttpResponseMessage response) =>
        response.IsSuccessStatusCode
        && string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase);

    internal static Dictionary<string, ManagerPublicKeyDto>? ParseKeys(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("keys", out var keysElement) || keysElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var keys = new Dictionary<string, ManagerPublicKeyDto>(StringComparer.Ordinal);
            foreach (var key in keysElement.EnumerateArray())
            {
                var kty = key.TryGetProperty("kty", out var k) ? k.GetString() : null;
                var crv = key.TryGetProperty("crv", out var c) ? c.GetString() : null;
                var kid = key.TryGetProperty("kid", out var i) ? i.GetString() : null;
                var x = key.TryGetProperty("x", out var xe) ? xe.GetString() : null;
                var y = key.TryGetProperty("y", out var ye) ? ye.GetString() : null;

                // Only P-256 keys are usable for ES256; anything else is skipped, not trusted.
                if (kty == "EC" && crv == "P-256" && !string.IsNullOrEmpty(kid) && kid.Length <= 64
                    && !string.IsNullOrEmpty(x) && x.Length <= 64 && !string.IsNullOrEmpty(y) && y.Length <= 64)
                {
                    keys[kid] = new ManagerPublicKeyDto(kid, x, y);
                }
            }

            return keys;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded)
        {
            return;
        }

        lock (_loadLock)
        {
            if (_loaded)
            {
                return;
            }

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var stored = scope.ServiceProvider.GetRequiredService<IManagerTrustRepository>().Load();
                if (stored is not null && _state.Mode == ManagerSignatureMode.Unknown)
                {
                    _state = new TrustState(stored.Mode, stored.Keys.ToDictionary(k => k.Kid, StringComparer.Ordinal));
                    _logger.LogInformation("Loaded stored Manager signature mode {Mode} with {Count} key(s)", stored.Mode, stored.Keys.Count);
                }
            }
            catch (Exception ex)
            {
                // Without the stored state the node still learns everything from the Manager.
                _logger.LogWarning(ex, "Could not load the stored Manager signing keys; they will be fetched from the Manager");
            }

            _loaded = true;
        }
    }

    private void Persist(TrustState state)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            scope.ServiceProvider.GetRequiredService<IManagerTrustRepository>().Save(
                new ManagerTrustDto(state.Mode, state.Keys.Values.ToList(), _timeProvider.GetUtcNow().UtcDateTime));
        }
        catch (Exception ex)
        {
            // The keys are in memory and verification works; only a restart without the Manager is affected.
            _logger.LogWarning(ex, "Could not store the Manager signing keys; verification continues with the keys in memory");
        }
    }

    private void LogChange(TrustState previous, TrustState current)
    {
        if (previous.Mode != current.Mode)
        {
            if (current.Mode == ManagerSignatureMode.Legacy && AllowUnsignedRequestsUntilManagerSigns)
            {
                _logger.LogWarning("The Manager does not sign its requests (older version); ManagerSettings:AllowUnsignedRequestsUntilManagerSigns is on, so requests without a signature are accepted until it is upgraded");
            }
            else if (current.Mode == ManagerSignatureMode.Legacy)
            {
                _logger.LogError("The Manager does not sign its requests (older version), so this node refuses them. Upgrade the Manager, or set ManagerSettings:AllowUnsignedRequestsUntilManagerSigns=true on this node for the time of the upgrade");
            }
            else
            {
                _logger.LogInformation("The Manager signs its requests; only signed Manager requests are accepted ({Count} key(s))", current.Keys.Count);
            }
        }
        else if (!previous.Keys.Keys.ToHashSet().SetEquals(current.Keys.Keys))
        {
            _logger.LogInformation("Manager signing keys updated ({Count} key(s))", current.Keys.Count);
        }
    }

    private static string? BuildKeysUrl(string? managerUrl)
    {
        if (string.IsNullOrWhiteSpace(managerUrl) || !Uri.TryCreate(managerUrl.TrimEnd('/') + "/", UriKind.Absolute, out var baseUri))
        {
            return null;
        }

        return new Uri(baseUri, KeysPath).ToString();
    }

    private enum RefreshKind
    {
        Startup,
        UnknownKey,
        UnsignedRecheck,
        Scheduled,
    }

    private sealed record TrustState(ManagerSignatureMode Mode, IReadOnlyDictionary<string, ManagerPublicKeyDto> Keys)
    {
        public static readonly TrustState Empty = new(ManagerSignatureMode.Unknown, new Dictionary<string, ManagerPublicKeyDto>());
    }
}
