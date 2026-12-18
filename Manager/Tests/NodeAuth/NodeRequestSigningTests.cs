using System.Buffers.Text;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Manager.Api.Services;
using Wookashi.FeatureSwitcher.Manager.Api.Services.NodeAuth;
using Wookashi.FeatureSwitcher.Shared.Abstraction.Models;

namespace Wookashi.FeatureSwitcher.Manager.Database.Tests.NodeAuth;

public sealed class NodeRequestSigningTests
{
    private const string NodeName = "node-dev";

    [Fact]
    public async Task SetFeatureState_SendsStandardEs256Token_BoundToNodeRequestAndBody()
    {
        using var host = new NodeAuthTestHost();
        var nodeId = AddNode(host, NodeName, "http://node-dev:5216");

        using var scope = host.Provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<NodeService>()
            .SetFeatureStateAsync(nodeId, "my app", "Feature/1", new FeatureStateModel { State = true });

        var request = Assert.Single(host.Handler.Requests);
        Assert.NotNull(request.Authorization);

        // An independent, standard JWT validator must accept the token with the published public key.
        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(request.Authorization, new TokenValidationParameters
        {
            ValidIssuer = NodeRequestSigner.Issuer,
            ValidAudience = NodeName,
            IssuerSigningKeys = PublishedJwks(host),
            ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256],
        });
        Assert.True(validation.IsValid, validation.Exception?.ToString());

