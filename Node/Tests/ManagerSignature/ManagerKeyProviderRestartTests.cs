using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Node.Api.Configuration;
using Wookashi.FeatureSwitcher.Node.Api.Security;
using Wookashi.FeatureSwitcher.Node.Database.Extensions;

namespace Wookashi.FeatureSwitcher.Node.Database.Tests.ManagerSignature;

/// <summary>What a node learned survives a restart in the real SQLite database, even with the Manager down.</summary>
public sealed class ManagerKeyProviderRestartTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"fs_node_trust_{Guid.NewGuid():N}.db");
    private readonly FakeManager _manager = new();
    private readonly List<ServiceProvider> _providers = [];

    private ManagerKeyProvider StartNode()
    {
        var services = new ServiceCollection();
        services.AddDatabase($"Data Source={_dbPath}");
        var provider = services.BuildServiceProvider();
        _providers.Add(provider);
        using (var scope = provider.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<FeaturesDataContext>().Database.Migrate();
        }

        return new ManagerKeyProvider(
            Options.Create(new ManagerSettings { Url = NodeAppFactory.ManagerUrl, AllowUnsignedRequestsUntilManagerSigns = true }),
            new FakeManagerHttpClientFactory(new FakeManagerHandler(_manager)),
            provider.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            NullLogger<ManagerKeyProvider>.Instance);
    }

    [Fact]
    public async Task SigningMode_AndKeys_SurviveRestart_WithManagerDown()
    {
        await StartNode().InitializeAsync();

        _manager.Behavior = ManagerBehavior.Down;
        var restarted = StartNode();
        await restarted.InitializeAsync();

        Assert.Equal(ManagerSignatureMode.Signing, restarted.Mode);
        Assert.NotNull(await restarted.FindKeyAsync(_manager.ActiveKid));
    }

    [Fact]
    public async Task LegacyMode_SurvivesRestart_WithManagerDown()
    {
        _manager.Behavior = ManagerBehavior.NotFound;
        await StartNode().InitializeAsync();

        _manager.Behavior = ManagerBehavior.Down;
        var restarted = StartNode();
        await restarted.InitializeAsync();

        Assert.Equal(ManagerSignatureMode.Legacy, restarted.Mode);
        Assert.True(await restarted.AcceptsUnsignedRequestAsync());
    }

    public void Dispose()
    {
        foreach (var provider in _providers)
        {
            provider.Dispose();
        }

        _manager.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(_dbPath + suffix);
        }
    }
}
