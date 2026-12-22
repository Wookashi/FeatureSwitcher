using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Moq;
using Wookashi.FeatureSwitcher.Client.Abstraction.Exceptions;
using Wookashi.FeatureSwitcher.Client.Abstraction.Models;

namespace Wookashi.FeatureSwitcher.Client.Implementation.Tests;

/// <summary>
/// ADR 0009: with a state file, the client synchronizes the states from the Node into the file and takes them
/// from the file at startup, so a start without the Node does not fall back to the initial states.
/// </summary>
public sealed class StateFileTests : IDisposable
{
    private const string NodeAddress = "http://localhost:5000/";
    private const string AppName = "App";
    private const string EnvironmentName = "TestEnv";

    private readonly string _directory = Directory.CreateTempSubdirectory("fs_client_state_").FullName;

    private string StatePath => Path.Combine(_directory, "nested", "states.json");

    #region Configuration

    [Fact]
    public void Configuration_Defaults_StateFileOn_SyncEveryHalfHour_ThreeDayLimit()
    {
        var configuration = new FeatureSwitcherBasicClientConfiguration(AppName, EnvironmentName, new Uri(NodeAddress));

        Assert.True(configuration.UseStateFile);
        Assert.Null(configuration.StateFilePath);
        Assert.Equal(TimeSpan.FromDays(3), configuration.MaxStateFileAge);
        Assert.Equal(TimeSpan.FromMinutes(30), configuration.StateSyncInterval);
    }

    [Fact]
    public void DefaultPath_IsInTheAccountsLocalApplicationData_WithSafeFileName()
    {
        var root = Path.Combine(_directory, "LocalAppData");

        var path = FeatureStateFile.DefaultPath("Shop.Web", "prod uat/1", root);

        Assert.Equal(Path.Combine(root, "FeatureSwitcher", "Shop.Web-prod_uat_1.json"), path);
    }

    [Fact]
    public void DefaultPath_AccountWithoutLocalApplicationData_IsNull()
    {
        Assert.Null(FeatureStateFile.DefaultPath("App", "Env", localApplicationData: ""));
    }

    [Fact]
    public void DefaultPath_DoesNotRequireTheFolderToExist()
    {
        var root = Path.Combine(_directory, "does-not-exist-yet");

        Assert.StartsWith(root, FeatureStateFile.DefaultPath("App", "Env", root));
        Assert.False(string.IsNullOrEmpty(FeatureStateFile.DefaultPath("App", "Env"))); // the real account's folder
    }

    [Fact]
    public void NoDefaultLocationHint_InIis_NamesLoadUserProfile_OtherwiseStateFilePath()
    {
        Assert.Contains("Load User Profile", FeatureStateFile.NoDefaultLocationHint(appPoolId: "ShopPool"));
        Assert.Contains("Set stateFilePath", FeatureStateFile.NoDefaultLocationHint(appPoolId: ""));
    }

    [Fact]
    public void WriteFixHint_InIis_NamesTheApplicationPoolAndLoadUserProfile()
    {
        var hint = FeatureStateFile.WriteFixHint(appPoolId: "ShopPool");

        Assert.Contains("IIS (application pool 'ShopPool')", hint);
        Assert.Contains("Load User Profile", hint);
    }

    // On IIS 10 a pool with "Load User Profile" but setProfileEnvironment=false still resolved
    // LocalApplicationData to the system profile, so advising only "Load User Profile" sent people in circles.
    [Fact]
    public void IisHints_NameSetProfileEnvironment_AndThePoolInTheCommand()
    {
        foreach (var hint in new[] { FeatureStateFile.WriteFixHint(appPoolId: "ShopPool"), FeatureStateFile.NoDefaultLocationHint(appPoolId: "ShopPool") })
        {
            Assert.Contains("setProfileEnvironment", hint);
            Assert.Contains(@"IIS:\AppPools\ShopPool", hint);
        }
    }

