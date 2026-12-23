using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;

namespace Wookashi.FeatureSwitcher.Node.Database.Tests.ManagerSignature;

/// <summary>Plays the Manager: holds signing keys, serves them like its keys endpoint and signs requests like its NodeRequestSigner.</summary>
internal sealed class FakeManager : IDisposable
{
    private readonly Dictionary<string, ECDsa> _keys = new();

    public FakeManager()
    {
        ActiveKid = AddKey();
    }

    public string ActiveKid { get; set; }

    /// <summary>What the keys endpoint answers: Keys (200), NotFound (old Manager) or Down.</summary>
    public ManagerBehavior Behavior { get; set; } = ManagerBehavior.Keys;

    public int KeyFetches;

    public string AddKey()
    {
        var kid = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        _keys[kid] = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return kid;
    }

    /// <summary>Stops publishing a key, as the Manager does 7 days after retiring it.</summary>
    public void RemoveKey(string kid)
    {
        _keys[kid].Dispose();
        _keys.Remove(kid);
    }

    public ManagerPublicKeyDto PublicKey(string kid)
    {
        var q = _keys[kid].ExportParameters(false).Q;
        return new ManagerPublicKeyDto(kid, Base64Url.EncodeToString(q.X), Base64Url.EncodeToString(q.Y));
    }

    public string KeysJson() => JsonSerializer.Serialize(new
    {
        keys = _keys.Keys.Select(PublicKey).Select(k => new { kid = k.Kid, kty = "EC", crv = "P-256", alg = "ES256", use = "sig", x = k.X, y = k.Y }),
    });

    public string Sign(
        string audience, string method, string target, byte[]? body = null, DateTimeOffset? issuedAt = null,
        string? kid = null, string alg = "ES256", TimeSpan? lifetime = null)
    {
        kid ??= ActiveKid;
        var iat = (issuedAt ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        var header = Encode(new Dictionary<string, object> { ["alg"] = alg, ["typ"] = "JWT", ["kid"] = kid });
        var payload = Encode(new Dictionary<string, object>
        {
            ["iss"] = "featureswitcher-manager",
            ["aud"] = audience,
            ["iat"] = iat,
            ["nbf"] = iat,
            ["exp"] = iat + (long)(lifetime ?? TimeSpan.FromMinutes(5)).TotalSeconds,
            ["jti"] = Guid.NewGuid().ToString("N"),
            ["htm"] = method.ToUpperInvariant(),
            ["htu"] = target,
            ["bh"] = Base64Url.EncodeToString(SHA256.HashData(body ?? [])),
        });
        var signingInput = $"{header}.{payload}";
        var signature = _keys[kid].SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"{signingInput}.{Base64Url.EncodeToString(signature)}";
    }

    public HttpResponseMessage HandleKeysRequest()
    {
        Interlocked.Increment(ref KeyFetches);
        return Behavior switch
        {
            ManagerBehavior.Keys => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(KeysJson(), Encoding.UTF8, "application/json") },
            ManagerBehavior.NotFound => new HttpResponseMessage(HttpStatusCode.NotFound),
            // What Manager 1.3.x really answers: its SPA fallback serves index.html for unknown paths.
            ManagerBehavior.SpaFallback => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<!doctype html><html><body><div id=\"root\"></div></body></html>", Encoding.UTF8, "text/html"),
            },
            ManagerBehavior.ServerError => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            _ => throw new HttpRequestException("Connection refused"),
        };
    }

    private static string Encode(Dictionary<string, object> values) =>
        Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(values));

    public void Dispose()
    {
        foreach (var key in _keys.Values)
        {
            key.Dispose();
        }
    }
}

public enum ManagerBehavior
{
    Keys,
    NotFound,
    SpaFallback,
    ServerError,
    Down,
}

internal sealed class FakeManagerHandler(FakeManager manager) : HttpMessageHandler
{
    public ConcurrentQueue<Uri> Requests { get; } = new();

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Enqueue(request.RequestUri!);
        return Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/api/node-auth/keys", StringComparison.Ordinal)
            ? manager.HandleKeysRequest()
            : new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}

internal sealed class FakeManagerHttpClientFactory(FakeManagerHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

/// <summary>The real node (Program) with an in-memory database, no background services and a fake Manager.</summary>
internal sealed class NodeAppFactory : WebApplicationFactory<Program>
{
    public const string NodeName = "node-under-test";
    public const string ManagerUrl = "http://manager.test/";

    private readonly string? _managerUrl;
    private readonly bool _allowUnsignedRequestsUntilManagerSigns;
    private readonly Action<IServiceCollection>? _configureServices;
    private readonly IReadOnlyDictionary<string, string> _settings;

    /// <param name="settings">Extra configuration, e.g. <c>NodeConfiguration:HideFeaturesMissingFromRegistration</c>.</param>
    /// <param name="dbPath">Database file to use, to start a node again on the data of a previous one.</param>
    public NodeAppFactory(FakeManager manager, string? managerUrl = ManagerUrl, bool allowUnsignedRequestsUntilManagerSigns = false,
        Action<IServiceCollection>? configureServices = null, IReadOnlyDictionary<string, string>? settings = null,
        string? dbPath = null)
    {
        _allowUnsignedRequestsUntilManagerSigns = allowUnsignedRequestsUntilManagerSigns;
        _configureServices = configureServices;
        _settings = settings ?? new Dictionary<string, string>();
        DbPath = dbPath ?? Path.Combine(Path.GetTempPath(), $"fs_node_sig_{Guid.NewGuid():N}.db");
        Manager = manager;
        Handler = new FakeManagerHandler(manager);
        _managerUrl = managerUrl;
    }

    public string DbPath { get; }

    public FakeManager Manager { get; }
    public FakeManagerHandler Handler { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("NodeConfiguration:Name", NodeName);
        builder.UseSetting("NodeConfiguration:Environment", "Test");
        builder.UseSetting("ManagerSettings:Url", _managerUrl ?? string.Empty);
        builder.UseSetting("ManagerSettings:AllowUnsignedRequestsUntilManagerSigns", _allowUnsignedRequestsUntilManagerSigns ? "true" : "false");
        // appsettings.json points at /data; every node under test gets its own SQLite file instead.
        builder.UseSetting("NodeConfiguration:ConnectionString", $"Data Source={DbPath}");
        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            services.AddSingleton<IHttpClientFactory>(new FakeManagerHttpClientFactory(Handler));
            _configureServices?.Invoke(services);
        });
    }
}

internal static class NodeAppFactoryCleanup
{
    public static void DisposeAndDeleteDatabase(this NodeAppFactory factory)
    {
        factory.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            File.Delete(factory.DbPath + suffix);
        }
    }
}

internal static class ServiceCollectionTestExtensions
{
    public static void RemoveAll<T>(this IServiceCollection services)
    {
        foreach (var descriptor in services.Where(d => d.ServiceType == typeof(T)).ToList())
        {
            services.Remove(descriptor);
        }
    }
}
