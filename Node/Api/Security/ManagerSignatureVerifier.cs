using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;

namespace Wookashi.FeatureSwitcher.Node.Api.Security;

/// <summary>Why a Manager request was rejected; the value names go out in <c>WWW-Authenticate</c>.</summary>
internal enum ManagerSignatureFailure
{
    None,
    MissingToken,
    MalformedToken,
    UnsupportedAlgorithm,
    UnknownKey,
    InvalidSignature,
    WrongAudience,
    WrongRequest,
    ClockSkew,
}

/// <summary>A compact JWS split into its parts, with the claims the node checks.</summary>
internal sealed record ManagerToken(
    string Alg,
    string Kid,
    string? Audience,
    string? Method,
    string? Target,
    string? BodyHash,
    long? IssuedAt,
    long? NotBefore,
    long? Expires,
    byte[] SigningInput,
    byte[] Signature);

/// <summary>
/// Verifies the ES256 token the Manager sends with every request to the node (see the Manager's
/// <c>NodeRequestSigner</c> for the claims). Pure: no I/O, the caller supplies the key and the clock.
/// </summary>
internal static class ManagerSignatureVerifier
{
    /// <summary>Allowed difference between the node's and the Manager's clocks before the token counts as outside its window.</summary>
    internal static readonly TimeSpan ClockTolerance = TimeSpan.FromSeconds(60);

    /// <summary>The Manager issues 5-minute tokens; anything much longer is not one of its tokens.</summary>
    internal static readonly TimeSpan MaxLifetime = TimeSpan.FromMinutes(10);

    private const int P256CoordinateLength = 32;
    private const int Es256SignatureLength = 64;

    public static bool TryParse(string token, out ManagerToken parsed)
    {
        parsed = null!;
        var parts = token.Split('.');
        if (parts.Length != 3)
        {
            return false;
        }

        try
        {
            using var header = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[0]));
            using var payload = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
            var signature = Base64Url.DecodeFromChars(parts[2]);

            var alg = GetString(header.RootElement, "alg");
            var kid = GetString(header.RootElement, "kid");
            if (alg is null || kid is null)
            {
                return false;
            }

            var claims = payload.RootElement;
            parsed = new ManagerToken(
                alg,
                kid,
                GetString(claims, "aud"),
                GetString(claims, "htm"),
                GetString(claims, "htu"),
                GetString(claims, "bh"),
                GetLong(claims, "iat"),
                GetLong(claims, "nbf"),
                GetLong(claims, "exp"),
                Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"),
                signature);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <param name="target">The request target relative to the node's base path, as received (escaped), without a leading slash.</param>
    public static ManagerSignatureFailure Verify(
        ManagerToken token,
        ManagerPublicKeyDto key,
        string expectedAudience,
        string method,
        string target,
        ReadOnlySpan<byte> body,
        DateTimeOffset now)
    {
        if (token.Alg != "ES256")
        {
            return ManagerSignatureFailure.UnsupportedAlgorithm;
        }

        if (!VerifySignature(token, key))
        {
            return ManagerSignatureFailure.InvalidSignature;
        }

        // Only a correctly signed token gets this far, so nothing below can be probed by forgery.
        if (!string.Equals(token.Audience, expectedAudience, StringComparison.Ordinal))
        {
            return ManagerSignatureFailure.WrongAudience;
        }

        if (!string.Equals(token.Method, method, StringComparison.OrdinalIgnoreCase)
            || token.Target is null
            || !string.Equals(Unescape(token.Target), Unescape(target), StringComparison.Ordinal)
            || !string.Equals(token.BodyHash, Base64Url.EncodeToString(SHA256.HashData(body)), StringComparison.Ordinal))
        {
            return ManagerSignatureFailure.WrongRequest;
        }

        if (token.IssuedAt is not { } iat || token.Expires is not { } exp
            || exp <= iat || TimeSpan.FromSeconds(exp - iat) > MaxLifetime)
        {
            return ManagerSignatureFailure.MalformedToken;
        }

        var nowSeconds = now.ToUnixTimeSeconds();
        var tolerance = (long)ClockTolerance.TotalSeconds;
        var notBefore = token.NotBefore ?? iat;
        if (nowSeconds + tolerance < notBefore || nowSeconds + tolerance < iat || nowSeconds - tolerance >= exp)
        {
            return ManagerSignatureFailure.ClockSkew;
        }

        return ManagerSignatureFailure.None;
    }

    private static bool VerifySignature(ManagerToken token, ManagerPublicKeyDto key)
    {
        if (token.Signature.Length != Es256SignatureLength)
        {
            return false;
        }

        byte[] x, y;
        try
        {
            x = Base64Url.DecodeFromChars(key.X);
            y = Base64Url.DecodeFromChars(key.Y);
        }
        catch (FormatException)
        {
            return false;
        }

        if (x.Length != P256CoordinateLength || y.Length != P256CoordinateLength)
        {
            return false;
        }

        try
        {
            using var ecdsa = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = x, Y = y },
            });
            return ecdsa.VerifyData(token.SigningInput, token.Signature, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch (CryptographicException)
        {
            // Not a point on the curve: a broken or foreign key.
            return false;
        }
    }

    private static string Unescape(string value) => Uri.UnescapeDataString(value.TrimStart('/'));

    private static string? GetString(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static long? GetLong(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out var value)
        && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt64(out var number)
            ? number
            : null;
}
