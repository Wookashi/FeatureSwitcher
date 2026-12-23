using Wookashi.FeatureSwitcher.Client.Abstraction;
using Wookashi.FeatureSwitcher.Client.Abstraction.Models;

namespace Wookashi.FeatureSwitcher.Client.Implementation;

/// <summary>
/// Default implementation of a feature state.
/// Use this class to define features that your application will check. Sealed since 2.0, so every
/// instance goes through its name checks; implement <see cref="IFeatureStateModel"/> for a custom type.
/// </summary>
/// <example>
/// <code>
/// var features = new List&lt;IFeatureStateModel&gt;
/// {
///     new FeatureStateModel("DarkMode", initialState: false,
///         description: "Dark theme for the storefront. When OFF: the light theme only."),
///     new FeatureStateModel("NewCheckout", initialState: true,
///         description: """
///             Replaces the legacy multi-step checkout with the single-page flow.
///
///             When OFF:
///             - customers are redirected to /checkout/legacy
///             - carts stay compatible with both flows
///             """,
///         links:
///         [
///             "https://jira.example.com/browse/SHOP-1423",
///             new("Rollout plan", "https://wiki.example.com/checkout/rollout"),
///         ]),
/// };
/// </code>
/// </example>
public sealed class FeatureStateModel : IFeatureStateModel, IFeatureDetails
{
    private string? _description;
    private IReadOnlyList<FeatureLink> _links = [];

    /// <summary>
    /// The unique name of this feature.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// The initial state of this feature (used when the node is unreachable).
    /// </summary>
    public bool InitialState { get; }

    /// <summary>
    /// The current cached state of this feature.
    /// Updated when the node is queried successfully.
    /// </summary>
    public bool CurrentLocalState { get; set; }

    /// <summary>
    /// Optional description shown in the Manager: what the feature does and what happens when it is
    /// switched off. Plain text with light formatting — a blank line starts a new paragraph, lines starting
    /// with <c>"- "</c> form a bullet list, <c>http(s)</c> URLs become links. A raw string literal
    /// (<c>"""…"""</c>) keeps it readable in code; indentation, line endings, trailing spaces and repeated
    /// blank lines are normalized.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The normalized description is longer than <see cref="FeatureDetailsLimits.MaxDescriptionLength"/>
    /// characters or contains control characters other than line breaks and tabs.
    /// </exception>
    public string? Description
    {
        get => _description;
        set
        {
            var normalized = FeatureDetailsValidator.NormalizeDescription(value);
            FeatureDetailsValidator.ValidateDescription(Name, normalized);
            _description = normalized;
        }
    }

    /// <summary>
    /// Optional links shown in the Manager, e.g. a ticket, documentation, runbook or dashboard. A URL string
    /// or <see cref="Uri"/> converts to a <see cref="FeatureLink"/> implicitly; use
    /// <c>new("Title", "https://…")</c> for a link with a title. Setting <c>null</c> clears the links.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// More than <see cref="FeatureDetailsLimits.MaxLinks"/> links, a <c>null</c> entry or the same URL twice.
    /// </exception>
    public IReadOnlyList<FeatureLink> Links
    {
        get => _links;
        set
        {
            FeatureDetailsValidator.ValidateLinks(Name, value);
            _links = value is null ? [] : value.ToArray();
        }
    }

    /// <summary>
    /// Whether the feature was created with <see cref="WithLegacyName"/>, so its name may be outside the
    /// required format.
    /// </summary>
    internal bool HasLegacyName { get; }

    /// <summary>
    /// Creates a new feature state.
    /// </summary>
    /// <param name="name">
    /// Unique name for this feature: at most <see cref="NameLimits.FormatMaxLength"/> characters, ASCII
    /// letters, digits, <c>_</c>, <c>-</c> and <c>.</c>, starting with a letter; see <see cref="NameLimits"/>.
    /// An existing flag whose name is outside this format can keep it through <see cref="WithLegacyName"/>.
    /// </param>
    /// <param name="initialState">
    /// State used when the current one is not available: when the feature is created on the Node, and when
    /// the application has not reached the Node since startup. Choose the value that is safe during a Node
    /// outage. Defaults to false/disabled.
    /// </param>
    /// <param name="description">
    /// What the feature does and what happens when it is switched off, shown in the Manager to whoever
    /// switches the flag; see <see cref="Description"/>. Keep the name short and put the meaning here. It can
    /// span several lines; a raw string literal (<c>"""…"""</c>) keeps it readable.
    /// </param>
    /// <param name="links">
    /// Links shown in the Manager, e.g. a ticket, documentation, runbook or dashboard; see <see cref="Links"/>.
    /// </param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="name"/> is outside the required format of <see cref="NameLimits"/>, or
    /// <paramref name="description"/> or <paramref name="links"/> break the limits of <see cref="Description"/>
    /// or <see cref="Links"/>.
    /// </exception>
    public FeatureStateModel(
        string name, bool initialState = false, string? description = null, IReadOnlyList<FeatureLink>? links = null)
        : this(name, initialState, legacyName: false, description, links)
    {
    }

    private FeatureStateModel(
        string name, bool initialState, bool legacyName, string? description, IReadOnlyList<FeatureLink>? links)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        NameValidator.ValidateRequired("Feature", name, nameof(name));
        if (!legacyName)
        {
            NameValidator.ValidateFormat("Feature", name, nameof(name), LegacyNames.FeatureHint);
        }

        HasLegacyName = legacyName;
        InitialState = initialState;
        CurrentLocalState = initialState;
        Description = description;
        Links = links!;
    }

    /// <summary>
    /// Creates a feature state for an existing flag whose name is outside the required format (longer than
    /// <see cref="NameLimits.FormatMaxLength"/> characters, with diacritics, spaces or other characters),
    /// so the flag keeps its name and its state on the Node. Every use is a compiler warning (CS0618) and the
    /// client logs these names at startup; rename the flag when you can — a renamed flag is a new flag on the
    /// Node, starting from its initial state. The limits that keep URLs working still apply: at most
    /// <see cref="NameLimits.LegacyMaxLength"/> characters, none of <c>/ \ ? # %</c> or control characters.
    /// </summary>
    /// <param name="name">The existing name of the flag.</param>
    /// <param name="initialState">See <see cref="FeatureStateModel(string, bool, string, IReadOnlyList{FeatureLink})"/>.</param>
    /// <param name="description">See <see cref="FeatureStateModel(string, bool, string, IReadOnlyList{FeatureLink})"/>.</param>
    /// <param name="links">See <see cref="FeatureStateModel(string, bool, string, IReadOnlyList{FeatureLink})"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is null.</exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="name"/> is empty, starts or ends with whitespace, is longer than
    /// <see cref="NameLimits.LegacyMaxLength"/> characters or contains characters that break URLs, or
    /// <paramref name="description"/> or <paramref name="links"/> break the limits of <see cref="Description"/>
    /// or <see cref="Links"/>.
    /// </exception>
    /// <example>
    /// <code>
    /// #pragma warning disable CS0618 // existing flag, rename when it is retired
    /// var feature = FeatureStateModel.WithLegacyName("New payment module for business customers", initialState: false);
    /// #pragma warning restore CS0618
    /// </code>
    /// </example>
    [Obsolete(LegacyNames.FeatureObsoleteMessage)]
    public static FeatureStateModel WithLegacyName(
        string name, bool initialState = false, string? description = null, IReadOnlyList<FeatureLink>? links = null) =>
        new(name, initialState, legacyName: true, description, links);
}
