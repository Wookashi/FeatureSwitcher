using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Manager.Api.Services;

namespace Wookashi.FeatureSwitcher.Manager.Database.Tests.NodeAuth;

/// <summary>ADR 0011: the Manager lists features a node hides as no longer in their application's code.</summary>
public sealed class NotInCodeFeaturesTests
{
    [Fact]
    public async Task ReadsTheNodesList_WithASignedRequest()
    {
        using var host = new NodeAuthTestHost();
        var nodeId = AddNode(host);
        host.Handler.Enqueue(() => Respond(HttpStatusCode.OK,
            """[{"applicationName":"Shop","featureName":"ApplePay","state":true,"notInCodeSince":"2026-12-20T10:00:00Z","lastUsedAt":"2026-12-20T09:55:00Z","lastReadAt":null}]"""));

        using var scope = host.Provider.CreateScope();
        var features = await scope.ServiceProvider.GetRequiredService<NodeService>().GetNotInCodeFeaturesAsync(nodeId);

        var feature = Assert.Single(features!);
        Assert.Equal("Shop", feature.ApplicationName);
        Assert.Equal("ApplePay", feature.FeatureName);
        Assert.True(feature.State);
        Assert.Equal(new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc), feature.NotInCodeSince.ToUniversalTime());
        Assert.Null(feature.LastReadAt);
        var request = Assert.Single(host.Handler.Requests);
        Assert.Equal("/not-in-code/features", request.Uri.AbsolutePath);
        Assert.NotNull(request.Authorization);
    }

    [Fact]
    public async Task OlderNode_WithoutTheList_IsReportedAsNotSupported()
    {
        using var host = new NodeAuthTestHost();
        var nodeId = AddNode(host);
        host.Handler.Enqueue(() => Respond(HttpStatusCode.NotFound, ""));

        using var scope = host.Provider.CreateScope();
        var features = await scope.ServiceProvider.GetRequiredService<NodeService>().GetNotInCodeFeaturesAsync(nodeId);

        Assert.Null(features);
    }

    [Fact]
    public async Task NodeError_IsNotMistakenForAnOlderNode()
    {
        using var host = new NodeAuthTestHost();
        var nodeId = AddNode(host);
        host.Handler.Enqueue(() => Respond(HttpStatusCode.InternalServerError, ""));

        using var scope = host.Provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<NodeService>();

        await Assert.ThrowsAsync<HttpRequestException>(() => service.GetNotInCodeFeaturesAsync(nodeId));
    }

    private static int AddNode(NodeAuthTestHost host)
    {
        using var scope = host.Provider.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<INodeRepository>();
        repository.CreateOrUpdateNode("node-dev", new Uri("http://node-dev:5216"));
        return repository.GetAllNodes().Single(n => n.Name == "node-dev").Id;
    }

    private static HttpResponseMessage Respond(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
}
