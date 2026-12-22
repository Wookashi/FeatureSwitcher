using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Wookashi.FeatureSwitcher.Node.Api.Security;

namespace Wookashi.FeatureSwitcher.Node.Database.Tests.ManagerSignature;

/// <summary>
/// Every node endpoint requires the Manager's signature unless it is opened on purpose with
/// .AllowWithoutManagerSignature(). These tests list the open endpoints explicitly: opening a new one
/// means changing <see cref="ExpectedOpenEndpoints"/> here, so it never happens by accident.
/// </summary>
public sealed class NodeEndpointProtectionTests : IDisposable
{
    /// <summary>The only endpoints reachable without the Manager's signature: the NuGet client's three and the health checks.</summary>
    private static readonly string[] ExpectedOpenEndpoints =
    [
        "POST /applications",
        "GET /applications/{applicationName}/features/{featureName}/state/",
        "POST /applications/{applicationName}/states",
        "* /health",
        "* /health/live",
    ];

    private readonly FakeManager _manager = new();
    private readonly NodeAppFactory _factory;

    public NodeEndpointProtectionTests()
    {
        _factory = new NodeAppFactory(_manager);
        _factory.CreateClient(); // starts the app so the endpoints exist
    }

    private IReadOnlyList<RouteEndpoint> Endpoints() =>
        _factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToList();

    private static string Describe(RouteEndpoint endpoint)
    {
        var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
        var method = methods is { Count: > 0 } ? string.Join(",", methods) : "*";
        return $"{method} /{endpoint.RoutePattern.RawText!.TrimStart('/')}";
    }

    private static bool IsOpen(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetMetadata<AllowWithoutManagerSignatureMetadata>() is not null;

    private static IReadOnlyList<string> Tags(RouteEndpoint endpoint) =>
        endpoint.Metadata.GetOrderedMetadata<ITagsMetadata>().SelectMany(m => m.Tags).ToList();

    [Fact]
    public void OnlyTheExpectedEndpoints_AreOpenWithoutSignature()
    {
        var open = Endpoints().Where(IsOpen).Select(Describe).OrderBy(d => d).ToList();

        Assert.Equal(ExpectedOpenEndpoints.OrderBy(d => d), open);
    }

    [Fact]
    public void OpenEndpoints_AreTaggedClient_UnlessHealthChecks()
    {
        var untagged = Endpoints()
            .Where(IsOpen)
            .Where(e => !e.RoutePattern.RawText!.TrimStart('/').StartsWith("health", StringComparison.Ordinal))
            .Where(e => !Tags(e).Contains("Client"))
            .Select(Describe)
            .ToList();

        Assert.Empty(untagged);
    }

    [Fact]
    public void EndpointsTaggedManager_AreNeverOpen()
    {
        var openManagerEndpoints = Endpoints().Where(e => Tags(e).Contains("Manager") && IsOpen(e)).Select(Describe).ToList();

        Assert.Empty(openManagerEndpoints);
    }

    [Fact]
    public async Task EveryProtectedEndpoint_RefusesAnUnsignedRequest()
    {
        var node = _factory.CreateClient();
        var protectedEndpoints = Endpoints().Where(e => !IsOpen(e)).ToList();
        Assert.NotEmpty(protectedEndpoints);

        foreach (var endpoint in protectedEndpoints)
        {
            var path = "/" + Regex.Replace(endpoint.RoutePattern.RawText!.TrimStart('/'), @"\{[^}]+\}", "x");
            var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"];
            foreach (var method in methods)
            {
                using var request = new HttpRequestMessage(new HttpMethod(method), path);
                if (method is "PUT" or "POST")
                {
                    request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
                }

                var response = await node.SendAsync(request);

                Assert.True(response.StatusCode == HttpStatusCode.Unauthorized,
                    $"{method} {path} answered {(int)response.StatusCode} to an unsigned request, expected 401.");
            }
        }
    }

    [Fact]
    public async Task Swagger_MarksExactlyTheProtectedEndpoints()
    {
        static string Normalize(string description) => description.TrimEnd('/');

        var protectedOperations = Endpoints()
            .Where(e => !IsOpen(e))
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["GET"])
                .Select(m => Normalize($"{m} /{e.RoutePattern.RawText!.TrimStart('/')}")))
            .ToHashSet();

        var json = await _factory.CreateClient().GetStringAsync("/swagger/v1/swagger.json");
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var marked = new List<string>();
        var unmarked = new List<string>();
        foreach (var path in document.RootElement.GetProperty("paths").EnumerateObject())
        {
            foreach (var operation in path.Value.EnumerateObject())
            {
                var name = Normalize($"{operation.Name.ToUpperInvariant()} {path.Name}");
                var description = operation.Value.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
                var has401 = operation.Value.GetProperty("responses").TryGetProperty("401", out _);
                var hasNote = description.Contains(ManagerSignatureOperationFilter.Note, StringComparison.Ordinal);
                Assert.True(has401 == hasNote, $"{name}: the 401 response and the signature note must come together.");
                (hasNote ? marked : unmarked).Add(name);
            }
        }

        // Health checks are not in Swagger, so every documented open endpoint is a client endpoint.
        Assert.Equal(protectedOperations.OrderBy(o => o), marked.OrderBy(o => o));
        Assert.Equal(
            ExpectedOpenEndpoints.Where(e => !e.StartsWith("* ", StringComparison.Ordinal)).Select(Normalize).OrderBy(o => o),
            unmarked.OrderBy(o => o));
    }

    public void Dispose()
    {
        _factory.DisposeAndDeleteDatabase();
        _manager.Dispose();
    }
}
