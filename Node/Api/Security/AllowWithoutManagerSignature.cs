namespace Wookashi.FeatureSwitcher.Node.Api.Security;

/// <summary>
/// Marks an endpoint that accepts requests without the Manager's signature. Every other endpoint of the
/// node requires it (see <see cref="ManagerSignatureMiddleware"/>), so a new endpoint is protected unless
/// it is opened here on purpose.
/// </summary>
internal sealed class AllowWithoutManagerSignatureMetadata;

internal static class AllowWithoutManagerSignatureExtensions
{
    /// <summary>
    /// Opens the endpoint to requests without the Manager's signature. Only for endpoints that client
    /// applications (the NuGet client) or probes call; the endpoint must also carry the "Client" tag
    /// unless it is a health check (enforced by NodeEndpointProtectionTests).
    /// </summary>
    public static TBuilder AllowWithoutManagerSignature<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new AllowWithoutManagerSignatureMetadata());
}
