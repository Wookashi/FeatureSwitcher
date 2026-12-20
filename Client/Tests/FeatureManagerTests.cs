using System.Net;
using System.Text.Json;
using Moq;
using Moq.Protected;
using Wookashi.FeatureSwitcher.Client.Abstraction.Exceptions;
using Wookashi.FeatureSwitcher.Client.Abstraction.Models;

namespace Wookashi.FeatureSwitcher.Client.Implementation.Tests;

public class FeatureManagerTests
{
    private const string NodeAddress = "http://localhost:5000/";
    private const string AppName = "TestApp";
    private const string EnvironmentName = "TestEnv";

    private static Mock<IHttpClientFactory> CreateMockHttpClientFactory(Mock<HttpMessageHandler> handlerMock)
    {
        var httpClient = new HttpClient(handlerMock.Object);
        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(httpClient);
        return factoryMock;
    }

    private static void SetupRegistrationEndpoint(Mock<HttpMessageHandler> handlerMock, HttpStatusCode statusCode = HttpStatusCode.Created,
        string? problemBody = null)
    {
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.Is<HttpRequestMessage>(req =>
                    req.Method == HttpMethod.Post &&
                    req.RequestUri != null &&
                    req.RequestUri.ToString() == $"{NodeAddress}applications"
                ),
                ItExpr.IsAny<CancellationToken>()
            )
            .ReturnsAsync(() => new HttpResponseMessage
            {
                StatusCode = statusCode,
                ReasonPhrase = statusCode == HttpStatusCode.Created ? "Created" : "Error",
                Content = problemBody is null
                    ? new StringContent(string.Empty)
                    : new StringContent(problemBody, System.Text.Encoding.UTF8, "application/problem+json"),
            });
    }

    private static void SetupFeatureStateEndpoint(
        Mock<HttpMessageHandler> handlerMock,
        string featureName,
        bool featureState,
        HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.Is<HttpRequestMessage>(req =>
                    req.Method == HttpMethod.Get &&
                    req.RequestUri != null &&
                    req.RequestUri.ToString() == $"{NodeAddress}applications/{AppName}/features/{featureName}/state/"
                ),
                ItExpr.IsAny<CancellationToken>()
            )
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = statusCode,
                Content = new StringContent(JsonSerializer.Serialize(featureState)),
            });
    }

    private static FeatureManager CreateFeatureManager(
        List<IFeatureStateModel> features,
        Mock<IHttpClientFactory> factoryMock,
        TimeSpan? requestTimeout = null,
        TimeSpan? circuitBreakDuration = null)
    {
        return new FeatureManager(
            AppName,
            EnvironmentName,
            new Uri(NodeAddress),
            features,
            factoryMock.Object,
            requestTimeout: requestTimeout,
            circuitBreakDuration: circuitBreakDuration);
    }

    #region Constructor Tests

    [Fact]
    public void Constructor_ThrowsArgumentNullException_WhenApplicationNameIsNull()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        Assert.Throws<ArgumentNullException>(() => new FeatureManager(
            null!,
            EnvironmentName,
            new Uri(NodeAddress),
            new List<IFeatureStateModel>(),
            factoryMock.Object));
    }

    [Fact]
    public void Constructor_ThrowsArgumentNullException_WhenEnvironmentNameIsNull()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        Assert.Throws<ArgumentNullException>(() => new FeatureManager(
            AppName,
            null!,
            new Uri(NodeAddress),
            new List<IFeatureStateModel>(),
            factoryMock.Object));
    }

    [Fact]
    public void Constructor_ThrowsArgumentNullException_WhenNodeAddressIsNull()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        Assert.Throws<ArgumentNullException>(() => new FeatureManager(
            AppName,
            EnvironmentName,
            null!,
            new List<IFeatureStateModel>(),
            factoryMock.Object));
    }

    [Fact]
    public void Constructor_ThrowsArgumentNullException_WhenFeaturesIsNull()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        Assert.Throws<ArgumentNullException>(() => new FeatureManager(
            AppName,
            EnvironmentName,
            new Uri(NodeAddress),
            null!,
            factoryMock.Object));
    }

    [Fact]
    public void Constructor_ThrowsArgumentNullException_WhenHttpClientFactoryIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => new FeatureManager(
            AppName,
            EnvironmentName,
            new Uri(NodeAddress),
            new List<IFeatureStateModel>(),
            null!));
    }

    [Fact]
    public void Constructor_ThrowsFeatureNameCollisionException_WhenDuplicateFeatureNames()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("DuplicateName", initialState: false),
            new FeatureStateModel("DuplicateName", initialState: true),
        };

        Assert.Throws<FeatureNameCollisionException>(() => new FeatureManager(
            AppName,
            EnvironmentName,
            new Uri(NodeAddress),
            features,
            factoryMock.Object));
    }

    [Fact]
    public void Constructor_Succeeds_WithValidParameters()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("Feature1"),
            new FeatureStateModel("Feature2"),
        };

        var manager = new FeatureManager(
            AppName,
            EnvironmentName,
            new Uri(NodeAddress),
            features,
            factoryMock.Object);

        Assert.NotNull(manager);
    }

    [Fact]
    public void Constructor_Succeeds_WithEmptyFeatureList()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var manager = new FeatureManager(
            AppName,
            EnvironmentName,
            new Uri(NodeAddress),
            new List<IFeatureStateModel>(),
            factoryMock.Object);

        Assert.NotNull(manager);
    }

    #endregion

    #region IsFeatureEnabledAsync Tests

    [Fact]
    public async Task IsFeatureEnabledAsync_ThrowsFeatureNotRegisteredException_WhenFeatureNotRegistered()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var manager = CreateFeatureManager(new List<IFeatureStateModel>(), factoryMock);
        await manager.RegisterFeaturesOnNodeAsync();

        await Assert.ThrowsAsync<FeatureNotRegisteredException>(
            () => manager.IsFeatureEnabledAsync("nonExistentFeature"));
    }

    [Fact]
    public async Task IsFeatureEnabledAsync_ReturnsCachedFalseState_WhenNodeUnreachable()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("TestFlag", initialState: false),
        };
        var manager = CreateFeatureManager(features, factoryMock);
        await manager.RegisterFeaturesOnNodeAsync();

        var result = await manager.IsFeatureEnabledAsync("TestFlag");

        Assert.False(result);
    }

    [Fact]
    public async Task IsFeatureEnabledAsync_ReturnsCachedTrueState_WhenNodeUnreachable()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("TestFlag", initialState: true),
        };
        var manager = CreateFeatureManager(features, factoryMock);
        await manager.RegisterFeaturesOnNodeAsync();

        var result = await manager.IsFeatureEnabledAsync("TestFlag");

        Assert.True(result);
    }

    [Fact]
    public async Task IsFeatureEnabledAsync_ReturnsNodeState_WhenNodeReturnsTrue()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        SetupFeatureStateEndpoint(handlerMock, "TestFlag", featureState: true);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("TestFlag", initialState: false),
        };
        var manager = CreateFeatureManager(features, factoryMock);
        await manager.RegisterFeaturesOnNodeAsync();

        var result = await manager.IsFeatureEnabledAsync("TestFlag");

        Assert.True(result);
    }

    [Fact]
    public async Task IsFeatureEnabledAsync_ReturnsNodeState_WhenNodeReturnsFalse()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        SetupFeatureStateEndpoint(handlerMock, "TestFlag", featureState: false);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("TestFlag", initialState: true),
        };
        var manager = CreateFeatureManager(features, factoryMock);
        await manager.RegisterFeaturesOnNodeAsync();

        var result = await manager.IsFeatureEnabledAsync("TestFlag");

        Assert.False(result);
    }

    [Fact]
    public async Task IsFeatureEnabledAsync_UpdatesLocalCache_WhenNodeReturnsValue()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        SetupFeatureStateEndpoint(handlerMock, "TestFlag", featureState: true);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var feature = new FeatureStateModel("TestFlag", initialState: false);
        var features = new List<IFeatureStateModel> { feature };
        var manager = CreateFeatureManager(features, factoryMock);
        await manager.RegisterFeaturesOnNodeAsync();

        Assert.False(feature.CurrentLocalState);

        await manager.IsFeatureEnabledAsync("TestFlag");

        Assert.True(feature.CurrentLocalState);
    }

    [Fact]
    public async Task IsFeatureEnabledAsync_FallsBackToCache_WhenNodeReturnsError()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        SetupFeatureStateEndpoint(handlerMock, "TestFlag", featureState: false, HttpStatusCode.InternalServerError);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("TestFlag", initialState: true),
        };
        var manager = CreateFeatureManager(features, factoryMock);
        await manager.RegisterFeaturesOnNodeAsync();

        var result = await manager.IsFeatureEnabledAsync("TestFlag");

        Assert.True(result);
    }

    [Fact]
    public async Task IsFeatureEnabledAsync_WithFeatureReference_ReturnsNodeState()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        SetupFeatureStateEndpoint(handlerMock, "TestFlag", featureState: true);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var testFlag = new FeatureStateModel("TestFlag", initialState: false);
        var features = new List<IFeatureStateModel> { testFlag };
        var manager = CreateFeatureManager(features, factoryMock);
        await manager.RegisterFeaturesOnNodeAsync();

        var result = await manager.IsFeatureEnabledAsync(testFlag);

        Assert.True(result);
    }

    [Fact]
    public async Task IsFeatureEnabledAsync_WithFeatureReference_ThrowsArgumentNullException_WhenFeatureIsNull()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var manager = CreateFeatureManager(new List<IFeatureStateModel>(), factoryMock);

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => manager.IsFeatureEnabledAsync((IFeatureStateModel)null!));
    }

    #endregion

    #region RegisterFeaturesOnNodeAsync Tests

    [Fact]
    public async Task RegisterFeaturesOnNodeAsync_Succeeds_WhenNodeReturnsCreated()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock, HttpStatusCode.Created);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("Feature1"),
        };
        var manager = CreateFeatureManager(features, factoryMock);

        await manager.RegisterFeaturesOnNodeAsync();

        handlerMock.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Method == HttpMethod.Post),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task RegisterFeaturesOnNodeAsync_ThrowsEnvironmentMismatchException_WhenNodeReturns422()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock, (HttpStatusCode)422);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var manager = CreateFeatureManager(new List<IFeatureStateModel>(), factoryMock);

        await Assert.ThrowsAsync<EnvironmentMismatchException>(
            () => manager.RegisterFeaturesOnNodeAsync());
    }

    [Fact]
    public async Task RegisterFeaturesOnNodeAsync_ThrowsRegistrationException_WhenNodeReturnsOtherError()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock, HttpStatusCode.BadRequest);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var manager = CreateFeatureManager(new List<IFeatureStateModel>(), factoryMock);

        var exception = await Assert.ThrowsAsync<RegistrationException>(
            () => manager.RegisterFeaturesOnNodeAsync());

        Assert.Equal((int)HttpStatusCode.BadRequest, exception.Code);
    }

    [Fact]
    public async Task RegisterFeaturesOnNodeAsync_422_ReportsTheEnvironmentsGivenByTheNode()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock, (HttpStatusCode)422,
            """{"title":"Environment mismatch","detail":"Node environment is 'uat', but request environment is 'production'.","status":422}""");
        var manager = CreateFeatureManager(new List<IFeatureStateModel>(), CreateMockHttpClientFactory(handlerMock));

        var exception = await Assert.ThrowsAsync<EnvironmentMismatchException>(() => manager.RegisterFeaturesOnNodeAsync());

        Assert.Equal("Node environment is 'uat', but request environment is 'production'.", exception.Message);
    }

    [Fact]
    public async Task RegisterFeaturesOnNodeAsync_400_ReportsTheReasonGivenByTheNode_NotAnEnvironmentMismatch()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock, HttpStatusCode.BadRequest,
            """{"title":"Invalid application name","detail":"The application name contains '/', which breaks the node's URLs; use letters, digits, '_', '-' and '.'. Nothing was registered.","status":400}""");
        var manager = CreateFeatureManager(new List<IFeatureStateModel>(), CreateMockHttpClientFactory(handlerMock));

        var exception = await Assert.ThrowsAsync<RegistrationException>(() => manager.RegisterFeaturesOnNodeAsync());

        Assert.Equal(400, exception.Code);
        Assert.StartsWith("The application name contains '/'", exception.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"status\":400}")]
    public async Task RegisterFeaturesOnNodeAsync_WithoutAProblemBody_FallsBackToTheStatusText(string body)
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock, HttpStatusCode.BadRequest, body);
        var manager = CreateFeatureManager(new List<IFeatureStateModel>(), CreateMockHttpClientFactory(handlerMock));

        var exception = await Assert.ThrowsAsync<RegistrationException>(() => manager.RegisterFeaturesOnNodeAsync());

        Assert.Equal("Error", exception.Message);
    }

    [Fact]
    public async Task ReadProblemDetail_RemovesControlCharacters_AndCutsLongText()
    {
        var detail = "Bad\nname " + new string('x', 600);
        using var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { detail })),
        };

        var text = await FeatureManager.ReadProblemDetailAsync(response);

        Assert.StartsWith("Bad name x", text);
        Assert.Equal(501, text!.Length);
        Assert.EndsWith("…", text);
    }

    [Fact]
    public async Task RegisterFeaturesOnNodeAsync_ThrowsRegistrationException_WhenNodeReturns500()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock, HttpStatusCode.InternalServerError);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var manager = CreateFeatureManager(new List<IFeatureStateModel>(), factoryMock);

        var exception = await Assert.ThrowsAsync<RegistrationException>(
            () => manager.RegisterFeaturesOnNodeAsync());

        Assert.Equal(500, exception.Code);
    }

    #endregion

    #region CancellationToken Tests

    [Fact]
    public async Task IsFeatureEnabledAsync_ThrowsOperationCanceledException_WhenCancelled()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("TestFlag", initialState: false),
        };
        var manager = CreateFeatureManager(features, factoryMock);
        await manager.RegisterFeaturesOnNodeAsync();

        var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => manager.IsFeatureEnabledAsync("TestFlag", cts.Token));
    }

    [Fact]
    public async Task RegisterFeaturesOnNodeAsync_ThrowsOperationCanceledException_WhenCancelled()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var manager = CreateFeatureManager(new List<IFeatureStateModel>(), factoryMock);

        var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => manager.RegisterFeaturesOnNodeAsync(cts.Token));
    }

    [Fact]
    public async Task IsFeatureEnabledAsync_WorksWithCancellationToken()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        SetupFeatureStateEndpoint(handlerMock, "TestFlag", featureState: true);

        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("TestFlag", initialState: false),
        };
        var manager = CreateFeatureManager(features, factoryMock);
        await manager.RegisterFeaturesOnNodeAsync();

        using var cts = new CancellationTokenSource();
        var result = await manager.IsFeatureEnabledAsync("TestFlag", cts.Token);

        Assert.True(result);
    }

    [Fact]
    public async Task RegisterFeaturesOnNodeAsync_WorksWithCancellationToken()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);

        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var manager = CreateFeatureManager(new List<IFeatureStateModel>(), factoryMock);

        using var cts = new CancellationTokenSource();
        await manager.RegisterFeaturesOnNodeAsync(cts.Token);

        handlerMock.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Method == HttpMethod.Post),
            ItExpr.IsAny<CancellationToken>());
    }

    #endregion

    #region Circuit Breaker Tests

    [Fact]
    public async Task IsFeatureEnabledAsync_OpensCircuit_AfterNodeUnreachable_AndSkipsSubsequentNodeCalls()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        SetupFeatureStateEndpoint(handlerMock, "TestFlag", featureState: true, HttpStatusCode.InternalServerError);
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("TestFlag", initialState: false),
        };
        var manager = CreateFeatureManager(features, factoryMock, circuitBreakDuration: TimeSpan.FromSeconds(30));
        await manager.RegisterFeaturesOnNodeAsync();

        var first = await manager.IsFeatureEnabledAsync("TestFlag");
        var second = await manager.IsFeatureEnabledAsync("TestFlag");

        Assert.False(first);
        Assert.False(second);

        handlerMock.Protected().Verify(
            "SendAsync",
            Times.Once(),
            ItExpr.Is<HttpRequestMessage>(req => req.Method == HttpMethod.Get),
            ItExpr.IsAny<CancellationToken>());
    }

    [Fact]
    public async Task IsFeatureEnabledAsync_ContactsNodeAgain_AfterCircuitBreakDurationElapses()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        handlerMock
            .Protected()
            .SetupSequence<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.Is<HttpRequestMessage>(req =>
                    req.Method == HttpMethod.Get &&
                    req.RequestUri != null &&
                    req.RequestUri.ToString() == $"{NodeAddress}applications/{AppName}/features/TestFlag/state/"
                ),
                ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync(new HttpResponseMessage { StatusCode = HttpStatusCode.InternalServerError })
            .ReturnsAsync(new HttpResponseMessage
            {
                StatusCode = HttpStatusCode.OK,
                Content = new StringContent(JsonSerializer.Serialize(true)),
            });
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("TestFlag", initialState: false),
        };
        var manager = CreateFeatureManager(features, factoryMock, circuitBreakDuration: TimeSpan.FromMilliseconds(20));
        await manager.RegisterFeaturesOnNodeAsync();

        var first = await manager.IsFeatureEnabledAsync("TestFlag");
        await Task.Delay(TimeSpan.FromMilliseconds(60));
        var second = await manager.IsFeatureEnabledAsync("TestFlag");

        Assert.False(first);
        Assert.True(second);

        handlerMock.Protected().Verify(
            "SendAsync",
            Times.Exactly(2),
            ItExpr.Is<HttpRequestMessage>(req => req.Method == HttpMethod.Get),
            ItExpr.IsAny<CancellationToken>());
    }

    #endregion

    #region Request Timeout Tests

    [Fact]
    public async Task IsFeatureEnabledAsync_FallsBackToCache_WhenNodeResponseExceedsRequestTimeout()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        SetupRegistrationEndpoint(handlerMock);
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>(
                "SendAsync",
                ItExpr.Is<HttpRequestMessage>(req =>
                    req.Method == HttpMethod.Get &&
                    req.RequestUri != null &&
                    req.RequestUri.ToString() == $"{NodeAddress}applications/{AppName}/features/TestFlag/state/"
                ),
                ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage _, CancellationToken ct) =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
                return new HttpResponseMessage
                {
                    StatusCode = HttpStatusCode.OK,
                    Content = new StringContent(JsonSerializer.Serialize(true)),
                };
            });
        var factoryMock = CreateMockHttpClientFactory(handlerMock);

        var features = new List<IFeatureStateModel>
        {
            new FeatureStateModel("TestFlag", initialState: false),
        };
        var manager = CreateFeatureManager(features, factoryMock, requestTimeout: TimeSpan.FromMilliseconds(50));
        await manager.RegisterFeaturesOnNodeAsync();

        var result = await manager.IsFeatureEnabledAsync("TestFlag");

        Assert.False(result);
    }

    #endregion
}
