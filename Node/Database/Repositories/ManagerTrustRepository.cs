using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Node.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Node.Database.Entities;

namespace Wookashi.FeatureSwitcher.Node.Database.Repositories;

internal sealed class ManagerTrustRepository : IManagerTrustRepository
{
    internal const string ModeKey = "ManagerSignatureMode";

    private readonly IFeaturesDataContext _context;

    public ManagerTrustRepository(IFeaturesDataContext context)
    {
        _context = context;
    }

    public ManagerTrustDto? Load()
    {
        var modeSetting = _context.NodeSettings.SingleOrDefault(s => s.Key == ModeKey);
        if (modeSetting is null || !Enum.TryParse<ManagerSignatureMode>(modeSetting.Value, out var mode))
        {
            return null;
        }

        var keys = _context.ManagerSigningKeys
            .Select(k => new ManagerPublicKeyDto(k.Kid, k.X, k.Y))
            .ToList();
        return new ManagerTrustDto(mode, keys, modeSetting.UpdatedAt);
    }

    public void Save(ManagerTrustDto trust)
    {
        _context.ManagerSigningKeys.RemoveRange(_context.ManagerSigningKeys.ToList());
        foreach (var key in trust.Keys)
        {
            _context.ManagerSigningKeys.Add(new ManagerSigningKeyEntity
            {
                Kid = key.Kid,
                X = key.X,
                Y = key.Y,
                FetchedAt = trust.UpdatedAt,
            });
        }

        var modeSetting = _context.NodeSettings.SingleOrDefault(s => s.Key == ModeKey);
        if (modeSetting is null)
        {
            _context.NodeSettings.Add(new NodeSettingEntity
            {
                Key = ModeKey,
                Value = trust.Mode.ToString(),
                UpdatedAt = trust.UpdatedAt,
            });
        }
        else
        {
            modeSetting.Value = trust.Mode.ToString();
            modeSetting.UpdatedAt = trust.UpdatedAt;
        }

        // One SaveChanges = one transaction: the keys and the mode never disagree on disk.
        _context.SaveChanges();
    }
}
