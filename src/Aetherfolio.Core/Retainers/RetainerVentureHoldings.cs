namespace Aetherfolio.Core;

public sealed record RetainerVentureOwnerHolding(int Owner, long Quantity, int KnownPositionCount);
public sealed record RetainerVentureHolding(ItemKey Item, long Quantity,
    IReadOnlyList<RetainerVentureOwnerHolding> Owners, IReadOnlyList<ItemVentureSource> Sources);

/// <summary>Only joins this character's recorded retainer snapshots with static targeted-venture facts.</summary>
public static class RetainerVentureHoldings
{
    /// <summary>Keep a venture item only when it is present on the selected retainer and project that owner's quantity.</summary>
    public static IReadOnlyList<RetainerVentureHolding> ForOwner(IEnumerable<RetainerVentureHolding> holdings, int? owner)
    {
        if (owner is null)
            return Array.AsReadOnly(holdings.ToArray());
        var result = new List<RetainerVentureHolding>();
        foreach (var holding in holdings)
        {
            var selected = holding.Owners.FirstOrDefault(x => x.Owner == owner.Value);
            if (selected is not null)
                result.Add(holding with
                {
                    Quantity = selected.Quantity,
                    Owners = Array.AsReadOnly([selected])
                });
        }
        return Array.AsReadOnly(result.ToArray());
    }

    public static IReadOnlyList<RetainerVentureHolding> Build(IEnumerable<StorageContainer> storage,
        ItemKnowledgeIndex knowledge, CancellationToken cancellationToken = default)
    {
        var result = new List<RetainerVentureHolding>();
        foreach (var item in storage.Where(x => x.Source == "retainer" && x.Container != RetainerMarketSnapshot.ContainerId).SelectMany(x => x.Locations)
            .GroupBy(x => x.Item).OrderBy(x => x.Key.ItemId).ThenBy(x => x.Key.IsHQ))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sources = knowledge.Ventures(item.Key.ItemId);
            if (sources.Count == 0)
                continue;
            var owners = item.GroupBy(x => x.Owner).OrderBy(x => x.Key).Select(group =>
                new RetainerVentureOwnerHolding(group.Key, group.Sum(x => x.Quantity),
                    group.Count(x => x.PositionKind != SlotPositionKind.Unknown))).ToArray();
            result.Add(new(item.Key, owners.Sum(x => x.Quantity), Array.AsReadOnly(owners), sources));
        }
        return Array.AsReadOnly(result.ToArray());
    }
}
