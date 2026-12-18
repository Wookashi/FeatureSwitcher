using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;

namespace Wookashi.FeatureSwitcher.Node.Abstraction.Database.Repositories;

public interface IManagerTrustRepository
{
    /// <summary>Returns the stored state, or null when nothing was stored yet.</summary>
    ManagerTrustDto? Load();

    /// <summary>Replaces the stored mode and keys in one transaction.</summary>
    void Save(ManagerTrustDto trust);
}
