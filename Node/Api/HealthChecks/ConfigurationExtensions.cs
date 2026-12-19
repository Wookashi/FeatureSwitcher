using System.Reflection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Wookashi.FeatureSwitcher.Node.Api.Security;

namespace Wookashi.FeatureSwitcher.Node.Api.HealthChecks;

internal static class ConfigurationExtensions
{
    internal static readonly string AppVersion =
        typeof(ConfigurationExtensions).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion?.Split('+')[0] ?? "unknown";

    internal static IServiceCollection AddHealthCheckElements(this IServiceCollection services)
    {
        services.AddHealthChecks()
                .AddCheck<ManagerHealthCheck>("Manager");
        return services;
    }

    public static IEndpointRouteBuilder UseHealthCheck(this IEndpointRouteBuilder endpoints,
        string nodeName, string nodeEnvironment, string nodeAddress)
    {
        var data = new Dictionary<string, object>
        {
            { "environment", nodeEnvironment },
            { "address", nodeAddress },
        };

        // Full report including dependencies (Manager) and whether the node requires the Manager's
        // signature. Used by the Manager UI to show node status, version and the unsigned-node mark.
        endpoints.MapHealthChecks("/health", new HealthCheckOptions
        {
            ResponseWriter = (context, report) => WriteReport(context, report, nodeName, data, includeSecurity: true),
        })
        .AllowWithoutManagerSignature();

        // Liveness: answers as long as the node process serves HTTP. The container HEALTHCHECK and
        // orchestrator probes call it every few seconds with a short timeout, and a failed probe can get a
        // working node restarted. Therefore it MUST stay instant and independent: no database, no Manager,
        // no network, no lock — only values already in memory. Anything that needs I/O (Manager
        // connectivity, the Manager signature mode) belongs in /health. NodeHealthEndpointTests enforce this.
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = _ => false,
            ResponseWriter = (context, report) => WriteReport(context, report, nodeName, data, includeSecurity: false),
        })
        .AllowWithoutManagerSignature();

        return endpoints;
    }

    private static Task WriteReport(HttpContext context, HealthReport report, string nodeName,
        Dictionary<string, object> data, bool includeSecurity)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var checks = report.Entries.Select(entry => new
        {
            name = entry.Key,
            status = entry.Value.Status.ToString(),
            description = entry.Value.Description,
            data = entry.Value.Data,
        });

        if (!includeSecurity)
        {
            return context.Response.WriteAsJsonAsync(new
            {
                name = nodeName,
                version = AppVersion,
                status = report.Status.ToString(),
                data,
                checks,
            });
        }

        return context.Response.WriteAsJsonAsync(new
        {
            name = nodeName,
            version = AppVersion,
            status = report.Status.ToString(),
            // Whether this node accepts only requests signed by its Manager; the Manager UI marks nodes
            // that don't. Absent in nodes older than request signing. May read the stored Manager mode
            // once after start, which is why it is not part of /health/live.
            managerSignatureRequired = context.RequestServices.GetRequiredService<ManagerKeyProvider>().IsSignatureRequired,
            data,
            checks,
        });
    }
}