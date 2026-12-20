using System.Net;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Wookashi.FeatureSwitcher.Client.Abstraction.Models;

namespace Wookashi.FeatureSwitcher.Client.Implementation.Tests;

public class NameRulesTests
{
    private const string NodeAddress = "http://localhost:5000/";

    // Legacy names: the obsolete members are the subject of these tests.
#pragma warning disable CS0618

    [Theory]
    [InlineData("NewCheckout")]
    [InlineData("billing.retry-v2_beta")]
    [InlineData("A")]
    public void FeatureName_InFormat_IsAllowed(string name)
    {
        Assert.Equal(name, new FeatureStateModel(name).Name);
    }

    [Fact]
    public void FeatureName_UpToRecommendedMaxLength_IsAllowed()
    {
        var name = "F" + new string('x', NameLimits.RecommendedMaxLength - 1);

        Assert.Equal(NameLimits.RecommendedMaxLength, new FeatureStateModel(name).Name.Length);
    }

    [Theory]
    [InlineData("Feature with spaces", "contains ' '")]
    [InlineData("Zażółć", "contains 'ż'")]
    [InlineData("Feature:123", "contains ':'")]
    [InlineData("1Feature", "does not start with a letter")]
    [InlineData("_Feature", "does not start with a letter")]
    public void FeatureName_OutsideFormat_ThrowsAndPointsToLegacyName(string name, string problem)
    {
        var ex = Assert.Throws<ArgumentException>(() => new FeatureStateModel(name));

        Assert.Contains(problem, ex.Message);
        Assert.Contains("FeatureStateModel.WithLegacyName", ex.Message);
        Assert.Equal("name", ex.ParamName);
    }

    [Fact]
    public void FeatureName_OverRecommendedMaxLength_ThrowsAndPointsToLegacyName()
    {
        var name = "F" + new string('x', NameLimits.RecommendedMaxLength);

        var ex = Assert.Throws<ArgumentException>(() => new FeatureStateModel(name));

        Assert.Contains($"{name.Length} characters", ex.Message);
        Assert.Contains($"at most {NameLimits.RecommendedMaxLength} characters", ex.Message);
        Assert.Contains("FeatureStateModel.WithLegacyName", ex.Message);
    }

    [Theory]
    [InlineData("Feature with spaces")]
    [InlineData("Zażółć")]
    [InlineData("Feature:123")]
    public void LegacyFeatureName_OutsideFormat_IsAllowed(string name)
    {
        var feature = FeatureStateModel.WithLegacyName(name, initialState: true);

        Assert.Equal(name, feature.Name);
        Assert.True(feature.InitialState);
        Assert.True(feature.CurrentLocalState);
    }

    [Fact]
    public void LegacyFeatureName_UpToMaxLength_IsAllowed()
    {
        var name = "F" + new string('x', NameLimits.MaxLength - 1);

        Assert.Equal(NameLimits.MaxLength, FeatureStateModel.WithLegacyName(name).Name.Length);
    }

