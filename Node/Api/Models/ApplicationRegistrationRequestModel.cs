namespace Wookashi.FeatureSwitcher.Node.Api.Models;

internal sealed class ApplicationRegistrationRequestModel
{
    public string AppName { get; set; } = string.Empty;
    public string Environment { get; set; } = string.Empty;
    /// <summary>
    /// The application's features; <c>null</c> when the request has none, which registers nothing and
    /// hides nothing (an empty list hides every feature the application registered before, ADR 0011).
    /// </summary>
    public List<RegisterFeatureStateModel>? Features { get; set; }
}