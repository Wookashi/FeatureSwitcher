using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace Wookashi.FeatureSwitcher.Manager.Database.Tests.Api;

/// <summary>
/// The web UI is served for every unknown path (client-side routing), but unknown API paths must answer
/// 404: a node probing for an endpoint, or any API caller, has to see that it does not exist.
/// </summary>
public sealed class ApiFallbackTests : IDisposable
{
    private readonly string _webRoot = Directory.CreateTempSubdirectory("fs_manager_web_").FullName;
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"fs_manager_fallback_{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _factory;

    public ApiFallbackTests()
    {
        File.WriteAllText(Path.Combine(_webRoot, "index.html"), "<!doctype html><html><body>ui</body></html>");
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseWebRoot(_webRoot);
            builder.UseSetting("Database:ConnectionString", $"Data Source={_dbPath}");
            builder.UseSetting("Jwt:SecretKey", "ApiFallbackTestsSecretKey_AtLeast32Characters!!");
        });
    }

    [Theory]
    [InlineData("/api/does-not-exist")]
    [InlineData("/api/node-auth/unknown")]
    [InlineData("/api")]
    public async Task UnknownApiPath_Is404_NotTheWebUi(string path)
    {
        var response = await _factory.CreateClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.NotEqual("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/features")]
    [InlineData("/nodes/3/pending")]
    public async Task UiRoutes_StillServeTheWebUi(string path)
    {
        var response = await _factory.CreateClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task ExistingApiEndpoints_AreNotAffected()
    {
        var client = _factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/setup-required")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/node-auth/keys")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/nodes")).StatusCode);
    }

    public void Dispose()
    {
        _factory.Dispose();
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(_dbPath + suffix);
        }

        Directory.Delete(_webRoot, recursive: true);
    }
}