    [Fact]
    public void FeatureName_OverMaxLength_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => new FeatureStateModel(new string('x', NameLimits.MaxLength + 1)));

        Assert.Contains($"the limit is {NameLimits.MaxLength}", ex.Message);
    }

    [Fact]
    public void LegacyFeatureName_OverMaxLength_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => FeatureStateModel.WithLegacyName(new string('x', NameLimits.MaxLength + 1)));

        Assert.Contains($"the limit is {NameLimits.MaxLength}", ex.Message);
    }

    [Theory]
    [InlineData("A/B")]
    [InlineData("A%B")]
    [InlineData("A\tB")]
    [InlineData(" Leading")]
    [InlineData("")]
    public void LegacyFeatureName_BreakingUrls_Throws(string name)
    {
        Assert.Throws<ArgumentException>(() => FeatureStateModel.WithLegacyName(name));
    }

    [Fact]
    public void LegacyFeatureName_IsAcceptedByFeatureManager()
    {
        var manager = CreateManager("App", [FeatureStateModel.WithLegacyName("Zażółć gęślą jaźń")]);

        Assert.NotNull(manager);
    }

    [Fact]
    public void CustomFeatureType_OutsideFormat_ThrowsInFeatureManager()
    {
        var ex = Assert.Throws<ArgumentException>(() => CreateManager("App", [new CustomFeature("Feature with spaces")]));

        Assert.Contains("Custom IFeatureStateModel implementations must follow the format", ex.Message);
        Assert.Equal("features", ex.ParamName);
    }

    [Theory]
    [InlineData("Application With Spaces")]
    [InlineData("Sklep_internetowy_dla_klientów")]
    public void ApplicationName_OutsideFormat_ThrowsInFeatureManager(string applicationName)
    {
        var ex = Assert.Throws<ArgumentException>(() => CreateManager(applicationName, [new FeatureStateModel("Flag")]));

        Assert.Contains("AllowLegacyApplicationName", ex.Message);
        Assert.Contains("FeatureManager.CreateWithLegacyApplicationName", ex.Message);
        Assert.Equal("applicationName", ex.ParamName);
    }

    [Fact]
    public void ApplicationName_OverRecommendedMaxLength_ThrowsInFeatureManager()
    {
        var applicationName = "A" + new string('x', NameLimits.RecommendedMaxLength);

        var ex = Assert.Throws<ArgumentException>(() => CreateManager(applicationName, [new FeatureStateModel("Flag")]));

        Assert.Contains($"{applicationName.Length} characters", ex.Message);
    }

    [Fact]
    public void LegacyApplicationName_IsAcceptedByCreateWithLegacyApplicationName()
    {
        var manager = FeatureManager.CreateWithLegacyApplicationName(
            "Application With Spaces", "TestEnv", new Uri(NodeAddress), [new FeatureStateModel("Flag")], CreateFactory());

        Assert.NotNull(manager);
    }

    [Theory]
    [InlineData("App/Name")]
    [InlineData(" App")]
    public void LegacyApplicationName_BreakingUrls_StillThrows(string applicationName)
    {
        Assert.Throws<ArgumentException>(() => FeatureManager.CreateWithLegacyApplicationName(
            applicationName, "TestEnv", new Uri(NodeAddress), [new FeatureStateModel("Flag")], CreateFactory()));
    }

    [Theory]
    [InlineData("A/B")]
    [InlineData("A\\B")]
    [InlineData("A?B")]
    [InlineData("A#B")]
    [InlineData("A%B")]
    [InlineData("A\tB")]
    [InlineData(" Leading")]
    [InlineData("Trailing ")]
    public void FeatureName_BreakingUrls_Throws(string name)
    {
        Assert.Throws<ArgumentException>(() => new FeatureStateModel(name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("App/Name")]
    [InlineData(" App")]
    public void ApplicationName_BreakingUrls_ThrowsInFeatureManager(string applicationName)
    {
        Assert.Throws<ArgumentException>(() => CreateManager(applicationName, [new FeatureStateModel("Flag")]));
    }

    [Fact]
    public void CustomFeatureType_WithInvalidName_ThrowsInFeatureManager()
    {
        Assert.Throws<ArgumentException>(() => CreateManager("App", [new CustomFeature("A?B")]));
    }

    [Fact]
    public void RecommendedNames_LogNoWarning()
    {
        var logger = new Mock<ILogger<FeatureManager>>();

        CreateManager("App", [new FeatureStateModel("NewCheckout"), new FeatureStateModel("billing.retry-v2")], logger: logger);

        logger.VerifyLog(LogLevel.Warning, Times.Never());
    }

    [Fact]
    public void LegacyNames_LogOneWarningListingThem()
    {
        var logger = new Mock<ILogger<FeatureManager>>();
        var longName = "F" + new string('x', NameLimits.RecommendedMaxLength);

        FeatureManager.CreateWithLegacyApplicationName(
            "Application With Spaces",
            "TestEnv",
            new Uri(NodeAddress),
            [
                FeatureStateModel.WithLegacyName(longName),
                FeatureStateModel.WithLegacyName("Zażółć"),
                FeatureStateModel.WithLegacyName("FineLegacy"),
                new FeatureStateModel("Fine"),
            ],
            CreateFactory(),
            logger.Object);

        var message = logger.VerifyLog(LogLevel.Warning, Times.Once());
        Assert.Contains("3 name(s)", message);
        Assert.Contains("application 'Application With Spaces' (contains ' ')", message);
        Assert.Contains($"feature '{longName}' ({longName.Length} characters)", message);
        Assert.Contains("feature 'Zażółć' (contains 'ż')", message);
        Assert.DoesNotContain("'Fine'", message);
        Assert.DoesNotContain("'FineLegacy'", message);
    }

    [Fact]
    public async Task FeatureStateRequest_EscapesNames()
    {
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        Uri? requested = null;
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Callback((HttpRequestMessage request, CancellationToken _) => requested = request.RequestUri)
            .ReturnsAsync(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("true") });

        var manager = FeatureManager.CreateWithLegacyApplicationName(
            "My App", "TestEnv", new Uri(NodeAddress), [FeatureStateModel.WithLegacyName("Feature:1 ż")], CreateFactory(handler));
        await manager.IsFeatureEnabledAsync("Feature:1 ż");

        Assert.Equal(
            "/applications/My%20App/features/Feature%3A1%20%C5%BC/state/",
            requested!.AbsolutePath);
    }


    [Fact]
    public void FeatureStateModel_IsSealed()
    {
        // Subclasses could otherwise bypass the name checks of the constructor and WithLegacyName.
        Assert.True(typeof(FeatureStateModel).IsSealed);
    }

    [Fact]
    public async Task CustomFeature_NameChangedAfterConstruction_RegistersAndReadsCheckedName()
    {
        var (handler, requests) = RecordingHandler();
        var feature = new MutableNameFeature("Checked");
        var manager = CreateManager("App", [feature], handler);

        feature.Name = "Changed name with spaces and / slash";
        await manager.RegisterFeaturesOnNodeAsync();
        await manager.IsFeatureEnabledAsync("Checked");

        Assert.Contains("\"Checked\"", requests[0].Body);
        Assert.DoesNotContain("Changed name", requests[0].Body);
        Assert.Equal("/applications/App/features/Checked/state/", requests[1].Path);
        await Assert.ThrowsAsync<Abstraction.Exceptions.FeatureNotRegisteredException>(
            () => manager.IsFeatureEnabledAsync("Changed name with spaces and / slash"));
    }

    [Fact]
    public async Task Feature_AddedToCallersListAfterConstruction_IsNotRegistered()
    {
        var (handler, requests) = RecordingHandler();
        var features = new List<IFeatureStateModel> { new FeatureStateModel("Checked") };
        var manager = CreateManager("App", features, handler);

        features.Add(new CustomFeature("Unchecked name with spaces"));
        await manager.RegisterFeaturesOnNodeAsync();

        Assert.Contains("\"Checked\"", requests[0].Body);
        Assert.DoesNotContain("Unchecked", requests[0].Body);
    }

#pragma warning restore CS0618

    private static FeatureManager CreateManager(
        string applicationName,
        List<IFeatureStateModel> features,
        Mock<HttpMessageHandler>? handler = null,
        Mock<ILogger<FeatureManager>>? logger = null) =>
        new(applicationName, "TestEnv", new Uri(NodeAddress), features, CreateFactory(handler), logger?.Object);

    private static IHttpClientFactory CreateFactory(Mock<HttpMessageHandler>? handler = null)
    {
        var factory = new Mock<IHttpClientFactory>();
        factory.Setup(f => f.CreateClient(It.IsAny<string>()))
            .Returns(new HttpClient((handler ?? new Mock<HttpMessageHandler>()).Object));
        return factory.Object;
    }

    private static (Mock<HttpMessageHandler> Handler, List<(string Path, string Body)> Requests) RecordingHandler()
    {
        var requests = new List<(string Path, string Body)>();
        var handler = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handler.Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage request, CancellationToken _) =>
            {
                var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync();
                requests.Add((request.RequestUri!.AbsolutePath, body));
                return request.Method == HttpMethod.Post
                    ? new HttpResponseMessage(HttpStatusCode.Created)
                    : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("true") };
            });
        return (handler, requests);
    }

    private sealed class MutableNameFeature(string name) : IFeatureStateModel
    {
        public string Name { get; set; } = name;
        public bool InitialState => false;
        public bool CurrentLocalState { get; set; }
    }

    private sealed class CustomFeature(string name) : IFeatureStateModel
    {
        public string Name { get; } = name;
        public bool InitialState => false;
        public bool CurrentLocalState { get; set; }
    }
}

internal static class LoggerMockExtensions
{
    /// <summary>
    /// Verifies the number of entries at <paramref name="level"/> and returns the last message.
    /// </summary>
    public static string VerifyLog<T>(this Mock<ILogger<T>> logger, LogLevel level, Times times)
    {
        logger.Verify(
            l => l.Log(level, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            times);

        var invocation = logger.Invocations.LastOrDefault(i => i.Method.Name == "Log" && i.Arguments[0] is LogLevel l && l == level);
        return invocation?.Arguments[2]?.ToString() ?? string.Empty;
    }
}
