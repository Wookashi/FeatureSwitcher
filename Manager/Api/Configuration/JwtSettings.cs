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

    /// <summary>24 hours. With renewal there is no reason for a longer token; a stolen one would live that long.</summary>
    internal const int MaxExpirationMinutes = 1_440;

    /// <summary>7 days: users log in at least once a week.</summary>
    internal const int MaxSessionLimitMinutes = 10_080;

    /// <summary>
    /// Problems that would stop logins from working, described for the operator. Empty when the settings are usable.
    /// </summary>
    internal IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (ExpirationMinutes is < 1 or > MaxExpirationMinutes)
        {
            errors.Add($"Jwt__ExpirationMinutes is {ExpirationMinutes}, but must be between 1 and {MaxExpirationMinutes} (24 hours). " +
                       "Tokens are renewed while the user is active, so a longer lifetime only keeps a stolen token valid longer. Default: 30.");
        }

        if (MaxSessionMinutes is < 0 or > MaxSessionLimitMinutes)
        {
            errors.Add($"Jwt__MaxSessionMinutes is {MaxSessionMinutes}, but must be between 0 and {MaxSessionLimitMinutes} (7 days). " +
                       "Use 0 to turn session renewal off. Default: 720.");
        }

        return errors;
    }
}
