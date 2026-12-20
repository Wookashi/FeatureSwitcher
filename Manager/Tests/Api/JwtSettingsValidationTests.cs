using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;

namespace Wookashi.FeatureSwitcher.Manager.Database.Tests.Api;

/// <summary>
/// A token lifetime that would lock everyone out, or a session limit that makes no sense, stops the Manager at
/// startup with a message naming the setting, instead of failing at the first login.
/// </summary>
public sealed class JwtSettingsValidationTests : IDisposable
{
    private readonly string _webRoot = Directory.CreateTempSubdirectory("fs_manager_web_").FullName;
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"fs_manager_jwtcfg_{Guid.NewGuid():N}.db");
    private readonly List<WebApplicationFactory<Program>> _factories = [];

    [Theory]
    [InlineData("Jwt:ExpirationMinutes", "0")]
    [InlineData("Jwt:ExpirationMinutes", "-5")]
    [InlineData("Jwt:ExpirationMinutes", "1441")]
    [InlineData("Jwt:ExpirationMinutes", "10080")]
    [InlineData("Jwt:MaxSessionMinutes", "-1")]
    [InlineData("Jwt:MaxSessionMinutes", "10081")]
    public void InvalidLifetimeSetting_StopsStartup_NamingTheSetting(string key, string value)
    {
        var exception = Assert.ThrowsAny<Exception>(() => CreateClient(key, value));

        Assert.Contains(key.Replace(":", "__"), Flatten(exception));
    }

    [Theory]
    [InlineData("Jwt:ExpirationMinutes", "1")]
    [InlineData("Jwt:ExpirationMinutes", "1440")]
    [InlineData("Jwt:MaxSessionMinutes", "0")]
    [InlineData("Jwt:MaxSessionMinutes", "10080")]
    public async Task BoundaryValues_AreAccepted(string key, string value)
    {
        var client = CreateClient(key, value);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/setup-required")).StatusCode);
    }

    private HttpClient CreateClient(string key, string value)
    {
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseWebRoot(_webRoot);
            builder.UseSetting("Database:ConnectionString", $"Data Source={_dbPath}");
            builder.UseSetting("Jwt:SecretKey", "JwtSettingsValidationTestsSecretKey_AtLeast32Chars!!");
            builder.UseSetting(key, value);
        });
        _factories.Add(factory);
        return factory.CreateClient();
    }

    private static string Flatten(Exception exception)
    {
        var messages = new List<string>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            messages.Add(current.Message);
        }

        return string.Join(" | ", messages);
    }

    public void Dispose()
    {
        foreach (var factory in _factories)
        {
            factory.Dispose();
        }

        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(_dbPath + suffix);
        }

        Directory.Delete(_webRoot, recursive: true);
    }
}
