using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Moq;
using Moq.Protected;
using Wookashi.FeatureSwitcher.Client.Abstraction.Models;

namespace Wookashi.FeatureSwitcher.Client.Implementation.Tests;

public class FeatureDetailsTests
{
    private const string NodeAddress = "http://localhost:5000/";

    #region FeatureLink

    [Fact]
    public void FeatureLink_FromString_HasUrlAndNoTitle()
    {
        var link = new FeatureLink("https://jira.example.com/browse/SHOP-1423");

        Assert.Equal("https://jira.example.com/browse/SHOP-1423", link.Url.AbsoluteUri);
        Assert.Null(link.Title);
    }

    [Fact]
    public void FeatureLink_WithTitle_TrimsTitle()
    {
        var link = new FeatureLink("  Rollout plan ", "https://wiki.example.com/rollout");

        Assert.Equal("Rollout plan", link.Title);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void FeatureLink_EmptyTitle_MeansNoTitle(string? title)
    {
        Assert.Null(new FeatureLink(title, "https://wiki.example.com/rollout").Title);
    }

    [Fact]
    public void FeatureLink_ConvertsImplicitlyFromStringAndUri()
    {
        IReadOnlyList<FeatureLink> links =
        [
            "https://jira.example.com/browse/SHOP-1423",
            new Uri("https://grafana.example.com/d/checkout"),
            new("Rollout plan", "https://wiki.example.com/rollout"),
        ];

        Assert.Equal(
            ["https://jira.example.com/browse/SHOP-1423", "https://grafana.example.com/d/checkout", "https://wiki.example.com/rollout"],
            links.Select(l => l.Url.AbsoluteUri));
    }

    [Theory]
    [InlineData("jira.example.com/browse/SHOP-1")]
    [InlineData("/relative/path")]
    [InlineData("not a url")]
    [InlineData("htps://jira.example.com")]
    [InlineData("ftp://files.example.com/spec.pdf")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("mailto:team@example.com")]
    public void FeatureLink_RejectsNonHttpUrls(string url)
    {
        var ex = Assert.Throws<ArgumentException>(() => new FeatureLink(url));

        Assert.Contains("must be an absolute http or https URL", ex.Message);
    }

    [Fact]
    public void FeatureLink_RejectsRelativeUri()
    {
        Assert.Throws<ArgumentException>(() => new FeatureLink(new Uri("/docs", UriKind.Relative)));
    }

    [Fact]
    public void FeatureLink_RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => new FeatureLink((string)null!));
        Assert.Throws<ArgumentNullException>(() => new FeatureLink((Uri)null!));
    }

    [Fact]
    public void FeatureLink_RejectsCredentials_WithoutEchoingThem()
    {
        var ex = Assert.Throws<ArgumentException>(() => new FeatureLink("https://user:s3cret@wiki.example.com/page"));

        Assert.Contains("credentials", ex.Message);
        Assert.DoesNotContain("s3cret", ex.Message);
    }

    [Fact]
    public void FeatureLink_RejectsTooLongUrl()
    {
        var url = "https://example.com/" + new string('a', FeatureDetailsLimits.MaxUrlLength);

        var ex = Assert.Throws<ArgumentException>(() => new FeatureLink(url));

        Assert.Contains($"the limit is {FeatureDetailsLimits.MaxUrlLength}", ex.Message);
    }

    [Fact]
    public void FeatureLink_RejectsTooLongTitle()
    {
        var title = new string('t', FeatureDetailsLimits.MaxLinkTitleLength + 1);

        var ex = Assert.Throws<ArgumentException>(() => new FeatureLink(title, "https://example.com"));

        Assert.Contains($"the limit is {FeatureDetailsLimits.MaxLinkTitleLength}", ex.Message);
    }

    [Fact]
    public void FeatureLink_RejectsMultiLineTitle()
    {
        Assert.Throws<ArgumentException>(() => new FeatureLink("Rollout\nplan", "https://example.com"));
    }

    [Fact]
    public void FeatureLink_SwappedArguments_ExplainsTheOrder()
    {
        var ex = Assert.Throws<ArgumentException>(() => new FeatureLink("https://wiki.example.com/rollout", "Rollout plan"));

        Assert.Contains("the title goes first", ex.Message);
    }

    #endregion

    #region FeatureStateModel

    [Fact]
    public void FeatureStateModel_HasNoDetailsByDefault()
    {
        var model = new FeatureStateModel("NewCheckout");

        Assert.Null(model.Description);
        Assert.Empty(model.Links);
    }

    [Fact]
    public void Description_RawStringLiteral_IsKeptAsWritten()
    {
        var model = new FeatureStateModel("NewCheckout")
        {
            Description = """
                Replaces the legacy checkout.

                When OFF:
                - customers are redirected to /checkout/legacy
                """,
        };

        Assert.Equal(
            "Replaces the legacy checkout.\n\nWhen OFF:\n- customers are redirected to /checkout/legacy",
            model.Description);
    }

    [Fact]
    public void Description_IsNormalized()
    {
        var model = new FeatureStateModel("NewCheckout")
        {
            Description = "\r\n\r\n  First line   \r\nSecond line\t\r\n\r\n\r\n\r\nThird paragraph\n\n\n",
        };

        Assert.Equal("  First line\nSecond line\n\nThird paragraph", model.Description);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\r\n\n  \t\n")]
    public void Description_Blank_MeansNoDescription(string description)
    {
        Assert.Null(new FeatureStateModel("NewCheckout") { Description = description }.Description);
    }

    [Fact]
    public void Description_AtLimitAfterNormalization_IsAccepted()
    {
        var description = new string('d', FeatureDetailsLimits.MaxDescriptionLength) + "   \r\n\r\n";

        var model = new FeatureStateModel("NewCheckout") { Description = description };

        Assert.Equal(FeatureDetailsLimits.MaxDescriptionLength, model.Description!.Length);
    }

    [Fact]
    public void Description_TooLong_ThrowsWithFeatureNameAndLimit()
    {
        var description = new string('d', FeatureDetailsLimits.MaxDescriptionLength + 1);

        var ex = Assert.Throws<ArgumentException>(() => new FeatureStateModel("NewCheckout") { Description = description });

        Assert.Contains("Feature 'NewCheckout'", ex.Message);
        Assert.Contains($"the limit is {FeatureDetailsLimits.MaxDescriptionLength}", ex.Message);
    }

    [Fact]
    public void Description_ControlCharacter_Throws_ButTabIsAllowed()
    {
        Assert.Equal("a\tb", new FeatureStateModel("F") { Description = "a\tb" }.Description);

        var ex = Assert.Throws<ArgumentException>(() => new FeatureStateModel("F") { Description = "bell\u0007" });
        Assert.Contains("U+0007", ex.Message);
    }

    [Fact]
    public void Links_UpToLimit_AreAccepted()
    {
        var model = new FeatureStateModel("NewCheckout")
        {
            Links = Enumerable.Range(1, FeatureDetailsLimits.MaxLinks)
                .Select(i => new FeatureLink($"https://example.com/{i}"))
                .ToList(),
        };

        Assert.Equal(FeatureDetailsLimits.MaxLinks, model.Links.Count);
    }

    [Fact]
    public void Links_OverLimit_ThrowWithFeatureName()
    {
        var links = Enumerable.Range(1, FeatureDetailsLimits.MaxLinks + 1)
            .Select(i => new FeatureLink($"https://example.com/{i}"))
            .ToList();

        var ex = Assert.Throws<ArgumentException>(() => new FeatureStateModel("NewCheckout") { Links = links });

        Assert.Contains("Feature 'NewCheckout'", ex.Message);
        Assert.Contains($"the limit is {FeatureDetailsLimits.MaxLinks}", ex.Message);
    }

    [Fact]
    public void Links_Duplicate_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => new FeatureStateModel("NewCheckout")
        {
            Links = ["https://example.com/a", new("Same page", "https://example.com/a")],
        });

        Assert.Contains("more than once", ex.Message);
    }

    [Fact]
    public void Links_NullEntry_Throws()
    {
        Assert.Throws<ArgumentException>(() => new FeatureStateModel("NewCheckout") { Links = [null!] });
    }

    [Fact]
    public void Links_Null_ClearsLinks()
    {
        var model = new FeatureStateModel("NewCheckout") { Links = ["https://example.com/a"] };

        model.Links = null!;

        Assert.Empty(model.Links);
    }

    [Fact]
    public void Links_AreCopied()
    {
        var source = new List<FeatureLink> { "https://example.com/a" };
        var model = new FeatureStateModel("NewCheckout") { Links = source };

        source.Add("https://example.com/b");

        Assert.Single(model.Links);
    }

    #endregion

    #region FeatureManager

    [Fact]
    public void FeatureManager_RejectsInvalidCustomDetails()
    {
        var feature = new CustomFeature("Custom", new string('d', FeatureDetailsLimits.MaxDescriptionLength + 1), []);

        var ex = Assert.Throws<ArgumentException>(() => CreateFeatureManager([feature], new Mock<HttpMessageHandler>()));

        Assert.Contains("Feature 'Custom'", ex.Message);
    }

    [Fact]
    public async Task Registration_SendsNormalizedDetails_AndOmitsMissingOnes()
    {
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        string? body = null;
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage request, CancellationToken _) =>
            {
                body = await request.Content!.ReadAsStringAsync();
                return new HttpResponseMessage(HttpStatusCode.Created);
            });

        var manager = CreateFeatureManager(
        [
            new FeatureStateModel("Plain", initialState: true),
            new FeatureStateModel("Described")
            {
                Description = "Line one\r\n\r\n\r\nLine two  ",
                Links = ["https://jira.example.com/browse/SHOP-1", new("Runbook", "https://wiki.example.com/runbook")],
            },
            new CustomFeature("Custom", "  Custom description  ", []),
        ], handlerMock);

        await manager.RegisterFeaturesOnNodeAsync();

        using var json = JsonDocument.Parse(body!);
        var features = json.RootElement.GetProperty("Features").EnumerateArray().ToList();

        Assert.False(features[0].TryGetProperty("Description", out _));
        Assert.False(features[0].TryGetProperty("Links", out _));

        Assert.Equal("Line one\n\nLine two", features[1].GetProperty("Description").GetString());
        var links = features[1].GetProperty("Links").EnumerateArray().ToList();
        Assert.Equal("https://jira.example.com/browse/SHOP-1", links[0].GetProperty("Url").GetString());
        Assert.False(links[0].TryGetProperty("Title", out _));
        Assert.Equal("Runbook", links[1].GetProperty("Title").GetString());

        Assert.Equal("  Custom description", features[2].GetProperty("Description").GetString());
        Assert.False(features[2].TryGetProperty("Links", out _));
    }

    [Fact]
    public async Task Registration_SendsDetailsCheckedAtConstruction_WhenCustomDetailsChangeLater()
    {
        var (handlerMock, bodies) = RecordingHandler();
        var links = new List<FeatureLink> { "https://wiki.example.com/runbook" };
        var feature = new MutableCustomFeature("Custom") { Description = "Checked description", Links = links };
        var manager = CreateFeatureManager([feature], handlerMock);

        feature.Description = new string('d', FeatureDetailsLimits.MaxDescriptionLength + 1);
        links.Add("https://unchecked.example.com/");
        feature.Links = Enumerable.Range(0, FeatureDetailsLimits.MaxLinks + 1)
            .Select(i => (FeatureLink)$"https://unchecked.example.com/{i}")
            .ToList();
        await manager.RegisterFeaturesOnNodeAsync();

        using var json = JsonDocument.Parse(bodies.Single());
        var sent = json.RootElement.GetProperty("Features")[0];
        Assert.Equal("Checked description", sent.GetProperty("Description").GetString());
        var sentLinks = sent.GetProperty("Links").EnumerateArray().ToList();
        Assert.Single(sentLinks);
        Assert.Equal("https://wiki.example.com/runbook", sentLinks[0].GetProperty("Url").GetString());
    }

    [Fact]
    public async Task Registration_SendsDetailsFromConstruction_WhenFeatureStateModelChangesLater()
    {
        var (handlerMock, bodies) = RecordingHandler();
        var feature = new FeatureStateModel("Described") { Description = "Original", Links = ["https://a.example.com/"] };
        var manager = CreateFeatureManager([feature], handlerMock);

        feature.Description = "Changed after the manager was created";
        feature.Links = ["https://b.example.com/"];
        await manager.RegisterFeaturesOnNodeAsync();

        using var json = JsonDocument.Parse(bodies.Single());
        var sent = json.RootElement.GetProperty("Features")[0];
        Assert.Equal("Original", sent.GetProperty("Description").GetString());
        Assert.Equal("https://a.example.com/", sent.GetProperty("Links")[0].GetProperty("Url").GetString());
    }

    [Fact]
    public async Task Registration_SendsInitialStateFromConstruction_WhenCustomInitialStateChangesLater()
    {
        var (handlerMock, bodies) = RecordingHandler();
        var feature = new MutableCustomFeature("Custom") { InitialState = false };
        var manager = CreateFeatureManager([feature], handlerMock);

        feature.InitialState = true;
        await manager.RegisterFeaturesOnNodeAsync();
        await manager.RegisterFeaturesOnNodeAsync();

        Assert.Equal(2, bodies.Count);
        foreach (var body in bodies)
        {
            using var json = JsonDocument.Parse(body);
            Assert.False(json.RootElement.GetProperty("Features")[0].GetProperty("InitialState").GetBoolean());
        }
    }

    #region Description in the constructor

    [Fact]
    public void Constructor_SetsTheDescription()
    {
        var feature = new FeatureStateModel("NewCheckout", initialState: true, description: "Single-page checkout.");

        Assert.Equal("Single-page checkout.", feature.Description);
        Assert.True(feature.InitialState);
    }

    [Fact]
    public void Constructor_WithoutDescription_HasNone()
    {
        Assert.Null(new FeatureStateModel("NewCheckout").Description);
    }

    [Fact]
    public void Constructor_DescriptionOverTheLimit_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => new FeatureStateModel(
            "NewCheckout", description: new string('x', FeatureDetailsLimits.MaxDescriptionLength + 1)));

        Assert.Contains("Feature 'NewCheckout': description", ex.Message);
    }

    [Fact]
    public void Constructor_SetsTheLinks()
    {
        var feature = new FeatureStateModel("NewCheckout",
            description: """
                Single-page checkout.

                When OFF:
                - customers get the multi-step flow
                """,
            links: ["https://jira.example.com/browse/SHOP-1423", new("Runbook", "https://wiki.example.com/runbook")]);

        Assert.Equal("Single-page checkout.\n\nWhen OFF:\n- customers get the multi-step flow", feature.Description);
        Assert.Equal(["https://jira.example.com/browse/SHOP-1423", "https://wiki.example.com/runbook"], feature.Links.Select(l => l.Url.AbsoluteUri));
        Assert.Equal("Runbook", feature.Links[1].Title);
    }

    [Fact]
    public void Constructor_WithoutLinks_HasNone()
    {
        Assert.Empty(new FeatureStateModel("NewCheckout").Links);
    }

    [Fact]
    public void Constructor_TheSameLinkTwice_Throws()
    {
        Assert.Throws<ArgumentException>(() => new FeatureStateModel(
            "NewCheckout", links: ["https://jira.example.com/browse/SHOP-1", "https://jira.example.com/browse/SHOP-1"]));
    }

    [Fact]
    public void WithLegacyName_SetsTheDescription()
    {
#pragma warning disable CS0618 // the legacy-name exception is what is tested
        var feature = FeatureStateModel.WithLegacyName("Old payment module", description: "Payments for business customers.");
#pragma warning restore CS0618

        Assert.Equal("Payments for business customers.", feature.Description);
    }

    [Fact]
    public void ObjectInitializer_StillOverridesTheDescription()
    {
        var feature = new FeatureStateModel("NewCheckout", description: "From the constructor.") { Description = "From the initializer." };

        Assert.Equal("From the initializer.", feature.Description);
    }

    [Fact]
    public void FeatureName_OutsideTheFormat_ShowsHowToUseTheDescription()
    {
        var ex = Assert.Throws<ArgumentException>(() => new FeatureStateModel("New checkout for business customers"));

        Assert.Contains("description: ", ex.Message);
    }

    #endregion

    #region Startup log of features without a description

    [Fact]
    public void FeaturesWithoutDescription_AreLoggedOnceAtStartup()
    {
        var logger = new Mock<ILogger<FeatureManager>>();

        CreateFeatureManager(
            [
                new FeatureStateModel("Described", description: "Has one."),
                new FeatureStateModel("Undescribed"),
                new FeatureStateModel("Blank", description: "   "),
                new CustomFeature("CustomUndescribed", null, []),
                new NoDetailsFeature("NoDetails"),
            ],
            RecordingHandler().Handler,
            logger.Object);

        var messages = InformationMessages(logger).Where(m => m.Contains("have no description")).ToList();
        var message = Assert.Single(messages);
        Assert.Contains("4 feature(s) have no description: Undescribed, Blank, CustomUndescribed, NoDetails", message);
        Assert.DoesNotContain("Described,", message);
        // Tells developers what a description can hold and how to add links.
        Assert.Contains("description: ", message);
        Assert.Contains("bullet list", message);
        Assert.Contains($"up to {FeatureDetailsLimits.MaxDescriptionLength} characters", message);
        Assert.Contains("links: [", message);
    }

    [Fact]
    public void AllFeaturesDescribed_NothingIsLogged()
    {
        var logger = new Mock<ILogger<FeatureManager>>();

        CreateFeatureManager([new FeatureStateModel("Described", description: "Has one.")], RecordingHandler().Handler, logger.Object);

        Assert.DoesNotContain(InformationMessages(logger), m => m.Contains("have no description"));
    }

    private static IEnumerable<string> InformationMessages(Mock<ILogger<FeatureManager>> logger) =>
        logger.Invocations
            .Where(i => i.Method.Name == "Log" && i.Arguments[0] is LogLevel.Information)
            .Select(i => i.Arguments[2]?.ToString() ?? string.Empty);

    private sealed class NoDetailsFeature(string name) : IFeatureStateModel
    {
        public string Name { get; } = name;
        public bool InitialState => false;
        public bool CurrentLocalState { get; set; }
    }

    #endregion

    private static (Mock<HttpMessageHandler> Handler, List<string> Bodies) RecordingHandler()
    {
        var bodies = new List<string>();
        var handlerMock = new Mock<HttpMessageHandler>(MockBehavior.Strict);
        handlerMock
            .Protected()
            .Setup<Task<HttpResponseMessage>>("SendAsync", ItExpr.IsAny<HttpRequestMessage>(), ItExpr.IsAny<CancellationToken>())
            .Returns(async (HttpRequestMessage request, CancellationToken _) =>
            {
                bodies.Add(await request.Content!.ReadAsStringAsync());
                return new HttpResponseMessage(HttpStatusCode.Created);
            });
        return (handlerMock, bodies);
    }

    // A user-defined feature type whose initial state and details can change after the feature manager was created.
    private sealed class MutableCustomFeature(string name) : IFeatureStateModel, IFeatureDetails
    {
        public string Name { get; } = name;
        public bool InitialState { get; set; }
        public bool CurrentLocalState { get; set; }
        public string? Description { get; set; }
        public IReadOnlyList<FeatureLink> Links { get; set; } = [];
    }

    private static FeatureManager CreateFeatureManager(
        List<IFeatureStateModel> features, Mock<HttpMessageHandler> handlerMock, ILogger<FeatureManager>? logger = null)
    {
        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(new HttpClient(handlerMock.Object));
        return new FeatureManager("TestApp", "TestEnv", new Uri(NodeAddress), features, factoryMock.Object, logger);
    }

    // A user-defined feature type that bypasses FeatureStateModel's setters.
    private sealed class CustomFeature(string name, string? description, IReadOnlyList<FeatureLink> links)
        : IFeatureStateModel, IFeatureDetails
    {
        public string Name { get; } = name;
        public bool InitialState => false;
        public bool CurrentLocalState { get; set; }
        public string? Description { get; } = description;
        public IReadOnlyList<FeatureLink> Links { get; } = links;
    }

    #endregion
}
