using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Repositories;

namespace Wookashi.FeatureSwitcher.Node.Database.Tests.ManagerSignature;

/// <summary>
/// ADR 0011: a registration without a feature the application registered before hides that feature as not in
/// the code. It is never deleted, the application can still read it, and its state is fixed.
/// </summary>
public sealed class NodeNotInCodeTests : IDisposable
{
    private const string HideSetting = "NodeConfiguration:HideFeaturesMissingFromRegistration";

    private readonly FakeManager _manager = new();
    private readonly List<NodeAppFactory> _factories = [];
    private readonly HttpClient _node;

    public NodeNotInCodeTests()
    {
        _node = CreateNode().CreateClient();
    }

    [Fact]
    public async Task RegistrationWithoutAFeature_HidesItFromTheFeatureList_AndListsItAsNotInCode()
    {
        await Register(_node, "Shop", ("Kept", true), ("Removed", true));

        await Register(_node, "Shop", ("Kept", true));

        Assert.Equal(["Kept"], await FeatureNames(_node, "Shop"));
        var notInCode = Assert.Single(await NotInCode(_node));
        Assert.Equal("Shop", notInCode.GetProperty("applicationName").GetString());
        Assert.Equal("Removed", notInCode.GetProperty("featureName").GetString());
        Assert.True(notInCode.GetProperty("state").GetBoolean());
        Assert.True(notInCode.GetProperty("notInCodeSince").GetDateTime() > DateTime.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task HiddenFeature_StillAnswersStateReads_AndAReadShowsItAgain()
    {
        await Register(_node, "Shop", ("Kept", true), ("OldInstance", true));
        await Register(_node, "Shop", ("Kept", true));

        // An instance of the previous version still reads the flag, e.g. during a rolling deployment.
        var response = await _node.GetAsync("/applications/Shop/features/OldInstance/state/");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(await response.Content.ReadFromJsonAsync<bool>());
        Assert.Equal(["Kept", "OldInstance"], await FeatureNames(_node, "Shop"));
        Assert.Empty(await NotInCode(_node));
    }

    [Fact]
    public async Task StateSynchronization_NamingAHiddenFeature_ReturnsItsState_ShowsItAgain_AndIsNotARead()
    {
        await Register(_node, "Shop", ("Kept", true), ("Synced", false));
        await Register(_node, "Shop", ("Kept", true));

        var response = await _node.PostAsJsonAsync("/applications/Shop/states", new[] { "Kept", "Synced" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new Dictionary<string, bool> { ["Kept"] = true, ["Synced"] = false },
            await response.Content.ReadFromJsonAsync<Dictionary<string, bool>>());
        Assert.Empty(await NotInCode(_node));
        using var scope = _factories[0].Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IFeatureRepository>();
        repository.FlushFeatureUsage();
        Assert.Null(repository.GetFeaturesWithUsageForApplication(new ApplicationDto("Shop")).Single(f => f.Name == "Synced").LastReadAt);
    }

    [Fact]
    public async Task RegistrationWithTheFeatureAgain_ShowsIt_WithTheStateSetBefore()
    {
        await Register(_node, "Shop", ("Flag", false));
        Assert.Equal(HttpStatusCode.OK, (await _node.SendAsync(SignedPut("Shop", "Flag", true))).StatusCode);
        await Register(_node, "Shop");

        // A downgrade to the version that still has the flag.
        await Register(_node, "Shop", ("Flag", false));

        Assert.Equal(["Flag"], await FeatureNames(_node, "Shop"));
        Assert.True(await _node.GetFromJsonAsync<bool>("/applications/Shop/features/Flag/state/"));
    }

    [Fact]
    public async Task StateOfAHiddenFeature_CannotBeChanged()
    {
        await Register(_node, "Shop", ("Kept", true), ("Removed", true));
        await Register(_node, "Shop", ("Kept", true));

        var response = await _node.SendAsync(SignedPut("Shop", "Removed", false));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True(Assert.Single(await NotInCode(_node)).GetProperty("state").GetBoolean());
    }

    [Fact]
    public async Task SharedFeature_ChangedThroughAnApplicationThatStillHasIt_ChangesForTheOtherToo()
    {
        await Register(_node, "Shop", ("Shared", true));
        await Register(_node, "Mobile", ("Shared", true));
        await Register(_node, "Shop");

        var response = await _node.SendAsync(SignedPut("Mobile", "Shared", false));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(["Mobile", "Shop"], result.GetProperty("affectedApplicationNames").EnumerateArray().Select(n => n.GetString()));
        Assert.False(Assert.Single(await NotInCode(_node)).GetProperty("state").GetBoolean());
    }

    [Fact]
    public async Task OtherApplications_AreNotAffected()
    {
        await Register(_node, "Shop", ("ShopFlag", true));
        await Register(_node, "Billing", ("BillingFlag", true));

        await Register(_node, "Billing", ("BillingFlag", true));

        Assert.Equal(["ShopFlag"], await FeatureNames(_node, "Shop"));
        Assert.Empty(await NotInCode(_node));
    }

    [Fact]
    public async Task FeatureSkippedForAnInvalidName_IsNotHidden()
    {
        // Registered by a Node from before the name rules; the application still has it in its code.
        using (var scope = _factories[0].Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IFeatureRepository>()
                .RegisterApplication(new ApplicationDto("Shop"), [new FeatureDto("Old/Name", true), new FeatureDto("Kept", true)]);
        }

        await Register(_node, "Shop", ("Old/Name", true), ("Kept", true));

        Assert.Empty(await NotInCode(_node));
    }

    [Fact]
    public async Task RegistrationWithoutAFeatureList_HidesNothing()
    {
        await Register(_node, "Shop", ("Kept", true));

        var response = await _node.PostAsJsonAsync("/applications", new { AppName = "Shop", Environment = "Test" });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Empty(await NotInCode(_node));
    }

    [Fact]
    public async Task WithHidingTurnedOff_RegistrationHidesNothing()
    {
        var node = CreateNode(hide: false).CreateClient();
        await Register(node, "Shop", ("Kept", true), ("Removed", true));

        await Register(node, "Shop", ("Kept", true));

        Assert.Equal(["Kept", "Removed"], await FeatureNames(node, "Shop"));
        Assert.Empty(await NotInCode(node));
    }

    [Fact]
    public async Task TurningHidingOff_ShowsHiddenFeaturesAgainAtStartup()
    {
        await Register(_node, "Shop", ("Kept", true), ("Removed", true));
        await Register(_node, "Shop", ("Kept", true));
        _factories[0].Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        var restarted = CreateNode(hide: false, dbPath: _factories[0].DbPath).CreateClient();

        Assert.Equal(["Kept", "Removed"], await FeatureNames(restarted, "Shop"));
        Assert.Empty(await NotInCode(restarted));
    }

    [Fact]
    public async Task NotInCodeList_RequiresTheManagerSignature()
    {
        var response = await _node.GetAsync("/not-in-code/features");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private NodeAppFactory CreateNode(bool hide = true, string? dbPath = null)
    {
        var factory = new NodeAppFactory(_manager, settings: new Dictionary<string, string> { [HideSetting] = hide ? "true" : "false" },
            dbPath: dbPath);
        _factories.Add(factory);
        return factory;
    }

    private static async Task Register(HttpClient node, string appName, params (string Name, bool InitialState)[] features)
    {
        var response = await node.PostAsJsonAsync("/applications", new
        {
            AppName = appName,
            Environment = "Test",
            Features = features.Select(f => new { FeatureName = f.Name, InitialState = f.InitialState }),
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task<List<string>> FeatureNames(HttpClient node, string appName)
    {
        var target = $"applications/{appName}/features/";
        var request = new HttpRequestMessage(HttpMethod.Get, "/" + target);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _manager.Sign(NodeAppFactory.NodeName, "GET", target));
        var response = await node.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var features = await response.Content.ReadFromJsonAsync<JsonElement>();
        return features.EnumerateArray().Select(f => f.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToList();
    }

    private async Task<List<JsonElement>> NotInCode(HttpClient node)
    {
        const string target = "not-in-code/features";
        var request = new HttpRequestMessage(HttpMethod.Get, "/" + target);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _manager.Sign(NodeAppFactory.NodeName, "GET", target));
        var response = await node.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToList();
    }

    private HttpRequestMessage SignedPut(string appName, string featureName, bool state)
    {
        var target = $"applications/{appName}/features/{featureName}";
        var body = JsonSerializer.SerializeToUtf8Bytes(new { State = state, ChangedBy = "admin" });
        var request = new HttpRequestMessage(HttpMethod.Put, "/" + target)
        {
            Content = new ByteArrayContent(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } },
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _manager.Sign(NodeAppFactory.NodeName, "PUT", target, body));
        return request;
    }

    public void Dispose()
    {
        foreach (var factory in _factories)
        {
            factory.DisposeAndDeleteDatabase();
        }
    }
}
