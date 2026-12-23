namespace Wookashi.FeatureSwitcher.Node.Abstraction.Infrastructure.Exceptions;

/// <summary>
/// Thrown when a state change targets an application-feature link in <c>NotInCode</c> status: the
/// application registered without the feature, so its state is fixed through that link (ADR 0011).
/// </summary>
public sealed class FeatureNotInCodeException(string message) : FeatureSwitcherException(message, 4);
