namespace Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;

/// <summary>
/// Result of a state synchronization: the states found, and the features that were hidden as not in
/// code and are shown again because the application named them (ADR 0011).
/// </summary>
public sealed class FeatureStatesDto(Dictionary<string, bool> states, IReadOnlyList<string> restoredFromNotInCode)
{
    public Dictionary<string, bool> States { get; } = states;
    public IReadOnlyList<string> RestoredFromNotInCode { get; } = restoredFromNotInCode;
}
