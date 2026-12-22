using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Repositories;

namespace Wookashi.FeatureSwitcher.Node.Database.Tests.ManagerSignature;

/// <summary>
/// /health/live is called by container probes with a short timeout; it must answer from memory only,
/// whatever the state of the database or the Manager. Security and dependency details live in /health.
/// </summary>
public sealed class NodeHealthEndpointTests : IDisposable
{
    private readonly FakeManager _manager = new();
    private NodeAppFactory? _factory;

    /// <summary>A trust store that hangs, standing in for a locked database.</summary>
    private sealed class HangingTrustRepository : IManagerTrustRepository
    {
        public ManagerTrustDto? Load()
        {
            Thread.Sleep(TimeSpan.FromSeconds(30));
            return null;
        }

        public void Save(ManagerTrustDto trust) => Thread.Sleep(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Liveness_AnswersAtOnce_EvenWhenTheDatabaseHangs()
    {
        // With AllowUnsignedRequestsUntilManagerSigns the signature mode depends on the stored state, i.e. on the database.
        _factory = new NodeAppFactory(_manager, allowUnsignedRequestsUntilManagerSigns: true,
            configureServices: s => s.AddScoped<IManagerTrustRepository, HangingTrustRepository>());
        var node = _factory.CreateClient();

        var stopwatch = Stopwatch.StartNew();
        var response = await node.GetAsync("/health/live");
        stopwatch.Stop();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"/health/live took {stopwatch.Elapsed}.");
    }

    [Fact]
    public async Task Liveness_DoesNotReportSecurity_FullHealthDoes()
    {
        _factory = new NodeAppFactory(_manager);
        var node = _factory.CreateClient();

        var live = await node.GetFromJsonAsync<JsonElement>("/health/live");
        var full = await node.GetFromJsonAsync<JsonElement>("/health");

        Assert.False(live.TryGetProperty("managerSignatureRequired", out _));
        Assert.True(full.GetProperty("managerSignatureRequired").GetBoolean());
    }

    public void Dispose()
    {
        _factory?.DisposeAndDeleteDatabase();
        _manager.Dispose();
    }
}
