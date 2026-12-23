using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Manager.Api.Models;
using Wookashi.FeatureSwitcher.Manager.Api.Services.NodeAuth;
using Wookashi.FeatureSwitcher.Shared.Abstraction.Models;

namespace Wookashi.FeatureSwitcher.Manager.Api.Services;

internal sealed class NodeService
{
    /// <summary>Marker a node puts in <c>WWW-Authenticate</c> when it rejects a token only because of its timestamps.</summary>
    internal const string ClockSkewError = "clock_skew";

    private static readonly MediaTypeHeaderValue JsonContentType = new("application/json") { CharSet = "utf-8" };

    private readonly INodeRepository _nodeRepository;
    private readonly HttpClient _httpClient;
    private readonly NodeRequestSigner _signer;
    private readonly NodeClockOffsets _clockOffsets;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NodeService> _logger;

    public NodeService(
        INodeRepository nodeRepository,
        IHttpClientFactory httpClientFactory,
        NodeRequestSigner signer,
        NodeClockOffsets clockOffsets,
        TimeProvider timeProvider,
        ILogger<NodeService> logger)
    {
        _nodeRepository = nodeRepository;
        _httpClient = httpClientFactory.CreateClient();
        _httpClient.Timeout = TimeSpan.FromSeconds(5);
        _signer = signer;
        _clockOffsets = clockOffsets;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public void CreateOrReplaceNode(NodeRegistrationModel nodeRegistrationModel)
    {
        _nodeRepository
            .CreateOrUpdateNode(nodeRegistrationModel.NodeName, nodeRegistrationModel.NodeAddress);
    }

    public void DeleteNode(int nodeId)
    {
        _nodeRepository
            .DeleteNode(nodeId);
    }

    public List<NodeDto> GetAllNodes()
    {
        return _nodeRepository.GetAllNodes();
    }

    public async Task<NodeHealthResponse> GetNodeState(int nodeId, CancellationToken ct = default)
    {
        var node = GetNode(nodeId);
        _logger.LogInformation("Fetching health from node {NodeId} at {Url}", nodeId, JoinUrl(node.Address, "/health"));

        try
        {
            var health = await GetFromNodeAsync<NodeHealthResponse>(node, "/health", ct);
            _logger.LogInformation("Retrieved node status from node {NodeId}: {Status}, version {Version}", nodeId, health?.Status, health?.Version);
            return health ?? new NodeHealthResponse { Status = HealthStatus.Unhealthy };
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Node {NodeId} ({Url}) returned an error while checking health. StatusCode: {StatusCode}", nodeId, node.Address, ex.StatusCode);
            return new NodeHealthResponse { Status = HealthStatus.Unhealthy };
        }
        catch (OperationCanceledException ex)
        {
            if (!ct.IsCancellationRequested)
                _logger.LogError(ex, "Request to node {NodeId} ({Url}) timed out while fetching health", nodeId, node.Address);
            return new NodeHealthResponse { Status = HealthStatus.Unhealthy };
        }
    }

    public async Task<List<ApplicationDto>> GetApplicationsAsync(int nodeId, CancellationToken ct = default)
    {
        var node = GetNode(nodeId);
        _logger.LogDebug("Fetching applications from node {NodeId} at {Url}", nodeId, node.Address);

        try
        {
            var apps = await GetFromNodeAsync<List<ApplicationDto>>(node, "/applications", ct);
            _logger.LogDebug("Retrieved {Count} application(s) from node {NodeId}", apps?.Count ?? 0, nodeId);
            return apps ?? [];
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Node {NodeId} ({Url}) returned an error while fetching applications. StatusCode: {StatusCode}", nodeId, node.Address, ex.StatusCode);
            throw;
        }
        catch (OperationCanceledException ex)
        {
            if (!ct.IsCancellationRequested)
                _logger.LogError(ex, "Request to node {NodeId} ({Url}) timed out while fetching applications", nodeId, node.Address);
            throw;
        }
    }

    public async Task<List<FeatureWithUsageDto>> GetFeaturesForApplicationAsync(int nodeId, string appName, CancellationToken ct = default)
    {
        var node = GetNode(nodeId);
        var path = $"/applications/{Uri.EscapeDataString(appName)}/features";
        _logger.LogDebug("Fetching features for app {AppName} from node {NodeId} at {Url}", appName, nodeId, node.Address);

        try
        {
            var features = await GetFromNodeAsync<List<FeatureWithUsageDto>>(node, path, ct);
            _logger.LogDebug("Retrieved {Count} feature(s) for app {AppName} from node {NodeId}", features?.Count ?? 0, appName, nodeId);

            // Links end up as <a href> in the UI; never pass on anything but http(s), whatever the node sends.
            foreach (var feature in features ?? [])
            {
                feature.Links = (feature.Links ?? []).Where(l => IsHttpUrl(l?.Url)).ToList();
            }

            return features ?? [];
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Node {NodeId} ({Url}) returned an error while fetching features for app {AppName}. StatusCode: {StatusCode}", nodeId, node.Address, appName, ex.StatusCode);
            throw;
        }
        catch (OperationCanceledException ex)
        {
            if (!ct.IsCancellationRequested)
                _logger.LogError(ex, "Request to node {NodeId} ({Url}) timed out while fetching features for app {AppName}", nodeId, node.Address, appName);
            throw;
        }
    }

    public async Task<List<PendingFeatureDto>> GetPendingFeaturesAsync(int nodeId, CancellationToken ct = default)
    {
        var node = GetNode(nodeId);
        _logger.LogDebug("Fetching pending features from node {NodeId} at {Url}", nodeId, node.Address);

        var pending = await GetFromNodeAsync<List<PendingFeatureDto>>(node, "/pending-deletion/features", ct);
        return pending ?? [];
    }

    public async Task<List<PendingApplicationDto>> GetPendingApplicationsAsync(int nodeId, CancellationToken ct = default)
    {
        var node = GetNode(nodeId);
        _logger.LogDebug("Fetching pending applications from node {NodeId} at {Url}", nodeId, node.Address);

        var pending = await GetFromNodeAsync<List<PendingApplicationDto>>(node, "/pending-deletion/applications", ct);
        return pending ?? [];
    }

    /// <summary>
    /// Features hidden on the node as no longer in their application's code (ADR 0011); <c>null</c> when the
    /// node is older and does not report them.
    /// </summary>
    public async Task<List<NotInCodeFeatureDto>?> GetNotInCodeFeaturesAsync(int nodeId, CancellationToken ct = default)
    {
        var node = GetNode(nodeId);
        _logger.LogDebug("Fetching features not in code from node {NodeId} at {Url}", nodeId, node.Address);

        using var response = await SendToNodeAsync(node, HttpMethod.Get, "/not-in-code/features", body: null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            _logger.LogInformation(
                "Node {NodeId} ({NodeName}) does not report features that are no longer in their application's code; update the node to 1.4.0 or later to see them",
                nodeId, node.Name);
            return null;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<NotInCodeFeatureDto>>(ct) ?? [];
    }

    public async Task<HttpResponseMessage> DeleteFeaturePermanentlyAsync(int nodeId, string appName, string featureName, CancellationToken ct = default)
    {
        var node = GetNode(nodeId);
        var path = $"/applications/{Uri.EscapeDataString(appName)}/features/{Uri.EscapeDataString(featureName)}/pending";
        _logger.LogDebug("Permanently deleting feature {FeatureName} for app {AppName} on node {NodeId}", featureName, appName, nodeId);

        try
        {
            return await SendToNodeAsync(node, HttpMethod.Delete, path, body: null, ct);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Node {NodeId} ({Url}) unreachable while permanently deleting feature {FeatureName}", nodeId, node.Address, featureName);
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogError(ex, "Request to node {NodeId} ({Url}) timed out while permanently deleting feature {FeatureName}", nodeId, node.Address, featureName);
            return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
        }
    }

    public async Task<HttpResponseMessage> DeleteApplicationPermanentlyAsync(int nodeId, string appName, CancellationToken ct = default)
    {
        var node = GetNode(nodeId);
        var path = $"/applications/{Uri.EscapeDataString(appName)}/pending";
        _logger.LogDebug("Permanently deleting app {AppName} on node {NodeId}", appName, nodeId);

        try
        {
            return await SendToNodeAsync(node, HttpMethod.Delete, path, body: null, ct);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Node {NodeId} ({Url}) unreachable while permanently deleting app {AppName}", nodeId, node.Address, appName);
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogError(ex, "Request to node {NodeId} ({Url}) timed out while permanently deleting app {AppName}", nodeId, node.Address, appName);
            return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
        }
    }

    public async Task<HttpResponseMessage> SetFeatureStateAsync(int nodeId, string appName, string featureName, FeatureStateModel featureState, CancellationToken ct = default)
    {
        var node = GetNode(nodeId);
        var path = $"/applications/{Uri.EscapeDataString(appName)}/features/{Uri.EscapeDataString(featureName)}";
        _logger.LogDebug("Setting feature {FeatureName} for app {AppName} on node {NodeId} to {State}", featureName, appName, nodeId, featureState.State);

        try
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(featureState);
            var response = await SendToNodeAsync(node, HttpMethod.Put, path, body, ct);
            _logger.LogInformation("Set feature {FeatureName} on node {NodeId}: response {StatusCode}", featureName, nodeId, (int)response.StatusCode);
            return response;
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Node {NodeId} ({Url}) unreachable while setting feature {FeatureName} state. StatusCode: {StatusCode}", nodeId, node.Address, featureName, ex.StatusCode);
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        }
        catch (OperationCanceledException ex)
        {
            _logger.LogError(ex, "Request to node {NodeId} ({Url}) timed out while setting feature {FeatureName} state", nodeId, node.Address, featureName);
            return new HttpResponseMessage(HttpStatusCode.GatewayTimeout);
        }
    }

    private NodeDto GetNode(int nodeId)
    {
        var node = _nodeRepository.GetNodeById(nodeId);
        if (node is null)
            throw new KeyNotFoundException($"Node with id={nodeId} not found.");
        return node;
    }

    /// <summary>Signed GET; throws <see cref="HttpRequestException"/> on a non-success status, like <c>GetFromJsonAsync</c>.</summary>
    private async Task<T?> GetFromNodeAsync<T>(NodeDto node, string path, CancellationToken ct)
    {
        using var response = await SendToNodeAsync(node, HttpMethod.Get, path, body: null, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(ct);
    }

    /// <summary>
    /// Sends one signed request to the node. When the node rejects the token only because of its
    /// timestamps, the node's clock offset is taken from its <c>Date</c> header, remembered, and the
    /// request is sent once more with a token valid by the node's clock.
    /// </summary>
    private async Task<HttpResponseMessage> SendToNodeAsync(NodeDto node, HttpMethod method, string path, byte[]? body, CancellationToken ct)
    {
        var uri = new Uri(JoinUrl(node.Address, path));
        var relativeTarget = GetRelativeTarget(node.Address, uri);

        var response = await SendSignedAsync(node, method, uri, relativeTarget, body, _clockOffsets.Get(node.Id), ct);

        if (response.StatusCode == HttpStatusCode.Unauthorized && IsClockSkew(response) && response.Headers.Date is { } nodeNow)
        {
            var offset = nodeNow - _timeProvider.GetUtcNow();
            _clockOffsets.Set(node.Id, offset);
            _logger.LogWarning(
                "Node {NodeId} ({NodeName}) rejected the request signature because of clock difference; node clock is {Offset} ahead of the Manager, retrying once",
                node.Id, node.Name, offset);

            response.Dispose();
            response = await SendSignedAsync(node, method, uri, relativeTarget, body, offset, ct);
        }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            _logger.LogWarning(
                "Node {NodeId} ({NodeName}) rejected the Manager's request signature for {Method} {Path} ({Reason})",
                node.Id, node.Name, method, path, response.Headers.WwwAuthenticate.ToString());
        }

        return response;
    }

    private async Task<HttpResponseMessage> SendSignedAsync(NodeDto node, HttpMethod method, Uri uri, string relativeTarget,
        byte[]? body, TimeSpan clockOffset, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, uri);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = JsonContentType;
        }

