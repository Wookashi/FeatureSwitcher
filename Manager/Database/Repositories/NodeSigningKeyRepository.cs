using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Dtos;
using Wookashi.FeatureSwitcher.Manager.Abstraction.Database.Repositories;
using Wookashi.FeatureSwitcher.Manager.Database.Entities;

namespace Wookashi.FeatureSwitcher.Manager.Database.Repositories;

internal sealed class NodeSigningKeyRepository : INodeSigningKeyRepository
{
    private readonly INodeDataContext _context;

    public NodeSigningKeyRepository(INodeDataContext context)
    {
        _context = context;
    }

    public List<NodeSigningKeyDto> GetAll()
    {
        return _context.NodeSigningKeys
            .OrderByDescending(k => k.CreatedAt)
            .ThenByDescending(k => k.Id)
            .AsEnumerable()
            .Select(k => new NodeSigningKeyDto(k.Kid, k.PrivateKey, k.CreatedAt, k.RetiredAt))
            .ToList();
    }

    public void AddKey(NodeSigningKeyDto newKey, DateTime retireOthersAt)
    {
        foreach (var active in _context.NodeSigningKeys.Where(k => k.RetiredAt == null))
        {
            active.RetiredAt = retireOthersAt;
        }

        _context.NodeSigningKeys.Add(new NodeSigningKeyEntity
        {
            Kid = newKey.Kid,
            PrivateKey = newKey.PrivateKeyPkcs8,
            CreatedAt = newKey.CreatedAt,
        });
        _context.SaveChanges();
    }

    public int DeleteKeysRetiredBefore(DateTime thresholdUtc)
    {
        var expired = _context.NodeSigningKeys
            .Where(k => k.RetiredAt != null && k.RetiredAt < thresholdUtc)
            .ToList();

        if (expired.Count == 0)
        {
            return 0;
        }

        _context.NodeSigningKeys.RemoveRange(expired);
        _context.SaveChanges();
        return expired.Count;
    }
}
