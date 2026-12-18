using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Wookashi.FeatureSwitcher.Manager.Api.Services.NodeAuth;

/// <summary>
/// Creates the short-lived ES256 JWT the Manager sends in <c>Authorization: Bearer</c> with every
/// request to a node. The token is bound to one node and one request:
/// <list type="bullet">
/// <item><c>aud</c> – the node's name,</item>
/// <item><c>htm</c> – the HTTP method,</item>
/// <item><c>htu</c> – the request target (escaped path and query, exactly as sent) relative to the
/// node's base address, without a leading slash; relative so a reverse proxy that strips a path
/// prefix in front of the node does not break verification,</item>
/// <item><c>bh</c> – base64url SHA-256 of the request body (of an empty body when there is none),</item>
/// <item><c>iat</c>/<c>nbf</c>/<c>exp</c> – valid for <see cref="TokenLifetime"/>.</item>
/// </list>
/// The JWS is built directly with <see cref="ECDsa"/> (IEEE P1363 signature, as ES256 requires), so
/// no cached crypto object can outlive a rotated key.
/// </summary>
internal sealed class NodeRequestSigner
{
    internal const string Issuer = "featureswitcher-manager";
    internal static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(5);

    private readonly NodeSigningKeyService _keyService;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<NodeRequestSigner> _logger;

    public NodeRequestSigner(NodeSigningKeyService keyService, TimeProvider timeProvider, ILogger<NodeRequestSigner> logger)
    {
        _keyService = keyService;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <summary>
    /// Returns the token, or null when no key could be obtained. A null token means the request goes
    /// out unsigned: nodes that don't verify signatures keep working, and a failure here is never
    /// worse than not signing at all.
    /// </summary>
    /// <param name="clockOffset">The node's clock minus the Manager's, so the token is valid by the node's clock.</param>
    public string? TryCreateToken(string nodeName, HttpMethod method, string relativeTarget, ReadOnlySpan<byte> body, TimeSpan clockOffset)
    {
        NodeSigningKey key;
        try
        {
            key = _keyService.GetActiveKey();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "No node signing key available; sending the request to node {NodeName} unsigned", nodeName);
            return null;
        }

        var issuedAt = (_timeProvider.GetUtcNow() + clockOffset).ToUnixTimeSeconds();

        var header = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
        {
            ["alg"] = "ES256",
            ["typ"] = "JWT",
            ["kid"] = key.Kid,
        });
        var payload = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["iss"] = Issuer,
            ["aud"] = nodeName,
            ["iat"] = issuedAt,
            ["nbf"] = issuedAt,
            ["exp"] = issuedAt + (long)TokenLifetime.TotalSeconds,
            ["jti"] = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(16)),
            ["htm"] = method.Method.ToUpperInvariant(),
            ["htu"] = relativeTarget,
            ["bh"] = Base64Url.EncodeToString(SHA256.HashData(body)),
        });

        var signingInput = $"{Base64Url.EncodeToString(header)}.{Base64Url.EncodeToString(payload)}";

        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(key.PrivateKeyPkcs8, out _);
        var signature = ecdsa.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

        return $"{signingInput}.{Base64Url.EncodeToString(signature)}";
    }
}

/// <summary>
/// Per-node difference between the node's clock and the Manager's, learned from a node that rejected
/// a token as outside its validity window. Kept in memory only: after a restart it is learned again
/// on the first rejected request.
/// </summary>
internal sealed class NodeClockOffsets
{
    private readonly ConcurrentDictionary<int, TimeSpan> _offsets = new();

    public TimeSpan Get(int nodeId) => _offsets.GetValueOrDefault(nodeId);

    public void Set(int nodeId, TimeSpan offset) => _offsets[nodeId] = offset;
}
