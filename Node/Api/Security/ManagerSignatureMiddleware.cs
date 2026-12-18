using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.Extensions.Options;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Node.Api.Configuration;

namespace Wookashi.FeatureSwitcher.Node.Api.Security;

/// <summary>
/// Requires a valid Manager signature on every endpoint tagged <see cref="ManagerTag"/> (the
/// endpoints only the Manager calls). Client endpoints and the health check are not touched.
/// <para>
/// Runs as middleware, not as an endpoint filter, because filters run after model binding has read the
/// body, and the signature covers the body hash.
/// </para>
/// </summary>
internal sealed class ManagerSignatureMiddleware
{
    internal const string ManagerTag = "Manager";
    internal const string ClockSkewError = "clock_skew";

    /// <summary>Manager requests carry tiny JSON bodies; anything larger is not one of them.</summary>
    internal const int MaxBodyBytes = 64 * 1024;

    private readonly RequestDelegate _next;
    private readonly ManagerKeyProvider _keys;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ManagerSignatureMiddleware> _logger;
    private readonly string? _nodeName;

    public ManagerSignatureMiddleware(
        RequestDelegate next,
        ManagerKeyProvider keys,
        IOptions<NodeConfiguration> nodeConfiguration,
        TimeProvider timeProvider,
        ILogger<ManagerSignatureMiddleware> logger)
    {
        _next = next;
        _keys = keys;
        _timeProvider = timeProvider;
        _logger = logger;
        _nodeName = nodeConfiguration.Value.Name;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsManagerEndpoint(context.GetEndpoint()) || !_keys.IsVerificationEnabled)
        {
            await _next(context);
            return;
        }

        var failure = await CheckAsync(context);
        if (failure == ManagerSignatureFailure.None)
        {
            await _next(context);
            return;
        }

        await RejectAsync(context, failure);
    }

    private async Task<ManagerSignatureFailure> CheckAsync(HttpContext context)
    {
        var token = GetBearerToken(context.Request);
        if (token is null)
        {
            // Only a Manager that predates signing sends no token; accept it while that is the case.
            var mode = await _keys.GetModeForUnsignedRequestAsync();
            return mode == ManagerSignatureMode.Legacy ? ManagerSignatureFailure.None : ManagerSignatureFailure.MissingToken;
        }

        if (!ManagerSignatureVerifier.TryParse(token, out var parsed))
        {
            return ManagerSignatureFailure.MalformedToken;
        }

        if (parsed.Alg != "ES256")
        {
            return ManagerSignatureFailure.UnsupportedAlgorithm;
        }

        var key = await _keys.FindKeyAsync(parsed.Kid);
        if (key is null)
        {
            return ManagerSignatureFailure.UnknownKey;
        }

        var body = await ReadBodyAsync(context.Request);
        if (body is null)
        {
            return ManagerSignatureFailure.WrongRequest;
        }

        return ManagerSignatureVerifier.Verify(
            parsed, key, _nodeName ?? string.Empty, context.Request.Method, GetRelativeTarget(context), body, _timeProvider.GetUtcNow());
    }

    private async Task RejectAsync(HttpContext context, ManagerSignatureFailure failure)
    {
        var reason = failure == ManagerSignatureFailure.ClockSkew ? ClockSkewError : failure.ToString();
        _logger.LogWarning("Rejected {Method} {Path} from {RemoteIp}: Manager signature check failed ({Reason})",
            context.Request.Method, context.Request.Path, context.Connection.RemoteIpAddress, reason);

        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.Headers.WWWAuthenticate = $"Bearer error=\"invalid_token\", error_description=\"{reason}\"";
        // The Manager corrects its clock from this header after a clock_skew rejection.
        context.Response.Headers.Date = _timeProvider.GetUtcNow().ToString("R");
        await Results.Problem(
                title: "Manager signature required",
                detail: $"The request is not signed by this node's Manager ({reason}).",
                statusCode: StatusCodes.Status401Unauthorized)
            .ExecuteAsync(context);
    }

    internal static bool IsManagerEndpoint(Endpoint? endpoint) =>
        endpoint?.Metadata.GetOrderedMetadata<ITagsMetadata>()
            .Any(m => m.Tags.Contains(ManagerTag, StringComparer.Ordinal)) == true;

    private static string? GetBearerToken(HttpRequest request)
    {
        if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization.ToString(), out var header)
            || !string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(header.Parameter))
        {
            return null;
        }

        return header.Parameter;
    }

    /// <summary>Reads the body for hashing and rewinds it for model binding; null when it is too large.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request)
    {
        if (request.ContentLength > MaxBodyBytes)
        {
            return null;
        }

        request.EnableBuffering(MaxBodyBytes);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await request.Body.ReadAsync(chunk, request.HttpContext.RequestAborted)) > 0)
        {
            if (buffer.Length + read > MaxBodyBytes)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        request.Body.Position = 0;
        return buffer.ToArray();
    }

    /// <summary>
    /// The request target as received (escaped path and query) without the node's path base and
    /// without a leading slash — what the Manager signed as <c>htu</c>.
    /// </summary>
    internal static string GetRelativeTarget(HttpContext context)
    {
        var raw = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(raw))
        {
            raw = context.Request.PathBase.ToUriComponent() + context.Request.Path.ToUriComponent() + context.Request.QueryString.ToUriComponent();
        }
        else if (Uri.TryCreate(raw, UriKind.Absolute, out var absolute) && absolute.Scheme is "http" or "https")
        {
            // Absolute-form request target (sent to proxies); keep only its path and query.
            raw = absolute.PathAndQuery;
        }

        var pathBase = context.Request.PathBase.ToUriComponent();
        if (pathBase.Length > 0 && raw.StartsWith(pathBase, StringComparison.OrdinalIgnoreCase))
        {
            raw = raw[pathBase.Length..];
        }

        return raw.TrimStart('/');
    }
}

internal static class ManagerSignatureExtensions
{
    public static IApplicationBuilder UseManagerSignature(this IApplicationBuilder app) =>
        app.UseMiddleware<ManagerSignatureMiddleware>();
}
