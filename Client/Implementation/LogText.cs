namespace Wookashi.FeatureSwitcher.Client.Implementation;

/// <summary>Helpers for putting exception texts into log messages.</summary>
internal static class LogText
{
    /// <summary>
    /// The exception message without its closing full stop, for templates that continue the sentence after it
    /// ("...: {Reason}. Next ..."); otherwise the log shows two full stops.
    /// </summary>
    internal static string Reason(Exception ex) => ex.Message.TrimEnd().TrimEnd('.');
}
