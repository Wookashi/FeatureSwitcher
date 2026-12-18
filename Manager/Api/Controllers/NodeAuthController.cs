using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Wookashi.FeatureSwitcher.Manager.Api.Services.NodeAuth;

namespace Wookashi.FeatureSwitcher.Manager.Api.Controllers;

/// <summary>
/// Publishes the public keys nodes verify the Manager's request signatures with (JWKS). Anonymous on
/// purpose: a node must be able to fetch the keys without any credentials, and they hold no secret.
/// </summary>
[ApiController]
[Route("api/node-auth")]
[AllowAnonymous]
internal class NodeAuthController : ControllerBase
{
    private readonly NodeSigningKeyService _keyService;

    public NodeAuthController(NodeSigningKeyService keyService)
    {
        _keyService = keyService;
    }

    [HttpGet("keys")]
    public ActionResult<JsonWebKeySetResponse> GetKeys()
    {
        // Ensures a key exists, so a node asking right after a fresh start never gets an empty set.
        _keyService.GetActiveKey();

        // Keys change on rotation; a cached copy in a proxy would make nodes miss the new key.
        Response.Headers.CacheControl = "no-store";

        var keys = _keyService.GetPublishedKeys()
            .Select(k => new JsonWebKeyResponse(k.Kid, k.X, k.Y))
            .ToList();
        return Ok(new JsonWebKeySetResponse(keys));
    }
}

internal sealed record JsonWebKeySetResponse(
    [property: JsonPropertyName("keys")] IReadOnlyList<JsonWebKeyResponse> Keys);

internal sealed record JsonWebKeyResponse(
    [property: JsonPropertyName("kid")] string Kid,
    [property: JsonPropertyName("x")] string X,
    [property: JsonPropertyName("y")] string Y)
{
    [JsonPropertyName("kty")] public string Kty => "EC";
    [JsonPropertyName("crv")] public string Crv => "P-256";
    [JsonPropertyName("alg")] public string Alg => "ES256";
    [JsonPropertyName("use")] public string Use => "sig";
}