        var token = _signer.TryCreateToken(node.Name, method, relativeTarget, body ?? [], clockOffset);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await _httpClient.SendAsync(request, ct);
    }

    private static bool IsClockSkew(HttpResponseMessage response) =>
        response.Headers.WwwAuthenticate.Any(h =>
            string.Equals(h.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            && h.Parameter?.Contains(ClockSkewError, StringComparison.Ordinal) == true);

    /// <summary>
    /// The request target as sent on the wire (escaped path and query) relative to the node's base
    /// address, without a leading slash — the <c>htu</c> claim.
    /// </summary>
    internal static string GetRelativeTarget(string nodeBaseAddress, Uri requestUri)
    {
        var basePath = new Uri(JoinUrl(nodeBaseAddress, string.Empty)).AbsolutePath;
        var target = requestUri.PathAndQuery;
        return target.StartsWith(basePath, StringComparison.Ordinal)
            ? target[basePath.Length..]
            : target.TrimStart('/');
    }

    private static bool IsHttpUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static string JoinUrl(string baseAddress, string path)
    {
        if (string.IsNullOrWhiteSpace(baseAddress))
            throw new ArgumentException("Base address is empty.", nameof(baseAddress));

        if (!baseAddress.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !baseAddress.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Invalid node address (missing scheme): {baseAddress}", nameof(baseAddress));
        }

        var baseUri = baseAddress.EndsWith('/') ? new Uri(baseAddress) : new Uri($"{baseAddress}/");
        var rel = path.StartsWith('/') ? path.Substring(1) : path;
        return new Uri(baseUri, rel).ToString();
    }
}
