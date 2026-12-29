namespace Aetherfolio.Core;

/// <summary>当前角色会话内的人工核对清单。完成只来自用户勾选；快照变化不自动判定完成。</summary>
public sealed class InventoryOrganizationChecklist
{
    public const int MaximumEntries = 200;
    private readonly List<InventoryOrganizationEntry> entries = [];
    public IReadOnlyList<InventoryOrganizationEntry> Entries
    {
        get;
    }
    public long Revision
    {
        get; private set;
    }
    public InventoryOrganizationChecklist() => Entries = entries.AsReadOnly();
    public InventoryOrganizationEntry? Find(ItemKey item, InventorySourceFilter source, InventoryOptimizationRule rule)
        => entries.FirstOrDefault(x => x.Row.Key == item && x.Query.Source == source && x.Query.Rule == rule);
    public bool Add(InventoryOptimizationRow row, InventoryOptimizationQuery query, IEnumerable<StorageContainer> storage, DateTimeOffset now, long craftsRevision = 0)
    {
        if (entries.Any(x => x.Row.Key == row.Key && x.Query.Source == query.Source && x.Query.Rule == query.Rule))
            return false;
        if (entries.Count >= MaximumEntries)
            throw new InvalidOperationException("Organization checklist is full.");
        entries.Add(new(row, query, storage, now, Changed)
        {
            CraftsRevision = craftsRevision
        });
        Changed();
        return true;
    }
    public void Remove(Guid id)
    {
        var entry = entries.FirstOrDefault(x => x.Id == id);
        if (entry is null)
            return;
        entry.Detach();
        entries.Remove(entry);
        Changed();
    }

    public void ClearCompleted()
    {
        foreach (var entry in entries)
        {
            if (entry.Completed)
                entry.Detach();
        }
        if (entries.RemoveAll(x => x.Completed) > 0)
            Changed();
    }

    public void Clear()
    {
        if (entries.Count == 0)
            return;
        foreach (var entry in entries)
            entry.Detach();
        entries.Clear();
        Changed();
    }

    private void Changed() => Revision++;
}

public sealed class InventoryOrganizationEntry
{
    private sealed record Evidence(string Source, int Owner, uint Container, int Capacity, bool Complete,
        DataQuality Quality, SlotPositionKind Kind, StorageSlot[] Slots);
    private readonly Evidence[] evidence;
    private Action? changed;
    private bool completed;
    public long CraftsRevision
    {
        get; init;
    }
    public long? Requested
    {
        get; private set;
    }
    public InventoryStorageKey? Destination
    {
        get; private set;
    }
    public InventoryStorageKey? Origin
    {
        get; private set;
    }

    public StorageLocation? BoundSlot
    {
        get; private set;
    }
    public IReadOnlyList<(InventoryStorageKey Store, StorageLocation Raw)> RawSlots
    {
        get;
    }

    public void Specify(long? quantity, InventoryStorageKey? destination, InventoryStorageKey? origin, StorageLocation? slot = null)
    {
        if (quantity <= 0 || quantity > Row.Quantity)
            throw new ArgumentOutOfRangeException(nameof(quantity));
        if (slot != null && (origin == null || !RawSlots.Contains((origin.Value, slot))))
            throw new ArgumentException("Unverified source slot.", nameof(slot));
        if (Requested == quantity && Destination == destination && Origin == origin && BoundSlot == slot)
            return;
        (Requested, Destination, Origin, BoundSlot) = (quantity, destination, origin, slot);
        changed?.Invoke();
    }
    public Guid Id { get; } = Guid.NewGuid();
    public InventoryOptimizationRow Row
    {
        get;
    }
    public InventoryOptimizationQuery Query
    {
        get;
    }
    public DateTimeOffset CreatedAt
    {
        get;
    }
    public bool Completed
    {
        get => completed;
        set
        {
            if (completed == value)
                return;
            completed = value;
            changed?.Invoke();
        }
    }

    internal InventoryOrganizationEntry(InventoryOptimizationRow row, InventoryOptimizationQuery query,
        IEnumerable<StorageContainer> storage, DateTimeOffset now, Action changed)
    {
        this.changed = changed;
        Row = row with
        {
            Locations = Array.AsReadOnly(row.Locations.ToArray())
        };
        Query = query;
        CreatedAt = now;
        var containers = storage.ToArray();
        evidence = Capture(containers);
        var complete = containers.Where(c => InventoryCapacity.StorageKey(c) is { } key && InventoryCapacity.MatchesSource(key, query.Source))
            .GroupBy(c => InventoryCapacity.StorageKey(c)!.Value)
            .Where(g => g.All(c => c.IsComplete && c.Quality == DataQuality.Fresh && InventoryCapacity.ValidCapacity(c))
                && g.Sum(c => c.Capacity) == (g.Key.Source == "current" ? 140 : g.Key.Source == "retainer" ? 175 : 70))
            .Select(g => g.Key).ToHashSet();
        RawSlots = Array.AsReadOnly(InventoryCapacity.PlanningStacks(containers)
            .Where(x => x.Raw?.Item == row.Key && complete.Contains(x.Store) && Row.Locations.Contains(x.Location))
            .Select(x => (x.Store, x.Raw!)).ToArray());
    }

    internal void Detach() => changed = null;

    public bool NeedsReview(IEnumerable<StorageContainer> storage, PersonalData personal)
    {
        var policy = personal.Items.FirstOrDefault(x => x.Item == Row.Key);
        if ((policy?.IsProtected ?? false) != Row.Protected || (policy?.RetainQuantity ?? 0) != Row.RetainQuantity)
            return true;
        if (policy is not null && Query.ExcludedTagIds is { Count: > 0 } excluded
            && personal.TagDefinitions.Any(tag => excluded.Contains(tag.Id)
                && policy.Tags.Contains(tag.Name, StringComparer.OrdinalIgnoreCase)))
            return true;
        var current = Capture(storage);
        return current.Length != evidence.Length || current.Where((x, index) =>
        {
            var old = evidence[index];
            return x.Source != old.Source || x.Owner != old.Owner || x.Container != old.Container || x.Capacity != old.Capacity
                || x.Complete != old.Complete || x.Quality != old.Quality || x.Kind != old.Kind || !x.Slots.SequenceEqual(old.Slots);
        }).Any();
    }

    private Evidence[] Capture(IEnumerable<StorageContainer> storage)
        => storage.Where(c => InventoryCapacity.StorageKey(c) is { } key && InventoryCapacity.MatchesSource(key, Query.Source))
            .OrderBy(c => c.Source, StringComparer.Ordinal).ThenBy(c => c.Owner).ThenBy(c => c.Container)
            .Select(c => new Evidence(c.Source, c.Owner, c.Container, c.Capacity, c.IsComplete, c.Quality, c.PositionKind,
                // 接收处的其他物品会影响空位；其他处只跟踪本清单物品，避免无关移动使整张清单失效。
                c.Slots.Where(s => s.Item == Row.Key || InventoryCapacity.StorageKey(c) == Row.Consolidation?.Target).ToArray())).ToArray();
}