    [Fact]
    public void Hints_OutsideIis_DoNotMentionIis()
    {
        foreach (var hint in new[] { FeatureStateFile.WriteFixHint(appPoolId: ""), FeatureStateFile.NoDefaultLocationHint(appPoolId: ""), FeatureStateFile.LockedFileHint() })
        {
            Assert.DoesNotContain("IIS", hint);
            Assert.DoesNotContain("Load User Profile", hint);
        }
    }

    [Theory]
    [InlineData(59)]
    [InlineData(24 * 3600 + 1)]
    public void Configuration_SyncIntervalOutsideOneMinuteTo24Hours_Throws(int seconds)
    {
        Assert.Throws<ArgumentException>(() => Configuration(stateSyncInterval: TimeSpan.FromSeconds(seconds)));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(24 * 3600)]
    public void Configuration_SyncIntervalBoundaries_AreAccepted(int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), Configuration(stateSyncInterval: TimeSpan.FromSeconds(seconds)).StateSyncInterval);
    }

    [Fact]
    public void Configuration_MaxAgeShorterThanInterval_Throws()
    {
        Assert.Throws<ArgumentException>(() => Configuration(maxStateFileAge: TimeSpan.FromMinutes(29)));
        Assert.Throws<ArgumentException>(() =>
            Configuration(maxStateFileAge: TimeSpan.FromHours(5), stateSyncInterval: TimeSpan.FromHours(6)));
    }

    [Fact]
    public void Configuration_MaxAgeEqualToInterval_IsAccepted()
    {
        Assert.Equal(TimeSpan.FromMinutes(30), Configuration(maxStateFileAge: TimeSpan.FromMinutes(30)).MaxStateFileAge);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Configuration_EmptyPath_Throws(string path)
    {
        Assert.Throws<ArgumentException>(() =>
            new FeatureSwitcherBasicClientConfiguration(AppName, EnvironmentName, new Uri(NodeAddress), stateFilePath: path));
    }

    #endregion

    #region File

    [Fact]
    public void File_WrittenAndRead_RoundTrips_WithoutLeftoverTemporaryFiles()
    {
        var synchronizedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        WriteFile(synchronizedAt, ("A", true), ("B", false));
        WriteFile(synchronizedAt, ("A", true), ("B", false)); // replaces the existing file

        var result = FeatureStateFile.Read(StatePath, AppName, EnvironmentName, maxAge: null, DateTimeOffset.UtcNow);

        Assert.Null(result.Problem);
        Assert.Equal(new Dictionary<string, bool> { ["A"] = true, ["B"] = false }, result.States);
        Assert.Equal(synchronizedAt, result.SynchronizedAt);
        Assert.Equal(["states.json"], Directory.GetFiles(Path.GetDirectoryName(StatePath)!).Select(Path.GetFileName));
    }

    [Fact]
    public void File_Missing_IsReportedAsMissing()
    {
        var result = FeatureStateFile.Read(StatePath, AppName, EnvironmentName, null, DateTimeOffset.UtcNow);

        Assert.True(result.Missing);
        Assert.Null(result.States);
    }

    [Fact]
    public void File_Corrupt_IsNotUsed()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        File.WriteAllText(StatePath, "{ not json");

        var result = FeatureStateFile.Read(StatePath, AppName, EnvironmentName, null, DateTimeOffset.UtcNow);

        Assert.Null(result.States);
        Assert.False(result.Missing);
        Assert.NotNull(result.Problem);
    }

    [Theory]
    [InlineData("OtherApp", EnvironmentName)]
    [InlineData(AppName, "OtherEnv")]
    public void File_OfAnotherApplicationOrEnvironment_IsNotUsed(string appName, string environmentName)
    {
        WriteFile(DateTimeOffset.UtcNow, ("A", true));

        Assert.Null(FeatureStateFile.Read(StatePath, appName, environmentName, null, DateTimeOffset.UtcNow).States);
    }

    [Fact]
    public void File_OlderThanTheLimit_IsNotUsed_ButWithoutALimitAnyAgeIs()
    {
        WriteFile(DateTimeOffset.UtcNow.AddDays(-30), ("A", true));

        Assert.Null(FeatureStateFile.Read(StatePath, AppName, EnvironmentName, TimeSpan.FromDays(7), DateTimeOffset.UtcNow).States);
        Assert.NotNull(FeatureStateFile.Read(StatePath, AppName, EnvironmentName, null, DateTimeOffset.UtcNow).States);
    }

    #endregion

    #region Startup

    [Fact]
    public async Task StartWithoutNode_UsesStatesFromTheFile_InsteadOfInitialStates()
    {
        WriteFile(DateTimeOffset.UtcNow.AddMinutes(-10), ("Payments", true), ("Removed", true));
        var node = new FakeNode { Respond = _ => Unreachable() };
        using var provider = BuildProvider(node, Configuration(stateFilePath: StatePath));
        var manager = provider.GetRequiredService<FeatureManager>();

        Assert.True(await manager.IsFeatureEnabledAsync("Payments"));  // from the file, initial state is false
        Assert.False(await manager.IsFeatureEnabledAsync("NotInFile")); // initial state
    }

    [Fact]
    public async Task StartWithoutNode_FileTooOld_UsesInitialStates()
    {
        WriteFile(DateTimeOffset.UtcNow.AddDays(-2), ("Payments", true));
        var node = new FakeNode { Respond = _ => Unreachable() };
        using var provider = BuildProvider(node, Configuration(stateFilePath: StatePath, maxStateFileAge: TimeSpan.FromDays(1)));

        Assert.False(await provider.GetRequiredService<FeatureManager>().IsFeatureEnabledAsync("Payments"));
    }

    [Fact]
    public async Task NodeAnswering_WinsOverTheFile()
    {
        WriteFile(DateTimeOffset.UtcNow, ("Payments", true));
        var node = new FakeNode { Respond = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("false") } };
        using var provider = BuildProvider(node, Configuration(stateFilePath: StatePath));

        Assert.False(await provider.GetRequiredService<FeatureManager>().IsFeatureEnabledAsync("Payments"));
    }

    [Fact]
    public async Task HealthCheck_BeforeTheNodeAnswers_ReportsStatesFromTheFile()
    {
        var synchronizedAt = DateTimeOffset.UtcNow.AddMinutes(-10);
        WriteFile(synchronizedAt, ("Payments", true));
        var node = new FakeNode { Respond = _ => Unreachable() };
        using var provider = BuildProvider(node, Configuration(stateFilePath: StatePath));
        var manager = provider.GetRequiredService<FeatureManager>();
        await manager.IsFeatureEnabledAsync("Payments");

        var check = new FeatureSwitcherHealthCheck(manager);
        var result = await check.CheckHealthAsync(new HealthCheckContext
        {
            Registration = new HealthCheckRegistration("feature-switcher", check, HealthStatus.Degraded, null),
        });

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Contains("state file", result.Description);
        Assert.Equal(synchronizedAt.ToString("o"), result.Data["statesFromFileSynchronizedAt"]);
    }

    [Fact]
    public void StateFileOff_NoSynchronizationIsRegistered()
    {
        using var provider = BuildProvider(new FakeNode(),
            new FeatureSwitcherBasicClientConfiguration(AppName, EnvironmentName, new Uri(NodeAddress), useStateFile: false));

        Assert.DoesNotContain(provider.GetServices<IHostedService>(), s => s is FeatureStateSyncService);
    }

    [Fact]
    public void WithStateFile_SynchronizationIsRegistered_AfterTheStartupService()
    {
        using var provider = BuildProvider(new FakeNode(), Configuration(stateFilePath: StatePath));

        var services = provider.GetServices<IHostedService>().ToList();
        Assert.IsType<FeatureSwitcherStartupService>(services[0]);
        Assert.IsType<FeatureStateSyncService>(services[1]);
    }

    #endregion

    #region Synchronization

    [Fact]
    public async Task Synchronization_AsksForAllFeaturesInOneRequest_AndWritesTheFile()
    {
        var node = new FakeNode
        {
            Respond = r => Json(new Dictionary<string, bool> { ["Payments"] = true, ["NotInFile"] = false }),
        };
        var (manager, sync) = CreateSync(node);

        await sync.SynchronizeOnceAsync(CancellationToken.None);

        var request = Assert.Single(node.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/applications/App/states", request.Path);
        Assert.Equal(["Payments", "NotInFile"], JsonSerializer.Deserialize<string[]>(request.Body!)!);

        var file = FeatureStateFile.Read(StatePath, AppName, EnvironmentName, null, DateTimeOffset.UtcNow);
        Assert.Equal(new Dictionary<string, bool> { ["Payments"] = true, ["NotInFile"] = false }, file.States);
        Assert.True(manager.IsNodeReachable);
    }

    [Fact]
    public async Task Synchronization_UpdatesTheInMemoryStates()
    {
        var node = new FakeNode { Respond = _ => Json(new Dictionary<string, bool> { ["Payments"] = true }) };
        var (manager, sync) = CreateSync(node);
        await sync.SynchronizeOnceAsync(CancellationToken.None);

        node.Respond = _ => Unreachable();

        Assert.True(await manager.IsFeatureEnabledAsync("Payments")); // last known state from the synchronization
    }

    [Fact]
    public async Task Synchronization_WithAnOlderNode_WritesNoFile_WarnsOnce_AndStartsWritingOnceTheNodeIsUpdated()
    {
        var node = new FakeNode { Respond = _ => new HttpResponseMessage(HttpStatusCode.NotFound) };
        var manager = new FeatureManager(AppName, EnvironmentName, new Uri(NodeAddress), Features(), Factory(node));
        var logger = new CapturingLogger<FeatureStateSyncService>();
        var sync = new FeatureStateSyncService(manager, AppName, EnvironmentName, StatePath, TimeSpan.FromHours(1), logger);

        await sync.SynchronizeOnceAsync(CancellationToken.None);
        await sync.SynchronizeOnceAsync(CancellationToken.None);
        Assert.False(File.Exists(StatePath));
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("does not support state synchronization"));
        // Later attempts leave a Debug entry, so the log shows that checking goes on.
        Assert.Single(logger.Entries, e => e.Level == LogLevel.Debug && e.Message.Contains("still does not support state synchronization"));

        // The Node is updated; the application is not restarted.
        node.Respond = _ => Json(new Dictionary<string, bool> { ["Payments"] = true });
        await sync.SynchronizeOnceAsync(CancellationToken.None);

        Assert.True(File.Exists(StatePath));
        Assert.Equal(LogLevel.Information, logger.Entries[^1].Level);
    }

    [Fact]
    public async Task Synchronization_NodeUnreachable_KeepsThePreviousFile_AndTriesAgainLater()
    {
        WriteFile(DateTimeOffset.UtcNow.AddMinutes(-30), ("Payments", true));
        var before = File.ReadAllText(StatePath);
        var node = new FakeNode { Respond = _ => Unreachable() };
        var (_, sync) = CreateSync(node);

        await sync.SynchronizeOnceAsync(CancellationToken.None);
        Assert.Equal(before, File.ReadAllText(StatePath));
    }

    [Fact]
    public async Task Synchronization_FileCannotBeWritten_DoesNotThrow()
    {
        // A directory in place of the file makes the write fail.
        Directory.CreateDirectory(StatePath);
        var node = new FakeNode { Respond = _ => Json(new Dictionary<string, bool> { ["Payments"] = true }) };
        var (_, sync) = CreateSync(node);

        await sync.SynchronizeOnceAsync(CancellationToken.None);
    }

    // On Windows another process (there an audio tool, usually an antivirus scanner) briefly opened the helper
    // file File.Replace creates, and the write failed; the next attempt came only after a whole interval.
    [Fact]
    public async Task Synchronization_FileBrieflyLocked_IsRetriedRightAway()
    {
        var node = new FakeNode { Respond = _ => Json(new Dictionary<string, bool> { ["Payments"] = true }) };
        var manager = new FeatureManager(AppName, EnvironmentName, new Uri(NodeAddress), Features(), Factory(node));
        var logger = new CapturingLogger<FeatureStateSyncService>();
        var attempts = 0;
        var sync = new FeatureStateSyncService(
            manager, AppName, EnvironmentName, StatePath, TimeSpan.FromHours(1), logger,
            writeRetryDelays: [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
            write: (path, content) =>
            {
                if (++attempts <= 2) throw new IOException("Unable to remove the file to be replaced.");
                FeatureStateFile.Write(path, content);
            });

        await sync.SynchronizeOnceAsync(CancellationToken.None);

        Assert.Equal(3, attempts);
        Assert.True(File.Exists(StatePath));
        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task Synchronization_FileStaysLocked_WarnsWithTheLockedFileHint_NotThePermissionOne()
    {
        var node = new FakeNode { Respond = _ => Json(new Dictionary<string, bool> { ["Payments"] = true }) };
        var manager = new FeatureManager(AppName, EnvironmentName, new Uri(NodeAddress), Features(), Factory(node));
        var logger = new CapturingLogger<FeatureStateSyncService>();
        var attempts = 0;
        var sync = new FeatureStateSyncService(
            manager, AppName, EnvironmentName, StatePath, TimeSpan.FromHours(1), logger,
            writeRetryDelays: [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
            write: (_, _) => { attempts++; throw new IOException("Unable to remove the file to be replaced."); });

        await sync.SynchronizeOnceAsync(CancellationToken.None);

        Assert.Equal(4, attempts);
        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains("Another process may be holding the file", warning.Message);
    }

    [Fact]
    public async Task Synchronization_AccessDenied_IsNotRetried()
    {
        var node = new FakeNode { Respond = _ => Json(new Dictionary<string, bool> { ["Payments"] = true }) };
        var manager = new FeatureManager(AppName, EnvironmentName, new Uri(NodeAddress), Features(), Factory(node));
        var logger = new CapturingLogger<FeatureStateSyncService>();
        var attempts = 0;
        var sync = new FeatureStateSyncService(
            manager, AppName, EnvironmentName, StatePath, TimeSpan.FromHours(1), logger,
            writeRetryDelays: [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero],
            write: (_, _) => { attempts++; throw new UnauthorizedAccessException("Access to the path is denied."); });

        await sync.SynchronizeOnceAsync(CancellationToken.None);

        Assert.Equal(1, attempts);
        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.DoesNotContain("Another process may be holding the file", warning.Message);
    }

    // The exception text ends with a full stop and the template continues the sentence, which used to show "denied..".
    [Fact]
    public async Task Writing_WhenTheReasonEndsWithAFullStop_LogsASingleFullStop()
    {
        var node = new FakeNode { Respond = _ => Json(new Dictionary<string, bool> { ["Payments"] = true }) };
        var manager = new FeatureManager(AppName, EnvironmentName, new Uri(NodeAddress), Features(), Factory(node));
        var logger = new CapturingLogger<FeatureStateSyncService>();
        var sync = new FeatureStateSyncService(
            manager, AppName, EnvironmentName, StatePath, TimeSpan.FromHours(1), logger,
            writeRetryDelays: [],
            write: (_, _) => throw new UnauthorizedAccessException("Access to the path is denied."));

        await sync.SynchronizeOnceAsync(CancellationToken.None);

        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains("Access to the path is denied. Without the file", warning.Message);
        Assert.DoesNotContain("..", warning.Message);
    }

    [Theory]
    [InlineData("Access to the path is denied.", "Access to the path is denied")]
    [InlineData("The Node did not answer within 00:00:03. ", "The Node did not answer within 00:00:03")]
    [InlineData("No answer", "No answer")]
    public void LogTextReason_DropsTheClosingFullStop(string message, string expected) =>
        Assert.Equal(expected, LogText.Reason(new InvalidOperationException(message)));

    [Fact]
    public async Task BackgroundLoop_SynchronizesRightAfterStart_AndStopsCleanly()
    {
        var node = new FakeNode { Respond = _ => Json(new Dictionary<string, bool> { ["Payments"] = true }) };
        var (_, sync) = CreateSync(node);

        await sync.StartAsync(CancellationToken.None);
        for (var i = 0; i < 100 && !File.Exists(StatePath); i++)
        {
            await Task.Delay(20);
        }

        await sync.StopAsync(CancellationToken.None);
        Assert.True(File.Exists(StatePath));
        Assert.Single(node.Requests); // the next one only after the interval
    }

    #endregion

    #region Logs

    [Fact]
    public async Task Synchronization_LogsTheFirstWriteAndTheFirstAfterAFailure_AtInformation_OthersAtDebug()
    {
        var node = new FakeNode { Respond = _ => Json(new Dictionary<string, bool> { ["Payments"] = true }) };
        var manager = new FeatureManager(AppName, EnvironmentName, new Uri(NodeAddress), Features(), Factory(node));
        var logger = new CapturingLogger<FeatureStateSyncService>();
        var sync = new FeatureStateSyncService(manager, AppName, EnvironmentName, StatePath, TimeSpan.FromHours(1), logger);

        await sync.SynchronizeOnceAsync(CancellationToken.None);
        await sync.SynchronizeOnceAsync(CancellationToken.None);
        node.Respond = _ => Unreachable();
        await sync.SynchronizeOnceAsync(CancellationToken.None);
        node.Respond = _ => Json(new Dictionary<string, bool> { ["Payments"] = true });
        await sync.SynchronizeOnceAsync(CancellationToken.None);

        Assert.Equal(
            [LogLevel.Information, LogLevel.Debug, LogLevel.Warning, LogLevel.Information],
            logger.Entries.Select(e => e.Level));
        Assert.Contains("Saved the states of 1 feature(s) from the Node to the state file", logger.Entries[0].Message);
    }

    [Fact]
    public async Task Synchronization_FileCannotBeWritten_WarnsOnce_ThenDebug_ThenInformationWhenFixed()
    {
        Directory.CreateDirectory(StatePath); // a directory in place of the file makes the write fail
        var node = new FakeNode { Respond = _ => Json(new Dictionary<string, bool> { ["Payments"] = true }) };
        var manager = new FeatureManager(AppName, EnvironmentName, new Uri(NodeAddress), Features(), Factory(node));
        var logger = new CapturingLogger<FeatureStateSyncService>();
        var sync = new FeatureStateSyncService(manager, AppName, EnvironmentName, StatePath, TimeSpan.FromHours(1), logger, writeRetryDelays: []); // retries are covered separately

        await sync.SynchronizeOnceAsync(CancellationToken.None);
        await sync.SynchronizeOnceAsync(CancellationToken.None);
        Directory.Delete(StatePath);
        await sync.SynchronizeOnceAsync(CancellationToken.None);

        Assert.Equal([LogLevel.Warning, LogLevel.Debug, LogLevel.Information], logger.Entries.Select(e => e.Level));
        Assert.Contains("cannot start while the Node is unavailable", logger.Entries[0].Message);
    }

    [Fact]
    public async Task StartWithoutNode_StartupWarning_SaysStatesComeFromTheFile()
    {
        var synchronizedAt = new DateTimeOffset(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
        var node = new FakeNode { Respond = _ => Unreachable() };
        var manager = new FeatureManager(AppName, EnvironmentName, new Uri(NodeAddress), Features(), Factory(node));
        manager.UseStatesFromFile(new Dictionary<string, bool> { ["Payments"] = true }, synchronizedAt);
        var logger = new CapturingLogger<FeatureSwitcherStartupService>();
        var service = new FeatureSwitcherStartupService(manager, stateFileEnabled: true, logger, [TimeSpan.FromHours(1)]);

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        var warning = Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning);
        Assert.Contains("starts on the states from the state file synchronized at 2026-12-20 10:00:00Z", warning.Message);
    }

    [Theory]
    [InlineData(true, "there is no usable one")]
    [InlineData(false, "the state file is turned off (useStateFile: false)")]
    public async Task StartWithoutNode_NoStatesFromAFile_DoesNotStart_AndSaysWhy(bool stateFileEnabled, string why)
    {
        var node = new FakeNode { Respond = _ => Unreachable() };
        var manager = new FeatureManager(AppName, EnvironmentName, new Uri(NodeAddress), Features(), Factory(node));
        var logger = new CapturingLogger<FeatureSwitcherStartupService>();
        var service = new FeatureSwitcherStartupService(manager, stateFileEnabled, logger, [TimeSpan.FromHours(1)]);

        await Assert.ThrowsAsync<NodeUnreachableException>(() => service.StartAsync(CancellationToken.None));

        var error = Assert.Single(logger.Entries, e => e.Level == LogLevel.Error);
        Assert.Contains("the application does not start", error.Message);
        Assert.Contains(why, error.Message);
    }

    [Fact]
    public async Task StartWithoutNode_ThroughAddFeatureFlags_StartsFromTheFile_OrFailsWithoutIt()
    {
        var node = new FakeNode { Respond = _ => Unreachable() };

        using (var withoutFile = BuildProvider(node, Configuration(stateFilePath: StatePath)))
        {
            var startup = withoutFile.GetServices<IHostedService>().OfType<FeatureSwitcherStartupService>().Single();
            await Assert.ThrowsAsync<NodeUnreachableException>(() => startup.StartAsync(CancellationToken.None));
        }

        WriteFile(DateTimeOffset.UtcNow.AddMinutes(-10), ("Payments", true));
        using var withFile = BuildProvider(node, Configuration(stateFilePath: StatePath));
        var service = withFile.GetServices<IHostedService>().OfType<FeatureSwitcherStartupService>().Single();
        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None);

        Assert.True(await withFile.GetRequiredService<FeatureManager>().IsFeatureEnabledAsync("Payments"));
    }

    #endregion

    private static FeatureSwitcherBasicClientConfiguration Configuration(
        string? stateFilePath = null, TimeSpan? maxStateFileAge = null, TimeSpan? stateSyncInterval = null) =>
        new(AppName, EnvironmentName, new Uri(NodeAddress),
            stateFilePath: stateFilePath, maxStateFileAge: maxStateFileAge, stateSyncInterval: stateSyncInterval);

    private static List<IFeatureStateModel> Features() =>
        [new FeatureStateModel("Payments", initialState: false), new FeatureStateModel("NotInFile", initialState: false)];

    private static ServiceProvider BuildProvider(FakeNode node, FeatureSwitcherBasicClientConfiguration configuration)
    {
        var services = new ServiceCollection();
        services.AddSingleton(Factory(node));
        services.AddFeatureFlags(configuration, Features());
        return services.BuildServiceProvider();
    }

    private (FeatureManager Manager, FeatureStateSyncService Sync) CreateSync(FakeNode node)
    {
        var manager = new FeatureManager(AppName, EnvironmentName, new Uri(NodeAddress), Features(), Factory(node));
        return (manager, new FeatureStateSyncService(manager, AppName, EnvironmentName, StatePath, TimeSpan.FromHours(1)));
    }

    private static IHttpClientFactory Factory(FakeNode node)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient(node, disposeHandler: false));
        return factory.Object;
    }

    private void WriteFile(DateTimeOffset synchronizedAt, params (string Name, bool State)[] states) =>
        FeatureStateFile.Write(StatePath, new FeatureStateFile.Content
        {
            FormatVersion = FeatureStateFile.CurrentFormatVersion,
            ApplicationName = AppName,
            EnvironmentName = EnvironmentName,
            SynchronizedAt = synchronizedAt,
            States = states.ToDictionary(s => s.Name, s => s.State),
        });

    private static HttpResponseMessage Unreachable() =>
        throw new HttpRequestException("Connection refused", new SocketException());

    private static HttpResponseMessage Json(Dictionary<string, bool> states) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(states)) };

    private sealed class FakeNode : HttpMessageHandler
    {
        private readonly object _lock = new();

        public List<(HttpMethod Method, string Path, string? Body)> Requests { get; } = [];

        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.Created);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (_lock) Requests.Add((request.Method, request.RequestUri!.AbsolutePath, body));
            return Respond(request);
        }
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        private readonly object _lock = new();

        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_lock) Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);
}
