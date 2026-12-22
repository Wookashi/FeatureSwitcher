using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Wookashi.FeatureSwitcher.Node.Api.Security;

/// <summary>
/// Marks in Swagger the endpoints that require the Manager's signature, so a 401 from "Try it out" is
/// expected rather than a surprise. It reads the same metadata as <see cref="ManagerSignatureMiddleware"/>,
/// so the documentation cannot drift from the actual protection.
/// </summary>
internal sealed class ManagerSignatureOperationFilter : IOperationFilter
{
    internal const string Note =
        "**Requires the Manager's signature.** Only this node's Manager can call this endpoint, so a request " +
        "sent from here answers 401. To do it by hand, use the Manager's API: the same operation is under " +
        "`/api/nodes/{nodeId}/…` there, with roles and the audit log.";

    internal const string UnauthorizedDescription =
        "The request is not signed by this node's Manager.";

    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var isOpen = context.ApiDescription.ActionDescriptor.EndpointMetadata
            .OfType<AllowWithoutManagerSignatureMetadata>()
            .Any();
        if (isOpen)
        {
            return;
        }

        operation.Description = string.IsNullOrWhiteSpace(operation.Description)
            ? Note
            : Note + "\n\n" + operation.Description;
        operation.Responses ??= new OpenApiResponses();
        operation.Responses.TryAdd("401", new OpenApiResponse { Description = UnauthorizedDescription });
    }
}
