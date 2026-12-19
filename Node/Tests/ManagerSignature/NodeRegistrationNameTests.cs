using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Wookashi.FeatureSwitcher.Node.Database.Tests.ManagerSignature;

/// <summary>Names that break the node's URLs are refused like the client does; long names are still accepted.</summary>
public sealed class NodeRegistrationNameTests : IDisposable
{
    private readonly FakeManager _manager = new();
    private readonly NodeAppFactory _factory;
    private readonly HttpClient _node;

    public NodeRegistrationNameTests()
    {
        _factory = new NodeAppFactory(_manager);
        _node = _factory.CreateClient();
    }

    private Task<HttpResponseMessage> Register(string appName, params string[] featureNames) =>
        _node.PostAsJsonAsync("/applications", new
        {
            AppName = appName,
            Environment = "Test",
            Features = featureNames.Select(n => new { FeatureName = n, InitialState = true }),
        });

    private async Task<HttpStatusCode> StateStatus(string app, string feature) =>
        (await _node.GetAsync($"/applications/{Uri.EscapeDataString(app)}/features/{Uri.EscapeDataString(feature)}/state/")).StatusCode;

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" Shop")]
    [InlineData("Shop ")]
    [InlineData("Shop/Web")]
    [InlineData("Shop\\Web")]
    [InlineData("Shop?x")]
    [InlineData("Shop#1")]
    [InlineData("100%")]
    [InlineData("Shop\u0007")]
    public async Task InvalidApplicationName_RefusesTheWholeRegistration(string appName)
    {
        var response = await Register(appName, "Valid");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("application name", problem.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" Flag")]
    [InlineData("Flag/1")]
    [InlineData("Flag%")]
    [InlineData("Flag\n")]
    public async Task InvalidFeatureName_SkipsOnlyThatFeature(string badFeature)
    {
        var response = await Register("Shop", "Good", badFeature);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var rejected = Assert.Single(body.GetProperty("rejectedFeatures").EnumerateArray());
        Assert.Equal(badFeature, rejected.GetProperty("featureName").GetString());
        Assert.Equal(HttpStatusCode.OK, await StateStatus("Shop", "Good"));
    }

    [Fact]
    public async Task ValidRegistration_HasNoBody_AsBefore()
    {
        var response = await Register("Shop", "Good", "Also.Good-1_x");

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task LongNames_AreStillAccepted()
    {
        var longName = new string('a', 120);

        var response = await Register(longName, longName);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await StateStatus(longName, longName));
    }

    public void Dispose()
    {
        _factory.DisposeAndDeleteDatabase();
        _manager.Dispose();
    }
}
