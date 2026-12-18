using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Manager.Api.Controllers;
using Wookashi.FeatureSwitcher.Manager.Api.Services.NodeAuth;

namespace Wookashi.FeatureSwitcher.Manager.Database.Tests.NodeAuth;

public sealed class NodeSigningKeyServiceTests
{
    [Fact]
    public void RotateIfDue_OnEmptyDatabase_CreatesActiveKeyAndAuditsIt()
    {
        using var host = new NodeAuthTestHost();
        var service = host.Get<NodeSigningKeyService>();

        service.RotateIfDue();

        var published = Assert.Single(service.GetPublishedKeys());
        Assert.Equal(published.Kid, service.GetActiveKey().Kid);
        using var scope = host.Provider.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditLogRepository>()
            .GetRecentEntries(10, 0, "NodeSigningKeyCreated");
        var entry = Assert.Single(audit);
        Assert.Equal(NodeSigningKeyService.AuditUser, entry.Username);
        Assert.Contains(published.Kid, entry.Details);
    }

    [Fact]
    public void GetActiveKey_WithoutStartupCheck_CreatesKeyOnDemand()
    {
        using var host = new NodeAuthTestHost();

        var key = host.Get<NodeSigningKeyService>().GetActiveKey();

        Assert.False(string.IsNullOrEmpty(key.Kid));
        Assert.NotEmpty(key.PrivateKeyPkcs8);
    }

    [Fact]
    public void ActiveKey_SurvivesManagerRestart()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"fs_manager_nodeauth_{Guid.NewGuid():N}.db");
        try
        {
            string kidBeforeRestart;
            using (var first = new NodeAuthTestHost(useSqlite: true, dbPath: dbPath))
            {
                kidBeforeRestart = first.Get<NodeSigningKeyService>().GetActiveKey().Kid;
            }

            using var second = new NodeAuthTestHost(useSqlite: true, dbPath: dbPath);
            var service = second.Get<NodeSigningKeyService>();
            service.RotateIfDue();

            Assert.Equal(kidBeforeRestart, service.GetActiveKey().Kid);
            Assert.Single(service.GetPublishedKeys());
        }
        finally
        {
            NodeAuthTestHost.DeleteDatabase(dbPath);
        }
    }

    [Fact]
    public void RotateIfDue_PublishesNewKeyBeforeUse_SwitchesAfterPrePublication_ThenDeletesOldKey()
    {
        using var host = new NodeAuthTestHost();
        var service = host.Get<NodeSigningKeyService>();
        service.RotateIfDue();
        var firstKid = service.GetActiveKey().Kid;

        host.Time.Advance(NodeSigningKeyService.RotationInterval - TimeSpan.FromMinutes(1));
        service.RotateIfDue();
        Assert.Equal([firstKid], service.GetPublishedKeys().Select(k => k.Kid));

        // Rotation: the new key is published at once but the old one keeps signing.
        host.Time.Advance(TimeSpan.FromMinutes(1));
        service.RotateIfDue();
        var published = service.GetPublishedKeys().Select(k => k.Kid).ToList();
        Assert.Equal(2, published.Count);
        var secondKid = published[0];
        Assert.NotEqual(firstKid, secondKid);
        Assert.Equal(firstKid, service.GetActiveKey().Kid);

        host.Time.Advance(NodeSigningKeyService.PrePublication - TimeSpan.FromSeconds(1));
        Assert.Equal(firstKid, service.GetActiveKey().Kid);

        // After the pre-publication the new key signs; the old one stays published for in-flight tokens.
        host.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(secondKid, service.GetActiveKey().Kid);
        Assert.Equal([secondKid, firstKid], service.GetPublishedKeys().Select(k => k.Kid));

        host.Time.Advance(NodeSigningKeyService.RetiredKeyPublication + TimeSpan.FromMinutes(1));
        service.RotateIfDue();
        Assert.Equal([secondKid], service.GetPublishedKeys().Select(k => k.Kid));
        Assert.Equal(secondKid, service.GetActiveKey().Kid);
        using var scope = host.Provider.CreateScope();
        Assert.Single(scope.ServiceProvider.GetRequiredService<INodeSigningKeyRepository>().GetAll());
        Assert.Single(scope.ServiceProvider.GetRequiredService<IAuditLogRepository>()
            .GetRecentEntries(10, 0, "NodeSigningKeyRotated"));
    }

    [Fact]
    public void FirstKey_SignsImmediately_WithoutWaitingForPrePublication()
    {
        using var host = new NodeAuthTestHost();
        var service = host.Get<NodeSigningKeyService>();

        var key = service.GetActiveKey();

        Assert.Equal(key.Kid, Assert.Single(service.GetPublishedKeys()).Kid);
    }

    [Fact]
    public void KeysEndpoint_PublishesOnlyPublicParts_AndForbidsCaching()
    {
        using var host = new NodeAuthTestHost();
        var controller = new NodeAuthController(host.Get<NodeSigningKeyService>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var result = Assert.IsType<OkObjectResult>(controller.GetKeys().Result);
        var json = JsonSerializer.Serialize(result.Value);
        using var document = JsonDocument.Parse(json);
        var key = Assert.Single(document.RootElement.GetProperty("keys").EnumerateArray());

        Assert.Equal("EC", key.GetProperty("kty").GetString());
        Assert.Equal("P-256", key.GetProperty("crv").GetString());
        Assert.Equal("ES256", key.GetProperty("alg").GetString());
        Assert.False(key.TryGetProperty("d", out _));
        Assert.Equal(
            ["alg", "crv", "kid", "kty", "use", "x", "y"],
            key.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
    }
}
