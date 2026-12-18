using System.Text.Json.Serialization;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Wookashi.FeatureSwitcher.Manager.Api.Models;

public sealed class NodeHealthResponse
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public HealthStatus Status { get; set; } = HealthStatus.Unhealthy;
    public string? Version { get; set; }

    /// <summary>
    /// Whether the node accepts only requests signed by the Manager. Null for nodes older than request
    /// signing (they don't report it and accept unsigned requests).
    /// </summary>
    public bool? ManagerSignatureRequired { get; set; }
}