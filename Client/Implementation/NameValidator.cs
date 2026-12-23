using System.Text.RegularExpressions;
using Wookashi.FeatureSwitcher.Client.Abstraction.Models;

namespace Wookashi.FeatureSwitcher.Client.Implementation;

/// <summary>
/// Checks feature and application names against <see cref="NameLimits"/>.
/// </summary>
internal static class NameValidator
{
    private static readonly char[] ForbiddenCharacters = ['/', '\\', '?', '#', '%'];

    private static readonly Regex RecommendedFormat = new("^[A-Za-z][A-Za-z0-9_.-]*$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Throws <see cref="ArgumentException"/> for names that cannot work: empty, with leading or trailing
    /// whitespace, longer than <see cref="NameLimits.LegacyMaxLength"/>, or with characters that break URLs.
    /// </summary>
    /// <param name="kind">"Feature" or "Application", for the message.</param>
    /// <param name="name">The name to check.</param>
    /// <param name="paramName">Parameter name reported in the exception.</param>
    internal static void ValidateRequired(string kind, string name, string paramName)
    {
        if (name.Trim().Length == 0)
        {
            throw new ArgumentException($"{kind} name must not be empty.", paramName);
        }

        if (name.Trim().Length != name.Length)
        {
            throw new ArgumentException($"{kind} name '{name}' must not start or end with whitespace.", paramName);
        }

        if (name.Length > NameLimits.LegacyMaxLength)
        {
            throw new ArgumentException(
                $"{kind} name '{Shorten(name)}' is {name.Length} characters long, the limit is {NameLimits.LegacyMaxLength} " +
                $"(required for new names: at most {NameLimits.FormatMaxLength}). Put details in the feature description instead.",
                paramName);
        }

        var invalid = name.FirstOrDefault(c => char.IsControl(c) || ForbiddenCharacters.Contains(c));
        if (invalid != default)
        {
            var shown = char.IsControl(invalid) ? $"control character U+{(int)invalid:X4}" : $"'{invalid}'";
            throw new ArgumentException(
                $"{kind} name '{name}' contains {shown}, which breaks the Node's URLs. " +
                "Use letters, digits, '_', '-' and '.'.",
                paramName);
        }
    }

    /// <summary>
    /// Throws <see cref="ArgumentException"/> for names outside the required format: longer than
    /// <see cref="NameLimits.FormatMaxLength"/>, or not made of ASCII letters, digits, <c>_</c>,
    /// <c>-</c> and <c>.</c> starting with a letter. Existing flags keep such names only through the
    /// explicit legacy-name exception, which <paramref name="legacyHint"/> describes.
    /// </summary>
    /// <param name="kind">"Feature" or "Application", for the message.</param>
    /// <param name="name">The name to check; it already passed <see cref="ValidateRequired"/>.</param>
    /// <param name="paramName">Parameter name reported in the exception.</param>
    /// <param name="legacyHint">How to keep the name of an existing flag or application.</param>
    internal static void ValidateFormat(string kind, string name, string paramName, string legacyHint)
    {
        if (FormatProblem(name) is not { } problem)
        {
            return;
        }

        throw new ArgumentException(
            $"{kind} name '{Shorten(name)}' doesn't follow the required format ({problem}): {FormatDescription}. " +
            $"Use a shorter name and put details in the feature description" +
            (kind == "Feature" ? ", e.g. new FeatureStateModel(\"NewCheckout\", description: \"Single-page checkout. When OFF: the old multi-step flow.\")" : "") +
            $". {legacyHint}",
            paramName);
    }

    /// <summary>
    /// The required format, for messages.
    /// </summary>
    internal static readonly string FormatDescription =
        $"at most {NameLimits.FormatMaxLength} characters, ASCII letters, digits, '_', '-' and '.', starting with a letter";

    /// <summary>
    /// Why the name does not follow the required format, or <c>null</c> when it does.
    /// </summary>
    internal static string? FormatProblem(string name)
    {
        var problems = new List<string>();
        if (name.Length > NameLimits.FormatMaxLength)
        {
            problems.Add($"{name.Length} characters");
        }

        if (!RecommendedFormat.IsMatch(name))
        {
            var unexpected = name.FirstOrDefault(c => !(c < 128 && (char.IsLetterOrDigit(c) || c is '_' or '-' or '.')));
            problems.Add(unexpected != default
                ? $"contains '{unexpected}'"
                : "does not start with a letter");
        }

        return problems.Count == 0 ? null : string.Join(", ", problems);
    }

    private static string Shorten(string value) => value.Length <= 60 ? value : value.Substring(0, 57) + "...";
}
