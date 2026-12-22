using System.Net;
using Moq;
using Moq.Protected;
using Wookashi.FeatureSwitcher.Client.Abstraction.Exceptions;
using Wookashi.FeatureSwitcher.Client.Abstraction.Models;
using Wookashi.FeatureSwitcher.Client.Implementation;

namespace Wookashi.FeatureSwitcher.Client.Implementation.Tests;

public class FeatureSwitcherStartupServiceTests
{
    private const string NodeAddress = "http://localhost:5000/";
    private const string AppName = "TestApp";
    private const string EnvironmentName = "TestEnv";

    private static FeatureManager CreateManagerWithUnreachableNode()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ThrowsAsync(new HttpRequestException(
                "Connection refused",
                new System.Net.Sockets.SocketException()));

        var httpClient = new HttpClient(handlerMock.Object);
        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(httpClient);

        return new FeatureManager(
            AppName,
            EnvironmentName,
            new Uri(NodeAddress),
            new List<IFeatureStateModel>
            {
                new FeatureStateModel("TestFlag", initialState: true),
            },
            factoryMock.Object);
    }

    private static FeatureManager CreateManagerWithReachableNode()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.IsAny<HttpRequestMessage>(),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage { StatusCode = HttpStatusCode.Created });

        var httpClient = new HttpClient(handlerMock.Object);
        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(httpClient);

        return new FeatureManager(
            AppName,
            EnvironmentName,
            new Uri(NodeAddress),
            new List<IFeatureStateModel>(),
            factoryMock.Object);
    }

    [Fact]
    public async Task StartAsync_NodeUnreachable_StateFileOff_Throws()
    {
        var manager = CreateManagerWithUnreachableNode();
        var service = new FeatureSwitcherStartupService(manager, stateFileEnabled: false);

        await Assert.ThrowsAsync<NodeUnreachableException>(
            () => service.StartAsync(CancellationToken.None));
    }

    [Fact]
    public async Task StartAsync_NodeUnreachable_WithStatesFromTheFile_Starts()
    {
        var manager = CreateManagerWithUnreachableNode();
        manager.UseStatesFromFile(new Dictionary<string, bool>(), DateTimeOffset.UtcNow);
        var service = new FeatureSwitcherStartupService(manager, stateFileEnabled: true);

        await service.StartAsync(CancellationToken.None);
        await service.StopAsync(CancellationToken.None); // stops the background registration
    }

    [Fact]
    public async Task StartAsync_RegistersSuccessfully_WhenNodeIsReachable()
    {
        var manager = CreateManagerWithReachableNode();
        var service = new FeatureSwitcherStartupService(manager, stateFileEnabled: true);

        await service.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task StartAsync_NodeUnreachable_StateFileOnButNoStatesFromIt_Throws()
    {
        var manager = CreateManagerWithUnreachableNode();
        var service = new FeatureSwitcherStartupService(manager, stateFileEnabled: true);

        await Assert.ThrowsAsync<NodeUnreachableException>(
            () => service.StartAsync(CancellationToken.None));
    }

    [Fact]
    public async Task StartAsync_DefaultsToNotAllowingStartWithoutNode()
    {
        var manager = CreateManagerWithUnreachableNode();
        var service = new FeatureSwitcherStartupService(manager);

        await Assert.ThrowsAsync<NodeUnreachableException>(
            () => service.StartAsync(CancellationToken.None));
    }

    // IIS (in-process) keeps answering HTTP 500.30 after a failed start, even once the Node is back, so
    // "a restart policy does it automatically" was wrong there; found in the IIS test.
    [Fact]
    public void RestartHint_InIis_SaysToRecycleThePool()
    {
        var hint = FeatureSwitcherStartupService.RestartHint(appPoolId: "ShopPool");

        Assert.Contains("IIS does not start the application again by itself", hint);
        Assert.Contains("Restart-WebAppPool 'ShopPool'", hint);
        Assert.DoesNotContain("restart policy does it automatically", hint);
    }

    // The hint used to send readers to "the state file entry above", which without a pool profile only says that
    // the file does not exist yet; the pool settings have to be in the hint itself.
    [Fact]
    public void RestartHint_InIis_NamesThePoolSettingsItself()
    {
        var hint = FeatureSwitcherStartupService.RestartHint(appPoolId: "ShopPool");

        Assert.Contains("Load User Profile", hint);
        Assert.Contains("setProfileEnvironment", hint);
        Assert.Contains("Set-ItemProperty 'IIS:\\AppPools\\ShopPool'", hint);
        Assert.DoesNotContain("entry above", hint);
    }

    [Fact]
    public void RestartHint_OutsideIis_NamesARestartPolicy()
    {
        var hint = FeatureSwitcherStartupService.RestartHint(appPoolId: "");

        Assert.Contains("restart policy", hint);
        Assert.DoesNotContain("IIS", hint);
    }

    // With useStateFile: false no pool setting helps, so advising "Load User Profile" there was misleading.
    [Fact]
    public void RestartHint_InIis_WithTheStateFileOff_OnlySaysToRecycleThePool()
    {
        var hint = FeatureSwitcherStartupService.RestartHint(appPoolId: "ShopPool", stateFileEnabled: false);

        Assert.Contains("Restart-WebAppPool 'ShopPool'", hint);
        Assert.DoesNotContain("Load User Profile", hint);
        Assert.DoesNotContain("setProfileEnvironment", hint);
    }
}
