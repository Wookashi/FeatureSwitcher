namespace Wookashi.FeatureSwitcher.Node.Api.Configuration;

internal sealed class ManagerSettings
{
    public string? Url { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }

    /// <summary>
    /// Accept requests without the Manager's signature from a Manager that does not sign them (versions
    /// before request signing). Off by default: then only signed Manager requests are accepted. Turn it on
    /// only for the time it takes to upgrade such a Manager; as soon as the node sees the Manager signing,
    /// unsigned requests are refused again.
    /// </summary>
    public bool AllowUnsignedRequestsUntilManagerSigns { get; set; }
}