        var token = (JsonWebToken)validation.SecurityToken;
        Assert.Equal("ES256", token.Alg);
        Assert.Equal(host.Get<NodeSigningKeyService>().GetActiveKey().Kid, token.Kid);
        Assert.Equal("PUT", token.GetClaim("htm").Value);
        Assert.Equal(request.Uri.PathAndQuery.TrimStart('/'), token.GetClaim("htu").Value);
        Assert.StartsWith("applications/my%20app/features/", token.GetClaim("htu").Value);
        Assert.Equal(Base64Url.EncodeToString(SHA256.HashData(request.Body)), token.GetClaim("bh").Value);
        Assert.Equal(NodeRequestSigner.TokenLifetime, token.ValidTo - token.IssuedAt);
    }

    [Fact]
    public async Task GetRequest_HashesEmptyBody()
    {
        using var host = new NodeAuthTestHost();
        var nodeId = AddNode(host, NodeName, "http://node-dev:5216");
        host.Handler.Enqueue(() => Json("[]"));

        using var scope = host.Provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<NodeService>().GetApplicationsAsync(nodeId);

        var claims = ReadClaims(Assert.Single(host.Handler.Requests).Authorization!);
        Assert.Equal("GET", claims.GetProperty("htm").GetString());
        Assert.Equal("applications", claims.GetProperty("htu").GetString());
        Assert.Equal(Base64Url.EncodeToString(SHA256.HashData([])), claims.GetProperty("bh").GetString());
    }

    [Fact]
    public async Task NodeBehindPathPrefix_TargetIsRelativeToNodeBaseAddress()
    {
        using var host = new NodeAuthTestHost();
        var nodeId = AddNode(host, NodeName, "http://proxy.local/nodes/dev");
        host.Handler.Enqueue(() => Json("[]"));

        using var scope = host.Provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<NodeService>().GetApplicationsAsync(nodeId);

        var request = Assert.Single(host.Handler.Requests);
        Assert.Equal("/nodes/dev/applications", request.Uri.AbsolutePath);
        Assert.Equal("applications", ReadClaims(request.Authorization!).GetProperty("htu").GetString());
    }

    [Fact]
    public async Task ClockSkewRejection_RetriesOnceWithNodeClock_AndRemembersOffset()
    {
        using var host = new NodeAuthTestHost();
        var nodeId = AddNode(host, NodeName, "http://node-dev:5216");
        var nodeAhead = TimeSpan.FromMinutes(20);
        host.Handler.Enqueue(() => ClockSkew(host.Time.GetUtcNow() + nodeAhead));

        using var scope = host.Provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<NodeService>();
        var response = await service.SetFeatureStateAsync(nodeId, "app", "flag", new FeatureStateModel { State = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, host.Handler.Requests.Count);
        var expectedIat = (host.Time.GetUtcNow() + nodeAhead).ToUnixTimeSeconds();
        Assert.InRange(IssuedAt(host.Handler.Requests[1]), expectedIat - 1, expectedIat + 1);

        // The next request is signed by the node's clock straight away.
        await service.SetFeatureStateAsync(nodeId, "app", "flag", new FeatureStateModel { State = false });
        Assert.Equal(3, host.Handler.Requests.Count);
        Assert.InRange(IssuedAt(host.Handler.Requests[2]), expectedIat - 1, expectedIat + 1);
    }

    [Fact]
    public async Task RepeatedClockSkewRejection_IsRetriedOnlyOnce()
    {
        using var host = new NodeAuthTestHost();
        var nodeId = AddNode(host, NodeName, "http://node-dev:5216");
        host.Handler.Enqueue(() => ClockSkew(host.Time.GetUtcNow().AddHours(1)));
        host.Handler.Enqueue(() => ClockSkew(host.Time.GetUtcNow().AddHours(2)));
        host.Handler.Enqueue(() => ClockSkew(host.Time.GetUtcNow().AddHours(3)));

        using var scope = host.Provider.CreateScope();
        var response = await scope.ServiceProvider.GetRequiredService<NodeService>()
            .SetFeatureStateAsync(nodeId, "app", "flag", new FeatureStateModel { State = true });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(2, host.Handler.Requests.Count);
    }

    [Fact]
    public async Task OtherRejection_IsNotRetried()
    {
        using var host = new NodeAuthTestHost();
        var nodeId = AddNode(host, NodeName, "http://node-dev:5216");
        host.Handler.Enqueue(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer", "error=\"invalid_token\""));
            response.Headers.Date = DateTimeOffset.UtcNow.AddHours(1);
            return response;
        });

        using var scope = host.Provider.CreateScope();
        var response = await scope.ServiceProvider.GetRequiredService<NodeService>()
            .SetFeatureStateAsync(nodeId, "app", "flag", new FeatureStateModel { State = true });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Single(host.Handler.Requests);
    }

    [Fact]
    public async Task NoSigningKeyAvailable_RequestStillGoesOutUnsigned()
    {
        using var host = new NodeAuthTestHost(keyServiceFactory: FailingScopeFactory.CreateKeyService);
        var nodeId = AddNode(host, NodeName, "http://node-dev:5216");

        using var scope = host.Provider.CreateScope();
        var response = await scope.ServiceProvider.GetRequiredService<NodeService>()
            .SetFeatureStateAsync(nodeId, "app", "flag", new FeatureStateModel { State = true });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(Assert.Single(host.Handler.Requests).Authorization);
    }

    [Theory]
    [InlineData("http://node:5216", "http://node:5216/applications/a/features", "applications/a/features")]
    [InlineData("http://node:5216/", "http://node:5216/applications?x=1", "applications?x=1")]
    [InlineData("http://proxy/nodes/dev/", "http://proxy/nodes/dev/pending-deletion/features", "pending-deletion/features")]
    public void GetRelativeTarget_StripsNodeBasePath(string baseAddress, string requestUri, string expected)
    {
        Assert.Equal(expected, NodeService.GetRelativeTarget(baseAddress, new Uri(requestUri)));
    }

    private static int AddNode(NodeAuthTestHost host, string name, string address)
    {
        using var scope = host.Provider.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        repository.CreateOrUpdateNode(name, new Uri(address));
        return repository.GetAllNodes().Single(n => n.Name == name).Id;
    }

    private static List<SecurityKey> PublishedJwks(NodeAuthTestHost host) =>
        host.Get<NodeSigningKeyService>().GetPublishedKeys()
            .Select(k => (SecurityKey)new JsonWebKey { Kty = "EC", Crv = "P-256", X = k.X, Y = k.Y, Kid = k.Kid })
            .ToList();

    private static JsonElement ReadClaims(string token)
    {
        var payload = Base64Url.DecodeFromChars(token.Split('.')[1]);
        return JsonDocument.Parse(payload).RootElement.Clone();
    }

    private static long IssuedAt(RecordedRequest request) =>
        ReadClaims(request.Authorization!).GetProperty("iat").GetInt64();

    private static HttpResponseMessage ClockSkew(DateTimeOffset nodeNow)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer",
            $"error=\"invalid_token\", error_description=\"{NodeService.ClockSkewError}\""));
        response.Headers.Date = nodeNow;
        return response;
    }

    private static HttpResponseMessage Json(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };
}
