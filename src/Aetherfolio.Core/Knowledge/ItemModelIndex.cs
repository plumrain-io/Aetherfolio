namespace Aetherfolio.Core;

public readonly record struct ItemModelIdentity(ulong Main, ulong Sub, uint SlotCategory);
public readonly record struct ItemModelEntry(uint ItemId, ItemModelIdentity Model);

/// <summary>完整主/副模型标识及装备部位相同，不代表材质、染色或种族外观等价。</summary>
public sealed class ItemModelIndex
{
    private readonly Dictionary<uint, IReadOnlyList<uint>> matches;
    public int ItemCount => matches.Count;
    public int GroupCount
    {
        get;
    }
    public IReadOnlyList<uint> Read(uint id) => matches.GetValueOrDefault(id) ?? [];

    public ItemModelIndex(IEnumerable<ItemModelEntry> entries, CancellationToken token = default)
    {
        var groups = new Dictionary<ItemModelIdentity, List<uint>>();
        var seen = new HashSet<uint>();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.ItemId == 0 || entry.Model.Main == 0 || entry.Model.SlotCategory == 0)
                continue;
            if (!seen.Add(entry.ItemId) || seen.Count > 100_000)
                throw new InvalidDataException("Invalid item model catalog.");
            if (!groups.TryGetValue(entry.Model, out var group))
                groups.Add(entry.Model, group = []);
            group.Add(entry.ItemId);
        }
        matches = [];
        foreach (var group in groups.Values.Where(x => x.Count > 1))
        {
            token.ThrowIfCancellationRequested();
            group.Sort();
            var frozen = Array.AsReadOnly(group.ToArray());
            foreach (var id in group)
                matches.Add(id, frozen);
            GroupCount++;
        }
    }
}
