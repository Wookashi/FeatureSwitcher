namespace Wookashi.FeatureSwitcher.Node.Database.Entities;

public enum EntityStatus
{
    Active = 0,
    PendingDeletion = 1,

    /// <summary>
    /// Application-feature links only: the application registered without this feature, so it is
    /// probably no longer in its code (ADR 0011). The link is hidden from the Manager's feature view and
    /// its state cannot be changed through it, but the application can still read the flag; a read, a
    /// state synchronization or a registration that names the feature makes it Active again. Nothing is
    /// deleted: after the stale period the sweep marks it PendingDeletion like an unused Active link.
    /// </summary>
    NotInCode = 2,
}
