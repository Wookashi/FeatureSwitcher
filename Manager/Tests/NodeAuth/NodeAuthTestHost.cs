using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Wookashi.FeatureSwitcher.Manager.Api.Services;
using Wookashi.FeatureSwitcher.Manager.Api.Services.NodeAuth;
using Wookashi.FeatureSwitcher.Manager.Database;
using Wookashi.FeatureSwitcher.Manager.Database.Extensions;

namespace Wookashi.FeatureSwitcher.Manager.Database.Tests.NodeAuth;

/// <summary>
/// Builds the Manager's node-signing services on a real database (SQLite file or in-memory), with a
/// controllable clock and a fake HTTP handler standing in for the nodes.
/// </summary>
internal sealed class NodeAuthTestHost : IDisposable
{
    private readonly string? _dbPath;
    private readonly bool _ownsDatabase;

    public NodeAuthTestHost(bool useSqlite = false, string? dbPath = null, ManualTimeProvider? time = null,
        Func<IServiceProvider, NodeSigningKeyService>? keyServiceFactory = null)
    {
        Time = time ?? new ManualTimeProvider(DateTimeOffset.UtcNow);
        Handler = new RecordingHandler();

        if (useSqlite)
        {
            _ownsDatabase = dbPath is null;
            _dbPath = dbPath ?? Path.Combine(Path.GetTempPath(), $"fs_manager_nodeauth_{Guid.NewGuid():N}.db");
        }

        var services = new ServiceCollection();
        services.AddDatabase(useSqlite ? $"Data Source={_dbPath}" : string.Empty);
        services.AddLogging();
        services.AddSingleton<TimeProvider>(Time);
        if (keyServiceFactory is not null)
        {
            services.AddSingleton(keyServiceFactory);
        }
        else
        {
            services.AddSingleton<NodeSigningKeyService>();
        }
        services.AddSingleton<NodeRequestSigner>();
        services.AddSingleton<NodeClockOffsets>();
        services.AddSingleton<IHttpClientFactory>(new StubHttpClientFactory(Handler));
        services.AddScoped<NodeService>();
        Provider = services.BuildServiceProvider();

        if (useSqlite)
        {
            using var scope = Provider.CreateScope();
            scope.ServiceProvider.GetRequiredService<NodesDataContext>().Database.Migrate();
        }
    }

    public ServiceProvider Provider { get; }
    public ManualTimeProvider Time { get; }
    public RecordingHandler Handler { get; }

    public T Get<T>() where T : notnull => Provider.GetRequiredService<T>();

    public void Dispose()
    {
        Provider.Dispose();
        if (_dbPath is null)
        {
            return;
        }

        if (_ownsDatabase)
        {
            DeleteDatabase(_dbPath);
        }
        else
        {
            SqliteConnection.ClearAllPools();
        }
    }

    /// <summary>Deletes a SQLite database file and its WAL companions.</summary>
    public static void DeleteDatabase(string path)
    {
        SqliteConnection.ClearAllPools();
        foreach (var file in new[] { path, path + "-wal", path + "-shm" })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }
}

internal sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;

    public void Advance(TimeSpan by) => Now += by;
}

internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? Authorization, byte[] Body);

/// <summary>Records every request and answers with the queued responses (200 OK with "{}" once the queue is empty).</summary>
internal sealed class RecordingHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>> _responses = new();

    public List<RecordedRequest> Requests { get; } = [];

    public void Enqueue(Func<HttpResponseMessage> response) => _responses.Enqueue(response);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        Requests.Add(new RecordedRequest(request.Method, request.RequestUri!, request.Headers.Authorization?.Parameter, body));

        return _responses.Count > 0
            ? _responses.Dequeue()()
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
    }
}

internal sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
}

/// <summary>Scope factory whose every scope fails, as when the database cannot be opened.</summary>
internal sealed class FailingScopeFactory : IServiceScopeFactory
{
    public IServiceScope CreateScope() => throw new InvalidOperationException("Database unavailable");

    public static NodeSigningKeyService CreateKeyService(IServiceProvider sp) =>
        new(new FailingScopeFactory(), sp.GetRequiredService<TimeProvider>(), NullLogger<NodeSigningKeyService>.Instance);
}
