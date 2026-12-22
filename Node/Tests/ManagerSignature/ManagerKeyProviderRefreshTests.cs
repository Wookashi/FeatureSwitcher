using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Node.Api.Configuration;
using Wookashi.FeatureSwitcher.Node.Api.Security;
using Wookashi.FeatureSwitcher.Node.Database.Extensions;

namespace Wookashi.FeatureSwitcher.Node.Database.Tests.ManagerSignature;

/// <summary>
/// The scheduled key refresh drops keys the Manager no longer publishes, and nothing else: an answer
/// without keys or no answer keeps what the node knows.
/// </summary>
public sealed class ManagerKeyProviderRefreshTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"fs_node_refresh_{Guid.NewGuid():N}.db");
    private readonly FakeManager _manager = new();
    private readonly List<ServiceProvider> _providers = [];

    [Fact]
    public async Task Refresh_DropsAKeyTheManagerNoLongerPublishes()
    {
        var retired = _manager.ActiveKid;
        _manager.ActiveKid = _manager.AddKey();
        var node = StartNode();
        await node.InitializeAsync();
        Assert.NotNull(await node.FindKeyAsync(retired));

        _manager.RemoveKey(retired);
        await node.RefreshKeysAsync();

        Assert.Null(await node.FindKeyAsync(retired));
        Assert.NotNull(await node.FindKeyAsync(_manager.ActiveKid));
    }

    [Fact]
    public async Task Refresh_LearnsANewKey()
    {
        var node = StartNode();
        await node.InitializeAsync();
        var fetchesBefore = _manager.KeyFetches;

        var added = _manager.AddKey();
        await node.RefreshKeysAsync();

        Assert.NotNull(await node.FindKeyAsync(added));
        // Known after the refresh: no fetch for the unknown key id.
        Assert.Equal(fetchesBefore + 1, _manager.KeyFetches);
    }

    [Theory]
    [InlineData(ManagerBehavior.Down, false)]
    [InlineData(ManagerBehavior.ServerError, false)]
    [InlineData(ManagerBehavior.NotFound, false)]
    [InlineData(ManagerBehavior.SpaFallback, false)]
    [InlineData(ManagerBehavior.NotFound, true)]
    [InlineData(ManagerBehavior.SpaFallback, true)]
    public async Task Refresh_WithoutKeysInTheAnswer_KeepsTheKnownKeysAndRequiresSignatures(
        ManagerBehavior behavior, bool allowUnsignedRequestsUntilManagerSigns)
    {
        var node = StartNode(allowUnsignedRequestsUntilManagerSigns);
        await node.InitializeAsync();

        _manager.Behavior = behavior;
        await node.RefreshKeysAsync();

        Assert.Equal(ManagerSignatureMode.Signing, node.Mode);
        Assert.True(node.IsSignatureRequired);
        _manager.Behavior = ManagerBehavior.Down;
        Assert.NotNull(await node.FindKeyAsync(_manager.ActiveKid));
    }

    [Fact]
    public async Task BackgroundService_FetchesTheKeysAgainAfterEachInterval()
    {
        var node = StartNode();
        var time = new ImmediateTimeProvider();
        using var service = new ManagerKeyBootstrapHostedService(node, time, NullLogger<ManagerKeyBootstrapHostedService>.Instance);

        await service.StartAsync(CancellationToken.None);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_manager.KeyFetches < 3 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        await service.StopAsync(CancellationToken.None);

        // One fetch at startup, then one per interval.
        Assert.True(_manager.KeyFetches >= 3, $"Expected at least 3 key fetches, got {_manager.KeyFetches}.");
        Assert.All(time.Delays, delay => Assert.Equal(ManagerKeyProvider.KeyRefreshInterval, delay));
    }

    private ManagerKeyProvider StartNode(bool allowUnsignedRequestsUntilManagerSigns = false)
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
            Options.Create(new ManagerSettings
            {
                Url = NodeAppFactory.ManagerUrl,
                AllowUnsignedRequestsUntilManagerSigns = allowUnsignedRequestsUntilManagerSigns,
            }),
            new FakeManagerHttpClientFactory(new FakeManagerHandler(_manager)),
            provider.GetRequiredService<IServiceScopeFactory>(),
            TimeProvider.System,
            NullLogger<ManagerKeyProvider>.Instance);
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

/// <summary>Ends every delay right away and records how long it was asked to be.</summary>
internal sealed class ImmediateTimeProvider : TimeProvider
{
    public System.Collections.Concurrent.ConcurrentQueue<TimeSpan> Delays { get; } = new();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        if (dueTime != Timeout.InfiniteTimeSpan)
        {
            Delays.Enqueue(dueTime);
            ThreadPool.QueueUserWorkItem(_ => callback(state));
        }

        return new NoOpTimer();
    }

    private sealed class NoOpTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
