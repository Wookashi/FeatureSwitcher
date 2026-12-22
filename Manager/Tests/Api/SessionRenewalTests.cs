using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.IdentityModel.Tokens;

namespace Wookashi.FeatureSwitcher.Manager.Database.Tests.Api;

/// <summary>
/// ADR 0007: a session is renewed through POST /api/auth/refresh while the user is active, up to
/// Jwt:MaxSessionMinutes after login, and never after the password changed or the user was deleted.
/// </summary>
public sealed class SessionRenewalTests : IDisposable
{
    private const string SecretKey = "SessionRenewalTestsSecretKey_AtLeast32Characters!!";
    private const string AdminPassword = "admin-password";
    private const int MaxSessionMinutes = 720;

    private readonly string _webRoot = Directory.CreateTempSubdirectory("fs_manager_web_").FullName;
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"fs_manager_session_{Guid.NewGuid():N}.db");
    private readonly List<WebApplicationFactory<Program>> _factories = [];

    [Fact]
    public async Task Login_IssuesTokenFor30Minutes_ByDefault()
    {
        var client = CreateClient();

        var login = await SetupAdminAsync(client);

        AssertClose(DateTime.UtcNow.AddMinutes(30), login.ExpiresAt);
    }

    [Fact]
    public async Task Refresh_ReturnsWorkingTokenInTheSameSession()
    {
        var client = CreateClient();
        var login = await SetupAdminAsync(client);

        var response = await RefreshAsync(client, login.Token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var renewed = await ReadLoginAsync(response);
        Assert.Equal(SessionStart(login.Token), SessionStart(renewed.Token));
        Assert.True(renewed.IsSystemAdmin);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/api/auth/me", renewed.Token)).StatusCode);
    }

    [Fact]
    public async Task Refresh_NeverExtendsTokenPastTheSessionLimit()
    {
        var client = CreateClient();
        var login = await SetupAdminAsync(client);
        var sessionStart = DateTimeOffset.UtcNow.AddMinutes(-(MaxSessionMinutes - 5));
        var token = Resign(login.Token, SessionStartClaims(sessionStart));

        var response = await RefreshAsync(client, token);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var renewed = await ReadLoginAsync(response);
        AssertClose(sessionStart.AddMinutes(MaxSessionMinutes).UtcDateTime, renewed.ExpiresAt);
        Assert.Equal(sessionStart.ToUnixTimeSeconds(), SessionStart(renewed.Token));
    }

    [Fact]
    public async Task Login_TellsWhenTheSessionEnds()
    {
        var client = CreateClient();

        var login = await SetupAdminAsync(client);

        Assert.Equal(SessionStart(login.Token) + MaxSessionMinutes * 60, SessionEnd(login.Token));
    }

    [Fact]
    public async Task Refresh_KeepsTheSessionEnd()
    {
        var client = CreateClient();
        var sessionStart = DateTimeOffset.UtcNow.AddMinutes(-60);
        var token = Resign((await SetupAdminAsync(client)).Token, SessionStartClaims(sessionStart));

        var renewed = await ReadLoginAsync(await RefreshAsync(client, token));

        Assert.Equal(sessionStart.AddMinutes(MaxSessionMinutes).ToUnixTimeSeconds(), SessionEnd(renewed.Token));
    }

    [Fact]
    public async Task Refresh_AfterTheSessionLimit_Is401()
    {
        var client = CreateClient();
        var login = await SetupAdminAsync(client);
        var token = Resign(login.Token, SessionStartClaims(DateTimeOffset.UtcNow.AddMinutes(-(MaxSessionMinutes + 1))));

        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(client, token)).StatusCode);
    }

    [Fact]
    public async Task Refresh_AfterPasswordChange_Is401ForOlderTokens()
    {
        var client = CreateClient();
        var login = await SetupAdminAsync(client);

        var change = await SendAsync(client, HttpMethod.Put, "/api/auth/password", login.Token,
            new { currentPassword = AdminPassword, newPassword = "new-password" });
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);

        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(client, login.Token)).StatusCode);

        var newLogin = await LoginAsync(client, "admin", "new-password");
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(client, newLogin.Token)).StatusCode);
    }

    [Fact]
    public async Task Refresh_ForDeletedUser_Is401()
    {
        var client = CreateClient();
        var admin = await SetupAdminAsync(client);
        var userId = await CreateUserAsync(client, admin.Token, "bob", isSystemAdmin: false);
        var bob = await LoginAsync(client, "bob", "bob-password");

        var delete = await SendAsync(client, HttpMethod.Delete, $"/api/users/{userId}", admin.Token);
        Assert.True(delete.IsSuccessStatusCode, $"delete failed: {delete.StatusCode}");

        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(client, bob.Token)).StatusCode);
    }

    [Fact]
    public async Task Refresh_ReadsTheAdminRoleFromTheDatabase()
    {
        var client = CreateClient();
        var admin = await SetupAdminAsync(client);
        var userId = await CreateUserAsync(client, admin.Token, "bob", isSystemAdmin: true);
        var bob = await LoginAsync(client, "bob", "bob-password");
        Assert.True(bob.IsSystemAdmin);

        var update = await SendAsync(client, HttpMethod.Put, $"/api/users/{userId}", admin.Token, new { isSystemAdmin = false });
        Assert.True(update.IsSuccessStatusCode, $"update failed: {update.StatusCode}");

        var renewed = await ReadLoginAsync(await RefreshAsync(client, bob.Token));
        Assert.False(renewed.IsSystemAdmin);
        Assert.DoesNotContain(new JwtSecurityTokenHandler().ReadJwtToken(renewed.Token).Claims,
            c => c.Value == "Admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(client, HttpMethod.Get, "/api/users", renewed.Token)).StatusCode);
    }

    [Fact]
    public async Task Refresh_TokenIssuedBeforeRenewalExisted_Is401()
    {
        var client = CreateClient();
        var login = await SetupAdminAsync(client);
        var legacy = Resign(login.Token, claims => claims.Where(c => c.Type is not ("session_start" or "pwd")));

        Assert.Equal(HttpStatusCode.OK, (await SendAsync(client, HttpMethod.Get, "/api/auth/me", legacy)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(client, legacy)).StatusCode);
    }

    [Fact]
    public async Task ExpiredToken_IsRejectedRightAway()
    {
        var client = CreateClient();
        var login = await SetupAdminAsync(client);
        var expired = Resign(login.Token, claims => claims, expires: DateTime.UtcNow.AddSeconds(-10));

        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(client, HttpMethod.Get, "/api/auth/me", expired)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(client, expired)).StatusCode);
    }

    [Fact]
    public async Task Refresh_WithoutToken_Is401()
    {
        var client = CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/auth/refresh", null)).StatusCode);
    }

    [Fact]
    public async Task Refresh_WhenTurnedOff_Is401AndLoginKeepsTheConfiguredLifetime()
    {
        var client = CreateClient(maxSessionMinutes: 0, expirationMinutes: 60);
        var login = await SetupAdminAsync(client);

        AssertClose(DateTime.UtcNow.AddMinutes(60), login.ExpiresAt);
        // Without renewal the session ends with the token.
        Assert.Equal(new JwtSecurityTokenHandler().ReadJwtToken(login.Token).Payload.Expiration, SessionEnd(login.Token));
        Assert.Equal(HttpStatusCode.Unauthorized, (await RefreshAsync(client, login.Token)).StatusCode);
    }

    private HttpClient CreateClient(int maxSessionMinutes = MaxSessionMinutes, int? expirationMinutes = null)
    {
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseWebRoot(_webRoot);
            builder.UseSetting("Database:ConnectionString", $"Data Source={_dbPath}");
            builder.UseSetting("Jwt:SecretKey", SecretKey);
            builder.UseSetting("Jwt:MaxSessionMinutes", maxSessionMinutes.ToString());
            if (expirationMinutes is not null)
            {
                builder.UseSetting("Jwt:ExpirationMinutes", expirationMinutes.Value.ToString());
            }
        });
        _factories.Add(factory);
        return factory.CreateClient();
    }

    private static async Task<LoginResult> SetupAdminAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/auth/setup", new { username = "admin", password = AdminPassword });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadLoginAsync(response);
    }

    private static async Task<LoginResult> LoginAsync(HttpClient client, string username, string password)
    {
        var response = await client.PostAsJsonAsync("/api/auth/login", new { username, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadLoginAsync(response);
    }

    private static async Task<int> CreateUserAsync(HttpClient client, string adminToken, string username, bool isSystemAdmin)
    {
        var response = await SendAsync(client, HttpMethod.Post, "/api/users", adminToken,
            new { username, password = $"{username}-password", isSystemAdmin, nodeAccess = Array.Empty<object>() });
        Assert.True(response.IsSuccessStatusCode, $"create user failed: {response.StatusCode}");
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("id").GetInt32();
    }

    private static Task<HttpResponseMessage> RefreshAsync(HttpClient client, string token)
        => SendAsync(client, HttpMethod.Post, "/api/auth/refresh", token);

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string token,
        object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return client.SendAsync(request);
    }

    private static async Task<LoginResult> ReadLoginAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<LoginResult>(new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return result ?? throw new InvalidOperationException("Empty login response.");
    }

    private static long SessionStart(string token)
        => long.Parse(new JwtSecurityTokenHandler().ReadJwtToken(token).Claims.Single(c => c.Type == "session_start").Value);

    private static long SessionEnd(string token)
        => long.Parse(new JwtSecurityTokenHandler().ReadJwtToken(token).Claims.Single(c => c.Type == "session_end").Value);

    private static Func<IEnumerable<Claim>, IEnumerable<Claim>> SessionStartClaims(DateTimeOffset sessionStart)
        => claims => claims
            .Where(c => c.Type != "session_start")
            .Append(new Claim("session_start", sessionStart.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64));

    /// <summary>Signs a copy of <paramref name="token"/> with changed claims, as the Manager would have issued it.</summary>
    private static string Resign(string token, Func<IEnumerable<Claim>, IEnumerable<Claim>> changeClaims,
        DateTime? expires = null)
    {
        var original = new JwtSecurityTokenHandler().ReadJwtToken(token);
        var claims = changeClaims(original.Claims.Where(c => c.Type is not ("exp" or "nbf" or "iss" or "aud")));
        var resigned = new JwtSecurityToken(
            issuer: original.Issuer,
            audience: original.Audiences.Single(),
            claims: claims,
            expires: expires ?? DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SecretKey)), SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(resigned);
    }

    private static void AssertClose(DateTime expected, DateTime actual)
    {
        var difference = (expected.ToUniversalTime() - actual.ToUniversalTime()).Duration();
        Assert.True(difference < TimeSpan.FromSeconds(30), $"expected about {expected:O}, got {actual:O}");
    }

    private sealed record LoginResult(string Token, DateTime ExpiresAt, bool IsSystemAdmin);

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
