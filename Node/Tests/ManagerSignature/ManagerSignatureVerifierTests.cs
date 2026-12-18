using System.Text;
using Wookashi.FeatureSwitcher.Node.Api.Security;

namespace Wookashi.FeatureSwitcher.Node.Database.Tests.ManagerSignature;

public sealed class ManagerSignatureVerifierTests : IDisposable
{
    private const string Audience = "node-a";
    private const string Target = "applications/My%20App/features/f1";
    private static readonly byte[] Body = Encoding.UTF8.GetBytes("{\"State\":true}");

    private readonly FakeManager _manager = new();
    private readonly DateTimeOffset _now = DateTimeOffset.UtcNow;

    private ManagerSignatureFailure Verify(string token, string method = "PUT", string target = Target, byte[]? body = null,
        string audience = Audience, DateTimeOffset? now = null)
    {
        Assert.True(ManagerSignatureVerifier.TryParse(token, out var parsed));
        return ManagerSignatureVerifier.Verify(parsed, _manager.PublicKey(_manager.ActiveKid), audience, method, target,
            body ?? Body, now ?? _now);
    }

    [Fact]
    public void ValidToken_IsAccepted()
    {
        Assert.Equal(ManagerSignatureFailure.None, Verify(_manager.Sign(Audience, "PUT", Target, Body, _now)));
    }

    [Fact]
    public void TargetWithLeadingSlashOrOtherEscaping_IsTheSameTarget()
    {
        var token = _manager.Sign(Audience, "PUT", "/applications/My App/features/f1", Body, _now);
        Assert.Equal(ManagerSignatureFailure.None, Verify(token));
    }

    [Fact]
    public void TokenForAnotherNode_IsRejected()
    {
        Assert.Equal(ManagerSignatureFailure.WrongAudience, Verify(_manager.Sign("node-b", "PUT", Target, Body, _now)));
    }

    [Theory]
    [InlineData("DELETE", Target, "{\"State\":true}")]
    [InlineData("PUT", "applications/My%20App/features/f2", "{\"State\":true}")]
    [InlineData("PUT", Target, "{\"State\":false}")]
    public void TokenForAnotherRequest_IsRejected(string method, string target, string body)
    {
        var token = _manager.Sign(Audience, "PUT", Target, Body, _now);
        Assert.Equal(ManagerSignatureFailure.WrongRequest, Verify(token, method, target, Encoding.UTF8.GetBytes(body)));
    }

    [Fact]
    public void TamperedPayload_FailsSignature()
    {
        var parts = _manager.Sign(Audience, "PUT", Target, Body, _now).Split('.');
        var otherPayload = _manager.Sign("node-b", "PUT", Target, Body, _now).Split('.')[1];
        Assert.Equal(ManagerSignatureFailure.InvalidSignature, Verify($"{parts[0]}.{otherPayload}.{parts[2]}", audience: "node-b"));
    }

    [Fact]
    public void TokenSignedByAnotherKey_FailsSignature()
    {
        var otherKid = _manager.AddKey();
        var token = _manager.Sign(Audience, "PUT", Target, Body, _now, kid: otherKid);
        Assert.Equal(ManagerSignatureFailure.InvalidSignature, Verify(token));
    }

    [Fact]
    public void OtherAlgorithm_IsRejected()
    {
        var token = _manager.Sign(Audience, "PUT", Target, Body, _now, alg: "HS256");
        Assert.Equal(ManagerSignatureFailure.UnsupportedAlgorithm, Verify(token));
    }

    [Theory]
    [InlineData(-59)]
    [InlineData(59)]
    [InlineData(-5 * 60 - 59)]
    public void ClockDifferenceWithinTolerance_IsAccepted(int issuedSecondsFromNow)
    {
        var token = _manager.Sign(Audience, "PUT", Target, Body, _now.AddSeconds(issuedSecondsFromNow));
        Assert.Equal(ManagerSignatureFailure.None, Verify(token));
    }

    [Theory]
    [InlineData(61)]
    [InlineData(-6 * 60 - 1)]
    public void ClockDifferenceBeyondTolerance_IsClockSkew(int issuedSecondsFromNow)
    {
        var token = _manager.Sign(Audience, "PUT", Target, Body, _now.AddSeconds(issuedSecondsFromNow));
        Assert.Equal(ManagerSignatureFailure.ClockSkew, Verify(token));
    }

    [Fact]
    public void OverlyLongLifetime_IsRejected()
    {
        var token = _manager.Sign(Audience, "PUT", Target, Body, _now, lifetime: TimeSpan.FromDays(1));
        Assert.Equal(ManagerSignatureFailure.MalformedToken, Verify(token));
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("a.b.c")]
    [InlineData("e30.e30.")]
    public void Garbage_DoesNotParse(string token)
    {
        Assert.False(ManagerSignatureVerifier.TryParse(token, out _));
    }

    [Fact]
    public void KeySet_OnlyP256KeysAreTaken()
    {
        var p256 = _manager.PublicKey(_manager.ActiveKid);
        var json = $$"""
            {"keys":[
              {"kid":"{{p256.Kid}}","kty":"EC","crv":"P-256","x":"{{p256.X}}","y":"{{p256.Y}}"},
              {"kid":"rsa","kty":"RSA","n":"abc","e":"AQAB"},
              {"kid":"p384","kty":"EC","crv":"P-384","x":"a","y":"b"}
            ]}
            """;

        var keys = ManagerKeyProvider.ParseKeys(json);

        Assert.NotNull(keys);
        Assert.Equal([p256.Kid], keys.Keys);
        Assert.Null(ManagerKeyProvider.ParseKeys("not json"));
        Assert.Null(ManagerKeyProvider.ParseKeys("{\"other\":1}"));
    }

    public void Dispose() => _manager.Dispose();
}
