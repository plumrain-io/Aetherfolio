using Aetherfolio.Core;

namespace Aetherfolio.Game;

public sealed record RetainerWithdrawalView(RetainerSnapshot Retainer,
    IReadOnlyList<StorageContainer> Bags, IReadOnlyDictionary<ItemKey, long> Counts)
{
    public IEnumerable<RetainerWithdrawalSlot> Slots => Retainer.Containers.SelectMany(c => c.Slots
        .Where(s => s.Item.HasValue && !s.Excluded && s.Quantity > 0)
        .Select(s => new RetainerWithdrawalSlot(s.Item!.Value, c.Container, s.Index, s.Quantity)));

    public long RetainerCount(ItemKey key) => Slots.Where(s => s.Item == key).Sum(s => s.Quantity);
}
