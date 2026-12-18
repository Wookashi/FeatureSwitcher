using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Dtos;

namespace Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Repositories;

public interface INodeSigningKeyRepository
{
    /// <summary>Returns all stored keys, newest first.</summary>
    List<NodeSigningKeyDto> GetAll();

    /// <summary>
    /// Stores <paramref name="newKey"/> and, in the same transaction, sets the retirement time of every
    /// key not retired yet to <paramref name="retireOthersAt"/> (which may lie in the future: the old
    /// key keeps signing until then).
    /// </summary>
    void AddKey(NodeSigningKeyDto newKey, DateTime retireOthersAt);

    /// <summary>Deletes keys retired before <paramref name="thresholdUtc"/>; returns how many were deleted.</summary>
    int DeleteKeysRetiredBefore(DateTime thresholdUtc);
}
