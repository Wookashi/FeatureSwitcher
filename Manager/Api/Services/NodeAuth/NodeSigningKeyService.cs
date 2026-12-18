using System.Buffers.Text;
using System.Security.Cryptography;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Repositories;

namespace Wookashi.FeatureSwitcher.Manager.Api.Services.NodeAuth;

/// <summary>
/// Owns the ECDSA P-256 keys the Manager signs its requests to nodes with. Keys live in the Manager
/// database and are cached here. A missing key is created on first use, so a fresh or restored
/// database heals by itself: nodes see an unknown key id and fetch the new public key on their own.
/// <para>
/// Rotation publishes the new key <see cref="PrePublication"/> before it is used for signing. A node
/// fetches keys at most once per few seconds; with the new key published well before first use, any
/// fetch that the node's rate limit could make it rely on already contained the new key.
/// </para>
/// </summary>
internal sealed class NodeSigningKeyService
{
    internal const string AuditUser = "system";
    internal static readonly TimeSpan RotationInterval = TimeSpan.FromDays(30);
    internal static readonly TimeSpan PrePublication = TimeSpan.FromHours(1);

    /// <summary>How long a replaced key stays published after it stopped signing, so tokens signed just before still verify.</summary>
    internal static readonly TimeSpan RetiredKeyPublication = TimeSpan.FromDays(7);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NodeSigningKeyService> _logger;
    private readonly Lock _lock = new();
    private List<CachedKey>? _keys; // newest first

    public NodeSigningKeyService(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger<NodeSigningKeyService> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>Returns the key to sign with now, creating one if there is none.</summary>
    public NodeSigningKey GetActiveKey()
    {
        lock (_lock)
        {
            var now = Now();
            var key = SelectSigningKey(LoadKeys(), now);
            if (key is null)
            {
                CreateKey(now, isRotation: false);
                key = SelectSigningKey(_keys!, now)!;
            }

            return new NodeSigningKey(key.Kid, key.PrivateKeyPkcs8);
        }
    }

    /// <summary>
    /// Public parts of every key a node may meet: the signing key, a key published ahead of use, and
    /// keys that stopped signing less than <see cref="RetiredKeyPublication"/> ago.
    /// </summary>
    public IReadOnlyList<NodePublicKey> GetPublishedKeys()
    {
        lock (_lock)
        {
            var threshold = Now() - RetiredKeyPublication;
            return LoadKeys()
                .Where(k => k.RetiredAt is null || k.RetiredAt > threshold)
                .Select(k => k.PublicKey)
                .ToList();
        }
    }

    /// <summary>
    /// Creates the first key, starts a rotation once the newest key is <see cref="RotationInterval"/>
    /// old, and deletes keys that stopped signing more than <see cref="RetiredKeyPublication"/> ago.
    /// </summary>
    public void RotateIfDue()
    {
        lock (_lock)
        {
            var now = Now();
            var newest = LoadKeys().FirstOrDefault(k => k.RetiredAt is null);

            if (newest is null)
            {
                CreateKey(now, isRotation: false);
            }
            else if (now - newest.CreatedAt >= RotationInterval)
            {
                CreateKey(now, isRotation: true);
            }

            using var scope = _scopeFactory.CreateScope();
            var deleted = scope.ServiceProvider.GetRequiredService<INodeSigningKeyRepository>()
                .DeleteKeysRetiredBefore(now - RetiredKeyPublication);
            if (deleted > 0)
            {
                _logger.LogInformation("Deleted {Count} retired node signing key(s)", deleted);
                _keys = null;
            }
        }
    }

    /// <summary>
    /// The newest key that is past its pre-publication and not retired. When there is none (first key,
    /// lost database), the newest unretired key signs at once: no node can know an older one anyway.
    /// </summary>
    private static CachedKey? SelectSigningKey(List<CachedKey> keys, DateTime now) =>
        keys.FirstOrDefault(k => k.CreatedAt + PrePublication <= now && (k.RetiredAt is null || k.RetiredAt > now))
        ?? keys.FirstOrDefault(k => k.RetiredAt is null);

    private List<CachedKey> LoadKeys()
    {
        if (_keys is not null)
        {
            return _keys;
        }

        using var scope = _scopeFactory.CreateScope();
        _keys = scope.ServiceProvider.GetRequiredService<INodeSigningKeyRepository>()
            .GetAll()
            .Select(CachedKey.From)
            .ToList();
        return _keys;
    }

    private void CreateKey(DateTime now, bool isRotation)
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var kid = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16));
        var dto = new NodeSigningKeyDto(kid, ecdsa.ExportPkcs8PrivateKey(), now, retiredAt: null);

        // On rotation the current key keeps signing until the new one is past its pre-publication.
        var retireOthersAt = isRotation ? now + PrePublication : now;

        using var scope = _scopeFactory.CreateScope();
        scope.ServiceProvider.GetRequiredService<INodeSigningKeyRepository>().AddKey(dto, retireOthersAt);

        var action = isRotation ? "NodeSigningKeyRotated" : "NodeSigningKeyCreated";
        var details = isRotation
            ? $"Node request signing key {kid} published; it signs from {retireOthersAt:o}"
            : $"Node request signing key {kid} is now active";
        scope.ServiceProvider.GetRequiredService<IAuditLogRepository>().AddEntry(AuditUser, action, details);
        _logger.LogInformation("{Action}: {Details}", action, details);

        _keys = null;
        LoadKeys();
    }

    private DateTime Now() => _timeProvider.GetUtcNow().UtcDateTime;

    private sealed record CachedKey(string Kid, byte[] PrivateKeyPkcs8, DateTime CreatedAt, DateTime? RetiredAt, NodePublicKey PublicKey)
    {
        public static CachedKey From(NodeSigningKeyDto dto)
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportPkcs8PrivateKey(dto.PrivateKeyPkcs8, out _);
            var q = ecdsa.ExportParameters(includePrivateParameters: false).Q;
            var publicKey = new NodePublicKey(dto.Kid, Base64Url.EncodeToString(q.X), Base64Url.EncodeToString(q.Y));
            return new CachedKey(dto.Kid, dto.PrivateKeyPkcs8, dto.CreatedAt, dto.RetiredAt, publicKey);
        }
    }
}

internal sealed record NodeSigningKey(string Kid, byte[] PrivateKeyPkcs8);

/// <summary>Public part of a P-256 key: the JWK coordinates, base64url-encoded.</summary>
internal sealed record NodePublicKey(string Kid, string X, string Y);
