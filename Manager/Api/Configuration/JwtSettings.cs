namespace Wookashi.FeatureSwitcher.Manager.Api.Configuration;

public sealed class JwtSettings
{
    public string SecretKey { get; set; } = string.Empty;
    public string Issuer { get; set; } = "FeatureSwitcher";
    public string Audience { get; set; } = "FeatureSwitcher";

    /// <summary>
    /// Lifetime of one token. Manager Web renews the token only while the user is active, so this is also
    /// how long a session survives without activity.
    /// </summary>
    public int ExpirationMinutes { get; set; } = 30;

    /// <summary>
    /// Longest a session can be kept alive by renewals, counted from login. 0 turns renewal off.
    /// </summary>
    public int MaxSessionMinutes { get; set; } = 720;
}
