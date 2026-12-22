using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Node.Api.Security;

namespace Wookashi.FeatureSwitcher.Node.Database.Tests.ManagerSignature;

/// <summary>The real node pipeline: which endpoints need the Manager's signature and how each Manager state is handled.</summary>
public sealed class ManagerSignatureEndpointTests : IDisposable
{
    private const string NodeName = NodeAppFactory.NodeName;
    private readonly FakeManager _manager = new();
    private NodeAppFactory? _factory;

    private HttpClient CreateNode(ManagerBehavior behavior = ManagerBehavior.Keys, string? managerUrl = NodeAppFactory.ManagerUrl,
        bool allowUnsignedRequestsUntilManagerSigns = false)
    {
        _manager.Behavior = behavior;
        _factory = new NodeAppFactory(_manager, managerUrl, allowUnsignedRequestsUntilManagerSigns);
        return _factory.CreateClient();
    }

    private static async Task RegisterApp(HttpClient node)
    {
        var response = await node.PostAsJsonAsync("/applications", new
        {
            AppName = "My App",
            Environment = "Test",
            Features = new[] { new { FeatureName = "f1", InitialState = false } },
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private HttpRequestMessage SignedPut(bool state, string? token = null, string target = "applications/My%20App/features/f1")
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new { State = state, ChangedBy = "admin" });
        var request = new HttpRequestMessage(HttpMethod.Put, "/" + target)
        {
            Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } },
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token ?? _manager.Sign(NodeName, "PUT", target, body));
        return request;
    }

    private HttpRequestMessage SignedGet(string target = "applications", string? kid = null, DateTimeOffset? issuedAt = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/" + target);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _manager.Sign(NodeName, "GET", target, issuedAt: issuedAt, kid: kid));
        return request;
    }

    private static async Task<bool> GetState(HttpClient node) =>
        (await node.GetFromJsonAsync<JsonElement>("/applications/My%20App/features/f1/state/")).GetBoolean();

    [Fact]
    public async Task SignedManagerRequests_AreAccepted_AndBodyStillReachesTheEndpoint()
    {
        var node = CreateNode();
        await RegisterApp(node);

        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedPut(true))).StatusCode);
        Assert.True(await GetState(node));
    }

    [Fact]
    public async Task ClientEndpoints_AndHealth_NeedNoSignature()
    {
        var node = CreateNode();
        await RegisterApp(node);

        Assert.False(await GetState(node));
        Assert.Equal(HttpStatusCode.OK, (await node.GetAsync("/health/live")).StatusCode);
    }

    [Theory]
    [InlineData("/applications")]
    [InlineData("/applications/My%20App/features/")]
    [InlineData("/pending-deletion/features")]
    [InlineData("/pending-deletion/applications")]
    public async Task UnsignedManagerRequest_IsRejected_WhenManagerSigns(string path)
    {
        var node = CreateNode();
        await RegisterApp(node);

        var response = await node.GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("MissingToken", response.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task UnsignedStateChange_IsRejected_AndChangesNothing()
    {
        var node = CreateNode();
        await RegisterApp(node);

        var response = await node.PutAsJsonAsync("/applications/My%20App/features/f1", new { State = true });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.False(await GetState(node));
    }

    [Fact]
    public async Task TokenForAnotherRequest_IsRejected_AndChangesNothing()
    {
        var node = CreateNode();
        await RegisterApp(node);
        var tokenForFalse = _manager.Sign(NodeName, "PUT", "applications/My%20App/features/f1",
            JsonSerializer.SerializeToUtf8Bytes(new { State = false, ChangedBy = "admin" }));

        var response = await node.SendAsync(SignedPut(true, tokenForFalse));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("WrongRequest", response.Headers.WwwAuthenticate.ToString());
        Assert.False(await GetState(node));
    }

    [Fact]
    public async Task ClockSkew_IsReported_WithTheNodeTime()
    {
        var node = CreateNode();

        var response = await node.SendAsync(SignedGet(issuedAt: DateTimeOffset.UtcNow.AddMinutes(10)));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains($"error_description=\"{ManagerSignatureMiddleware.ClockSkewError}\"", response.Headers.WwwAuthenticate.ToString());
        Assert.NotNull(response.Headers.Date);
        Assert.InRange(response.Headers.Date!.Value, DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task RotatedKey_IsFetchedOnFirstUse_WithoutAnyFailedRequest()
    {
        var node = CreateNode();
        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);

        var newKid = _manager.AddKey();
        _manager.ActiveKid = newKid;

        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);
    }

    [Fact]
    public async Task BurstOfUnknownKeys_SharesOneFetch_AndIsRejected()
    {
        var node = CreateNode();
        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);
        var fetchesBefore = _manager.KeyFetches;

        using var attacker = new FakeManager();
        var responses = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/applications");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", attacker.Sign(NodeName, "GET", "applications"));
            return node.SendAsync(request);
        }));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode));
        Assert.All(responses, r => Assert.Contains("UnknownKey", r.Headers.WwwAuthenticate.ToString()));
        Assert.InRange(_manager.KeyFetches - fetchesBefore, 1, 2);
    }

    [Fact]
    public async Task ManagerSigningWithNewKey_RightAfterAFetch_IsStillAccepted()
    {
        // E.g. the Manager's database was restored: it signs with a brand-new key at once.
        var node = CreateNode();
        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);

        _manager.ActiveKid = _manager.AddKey();

        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);
    }

    [Theory]
    [InlineData(ManagerBehavior.NotFound)]
    [InlineData(ManagerBehavior.SpaFallback)]
    internal async Task OldManager_IsRefused_ByDefault(ManagerBehavior oldManager)
    {
        var node = CreateNode(oldManager);
        await RegisterApp(node);

        Assert.Equal(HttpStatusCode.Unauthorized, (await node.GetAsync("/applications")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await node.PutAsJsonAsync("/applications/My%20App/features/f1", new { State = true })).StatusCode);
        Assert.False(await GetState(node));
        // Without the flag an unsigned request is refused outright; nothing is fetched for it.
        Assert.Empty(_factory!.Handler.Requests);
    }

    [Theory]
    [InlineData(ManagerBehavior.NotFound)]
    [InlineData(ManagerBehavior.SpaFallback)]
    internal async Task OldManager_KeepsWorkingUnsigned_WhenAllowUnsignedRequestsUntilManagerSignsIsOn(ManagerBehavior oldManager)
    {
        var node = CreateNode(oldManager, allowUnsignedRequestsUntilManagerSigns: true);
        await RegisterApp(node);

        Assert.Equal(HttpStatusCode.OK, (await node.GetAsync("/applications")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await node.PutAsJsonAsync("/applications/My%20App/features/f1", new { State = true })).StatusCode);
        Assert.True(await GetState(node));
    }

    [Fact]
    public async Task UpgradedManager_IsNoticed_AndUnsignedRequestsStop_EvenWithAllowUnsignedRequestsUntilManagerSigns()
    {
        var node = CreateNode(ManagerBehavior.NotFound, allowUnsignedRequestsUntilManagerSigns: true);
        Assert.Equal(HttpStatusCode.OK, (await node.GetAsync("/applications")).StatusCode);

        _manager.Behavior = ManagerBehavior.Keys;

        // The first signed request teaches the node the keys (unknown key id → fetch).
        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await node.GetAsync("/applications")).StatusCode);
    }

    [Fact]
    public async Task SigningManager_StaysRequired_WhenItsKeysEndpointLaterAnswers404()
    {
        // A proxy or a deployment in progress answering 404 must not open the node.
        var node = CreateNode();
        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);

        _manager.Behavior = ManagerBehavior.NotFound;
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await node.GetAsync("/applications")).StatusCode);
        }
    }

    [Fact]
    public async Task ManagerDown_KnownKeysKeepWorking_AndModeIsNotDowngraded()
    {
        var node = CreateNode();
        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);

        _manager.Behavior = ManagerBehavior.Down;
        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);

        _manager.Behavior = ManagerBehavior.ServerError;
        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await node.GetAsync("/applications")).StatusCode);
    }

    [Fact]
    public async Task NoManagerUrl_ManagerRequestsAreRefused_ByDefault()
    {
        var node = CreateNode(managerUrl: null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await node.GetAsync("/applications")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await node.SendAsync(SignedGet())).StatusCode);
        Assert.Empty(_factory!.Handler.Requests);
    }

    [Fact]
    public async Task NoManagerUrl_UnsignedRequestsAccepted_WhenAllowUnsignedRequestsUntilManagerSignsIsOn()
    {
        var node = CreateNode(managerUrl: null, allowUnsignedRequestsUntilManagerSigns: true);

        Assert.Equal(HttpStatusCode.OK, (await node.GetAsync("/applications")).StatusCode);
    }

    [Fact]
    public async Task LearnedKeys_AreStored_ForARestartWithoutTheManager()
    {
        var node = CreateNode();
        Assert.Equal(HttpStatusCode.OK, (await node.SendAsync(SignedGet())).StatusCode);

        using var scope = _factory!.Services.CreateScope();
        var stored = scope.ServiceProvider.GetRequiredService<IManagerTrustRepository>().Load();

        Assert.NotNull(stored);
        Assert.Equal(ManagerSignatureMode.Signing, stored.Mode);
        Assert.Contains(stored.Keys, k => k.Kid == _manager.ActiveKid);
    }

    [Fact]
    public async Task Health_ReportsSignatureRequired_WhenManagerSigns()
    {
        var node = CreateNode();
        await node.SendAsync(SignedGet());

        var health = await node.GetFromJsonAsync<JsonElement>("/health");

        Assert.True(health.GetProperty("managerSignatureRequired").GetBoolean());
    }

    [Theory]
    [InlineData(ManagerBehavior.SpaFallback, NodeAppFactory.ManagerUrl)]
    [InlineData(ManagerBehavior.Keys, null)]
    internal async Task Health_ReportsSignatureRequired_ByDefault_EvenWithoutASigningManager(ManagerBehavior behavior, string? managerUrl)
    {
        var node = CreateNode(behavior, managerUrl);
        await node.GetAsync("/applications");

        var health = await node.GetFromJsonAsync<JsonElement>("/health");

        Assert.True(health.GetProperty("managerSignatureRequired").GetBoolean());
    }

    [Theory]
    [InlineData(ManagerBehavior.SpaFallback, NodeAppFactory.ManagerUrl)]
    [InlineData(ManagerBehavior.Keys, null)]
    internal async Task Health_ReportsSignatureNotRequired_WithAllowUnsignedRequestsUntilManagerSigns_AndNoSigningManager(ManagerBehavior behavior, string? managerUrl)
    {
        var node = CreateNode(behavior, managerUrl, allowUnsignedRequestsUntilManagerSigns: true);
        await node.GetAsync("/applications");

        var health = await node.GetFromJsonAsync<JsonElement>("/health");

        Assert.False(health.GetProperty("managerSignatureRequired").GetBoolean());
    }

    public void Dispose()
    {
        _factory?.DisposeAndDeleteDatabase();
        _manager.Dispose();
    }
}
