using System.Text;

namespace Wookashi.FeatureSwitcher.Node.Api.Services;

/// <summary>
/// The names the node accepts for applications and features. Mirrors the hard rules of the client's
/// <c>NameValidator</c> (Client/Implementation/NameValidator.cs) except the length limit: names that
/// cannot work in the node's URLs are refused, long names are still accepted and only logged (see
/// <see cref="FeatureService.NamesOverRecommendedLength"/>). Keep both in sync.
/// </summary>
internal static class NameRules
{
    private static readonly char[] ForbiddenCharacters = ['/', '\\', '?', '#', '%'];

    internal const string AllowedHint = "use letters, digits, '_', '-' and '.'";

    /// <summary>Why the name cannot be used, phrased to follow "the name …", or null when it is fine.</summary>
    internal static string? WhyInvalid(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "is empty";
        }

        if (name.Trim().Length != name.Length)
        {
            return "starts or ends with whitespace";
        }

        var invalid = name.FirstOrDefault(c => char.IsControl(c) || ForbiddenCharacters.Contains(c));
        if (invalid != default)
        {
            return char.IsControl(invalid)
                ? $"contains the control character U+{(int)invalid:X4}, which breaks the node's URLs"
                : $"contains '{invalid}', which breaks the node's URLs";
        }

        return null;
    }

    /// <summary>The name as it can be safely written to a log line: control characters shown as \uXXXX.</summary>
    internal static string ForLog(string? name)
    {
        if (name is null)
        {
            return "(none)";
        }

        var builder = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            builder.Append(char.IsControl(c) ? $"\\u{(int)c:X4}" : c.ToString());
        }

        return builder.ToString();
    }
}
