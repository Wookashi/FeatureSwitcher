using Wookashi.FeatureSwitcher.Client.Abstraction;

namespace Wookashi.FeatureSwitcher.Client.Implementation.Tests;

public class FeatureSwitcherBasicClientConfigurationTests
{
    [Fact]
    public void Constructor_SetsApplicationNameCorrectly()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: new Uri("http://localhost:8081/"));

        Assert.Equal("MyApp", config.ApplicationName);
    }

    [Fact]
    public void Constructor_SetsEnvironmentNameCorrectly()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: new Uri("http://localhost:8081/"));

        Assert.Equal("Production", config.EnvironmentName);
    }

    [Fact]
    public void Constructor_SetsNodeAddressCorrectly()
    {
        var expectedUri = new Uri("http://localhost:8081/");

        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: expectedUri);

        Assert.Equal(expectedUri, config.NodeAddress);
    }

    [Fact]
    public void Constructor_ThrowsArgumentNullException_WhenNodeAddressIsNull()
    {
        Assert.Throws<ArgumentNullException>(() => new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: null));
    }

    [Fact]
    public void Constructor_AcceptsNullApplicationName()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: null!,
            environmentName: "Production",
            nodeAddress: new Uri("http://localhost:8081/"));

        Assert.Null(config.ApplicationName);
    }

    [Fact]
    public void Constructor_AcceptsNullEnvironmentName()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: null!,
            nodeAddress: new Uri("http://localhost:8081/"));

        Assert.Null(config.EnvironmentName);
    }

    [Fact]
    public void Constructor_AcceptsEmptyApplicationName()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "",
            environmentName: "Production",
            nodeAddress: new Uri("http://localhost:8081/"));

        Assert.Equal("", config.ApplicationName);
    }

    [Fact]
    public void Constructor_AcceptsEmptyEnvironmentName()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "",
            nodeAddress: new Uri("http://localhost:8081/"));

        Assert.Equal("", config.EnvironmentName);
    }

    [Fact]
    public void ImplementsIFeatureSwitcherBasicClientConfiguration()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: new Uri("http://localhost:8081/"));

        Assert.IsAssignableFrom<IFeatureSwitcherBasicClientConfiguration>(config);
    }

    [Fact]
    public void Constructor_AcceptsHttpsUri()
    {
        var expectedUri = new Uri("https://node.example.com:443/");

        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: expectedUri);

        Assert.Equal(expectedUri, config.NodeAddress);
    }

    [Fact]
    public void Constructor_AcceptsUriWithPath()
    {
        var expectedUri = new Uri("http://localhost:8081/api/v1/");

        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: expectedUri);

        Assert.Equal(expectedUri, config.NodeAddress);
    }

    [Fact]
    public void Constructor_DefaultsAllowStartWithoutNodeToFalse()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: new Uri("http://localhost:8081/"));

        Assert.False(config.AllowStartWithoutNode);
    }

    [Fact]
    public void Constructor_SetsAllowStartWithoutNodeWhenProvided()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: new Uri("http://localhost:8081/"),
            allowStartWithoutNode: true);

        Assert.True(config.AllowStartWithoutNode);
    }

    [Fact]
    public void Constructor_DefaultsRequestTimeoutToThreeSeconds()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: new Uri("http://localhost:8081/"));

        Assert.Equal(TimeSpan.FromSeconds(3), config.RequestTimeout);
    }

    [Fact]
    public void Constructor_SetsRequestTimeoutWhenProvided()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: new Uri("http://localhost:8081/"),
            requestTimeout: TimeSpan.FromSeconds(1));

        Assert.Equal(TimeSpan.FromSeconds(1), config.RequestTimeout);
    }

    [Fact]
    public void Constructor_DefaultsCircuitBreakDurationToThirtySeconds()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: new Uri("http://localhost:8081/"));

        Assert.Equal(TimeSpan.FromSeconds(30), config.CircuitBreakDuration);
    }

    [Fact]
    public void Constructor_SetsCircuitBreakDurationWhenProvided()
    {
        var config = new FeatureSwitcherBasicClientConfiguration(
            applicationName: "MyApp",
            environmentName: "Production",
            nodeAddress: new Uri("http://localhost:8081/"),
            circuitBreakDuration: TimeSpan.FromSeconds(60));

        Assert.Equal(TimeSpan.FromSeconds(60), config.CircuitBreakDuration);
    }

    [Fact]
    public void Constructor_DefaultsAllowLegacyApplicationNameToFalse()
    {
        var config = new FeatureSwitcherBasicClientConfiguration("App", "Env", new Uri("http://localhost/"));

#pragma warning disable CS0618 // the obsolete option is the subject of this test
        Assert.False(config.AllowLegacyApplicationName);
#pragma warning restore CS0618
    }
}
