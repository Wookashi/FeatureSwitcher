using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Repositories;

namespace Wookashi.FeatureSwitcher.Node.Database.Tests.ManagerSignature;

/// <summary>
/// ADR 0009: POST /applications/{app}/states serves the client's background synchronization. It returns only
/// the features the caller names, is open like the other client endpoints and is not a use of the features.
/// </summary>
public sealed class NodeStateSyncEndpointTests : IDisposable
{
    private readonly FakeManager _manager = new();
    private readonly NodeAppFactory _factory;
    private readonly HttpClient _node;

    public NodeStateSyncEndpointTests()
    {
        _factory = new NodeAppFactory(_manager);
        _node = _factory.CreateClient();
    }

    [Fact]
    public async Task ReturnsStatesOfTheNamedFeatures_WithoutManagerSignature()
    {
        await Register("Shop", ("On", true), ("Off", false), ("NotAsked", true));

        var states = await Sync("Shop", "On", "Off");

        Assert.Equal(new Dictionary<string, bool> { ["On"] = true, ["Off"] = false }, states);
    }

    [Fact]
    public async Task ReturnsTheStateSetInTheManager_NotTheInitialState()
    {
        await Register("Shop", ("Flag", false));
        using (var scope = _factory.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<IFeatureRepository>()
                .UpdateFeature(new ApplicationDto("Shop"), new FeatureDto("Flag", true));
        }

        Assert.True((await Sync("Shop", "Flag"))["Flag"]);
    }

    [Fact]
    public async Task UnknownFeaturesAndApplications_AreLeftOut()
    {
        await Register("Shop", ("Known", true));

        Assert.Equal(new Dictionary<string, bool> { ["Known"] = true }, await Sync("Shop", "Known", "Unknown", "Bad/Name"));
        Assert.Empty(await Sync("NoSuchApp", "Known"));
    }

    [Fact]
    public async Task DoesNotRevealFeaturesOfOtherApplications()
    {
        await Register("Shop", ("ShopFlag", true));
        await Register("Billing", ("BillingFlag", true));

        Assert.Empty(await Sync("Shop", "BillingFlag"));
    }

    [Fact]
    public async Task IsNotCountedAsAUseOfTheFeatures()
    {
        await Register("Shop", ("Synced", true), ("Read", true));

        await Sync("Shop", "Synced");
        Assert.Equal(HttpStatusCode.OK, (await _node.GetAsync("/applications/Shop/features/Read/state/")).StatusCode);

        using var scope = _factory.Services.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IFeatureRepository>();
        repository.FlushFeatureUsage();
        var features = repository.GetFeaturesWithUsageForApplication(new ApplicationDto("Shop")).ToDictionary(f => f.Name);
        Assert.Null(features["Synced"].LastReadAt);
        Assert.NotNull(features["Read"].LastReadAt);
    }

    [Fact]
    public async Task DoesNotRestoreFeaturesPendingDeletion()
    {
        await Register("Shop", ("Stale", true));
        using (var scope = _factory.Services.CreateScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IFeatureRepository>();
            repository.FlushFeatureUsage();
            Assert.Equal(1, repository.MarkStaleApplicationFeaturesPending(DateTime.UtcNow.AddMinutes(1)));
        }

        Assert.Empty(await Sync("Shop", "Stale"));

        using (var scope = _factory.Services.CreateScope())
        {
            var pending = scope.ServiceProvider.GetRequiredService<IFeatureRepository>().GetPendingFeatures();
            Assert.Contains(pending, p => p.FeatureName == "Stale");
        }
    }

    [Fact]
    public async Task MoreThanTheLimitOfNames_IsRefused()
    {
        var names = Enumerable.Range(0, Program.MaxFeatureStatesPerRequest + 1).Select(i => $"F{i}").ToArray();

        var response = await _node.PostAsJsonAsync("/applications/Shop/states", names);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task TheLimitOfNames_IsAccepted()
    {
        var names = Enumerable.Range(0, Program.MaxFeatureStatesPerRequest).Select(i => $"F{i}").ToArray();

        var response = await _node.PostAsJsonAsync("/applications/Shop/states", names);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task Register(string appName, params (string Name, bool InitialState)[] features)
    {
        var response = await _node.PostAsJsonAsync("/applications", new
        {
            AppName = appName,
            Environment = "Test",
            Features = features.Select(f => new { FeatureName = f.Name, InitialState = f.InitialState }),
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    private async Task<Dictionary<string, bool>> Sync(string appName, params string[] featureNames)
    {
        var response = await _node.PostAsJsonAsync($"/applications/{Uri.EscapeDataString(appName)}/states", featureNames);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<Dictionary<string, bool>>())!;
    }

    public void Dispose() => _factory.DisposeAndDeleteDatabase();
}
