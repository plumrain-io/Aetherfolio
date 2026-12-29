namespace Aetherfolio.Core;

public enum OrganizationMode
{
    Consolidate, FreeBag, ExistingStacks
}
public enum AllocationReason
{
    Included, Historical, Changed, Protected, Conflict, Duplicate, Unknown, NoTarget, Full, Partial,
    Transit, Split, Reserve, NoChange, Excluded, Demand, Rule
}

public sealed record OrganizationIntent(Guid Id, ItemKey Item, int StackSize, InventorySourceFilter Source,
    IReadOnlyList<InventoryStorageKey> Targets, long? Quantity = null, long? BagLimit = null,
    AllocationReason? Block = null, bool Explicit = false, bool AllowNew = true,
    InventoryStorageKey? From = null, StoragePreference Preference = StoragePreference.Ordered, bool PreferNet = false,
    StorageLocation? BoundSlot = null);
public sealed record StorageChange(StorageUsage Before, int Released)
{
    public int Occupied => Before.Occupied - Released;
    public int Empty => Before.Empty + Released;
}
public sealed record Allocation(Guid Id, InventoryStorageKey? Target, long Requested, long Moved,
    int BagReleased, int NetReleased, int TemporarySlots, int Shortage, int Splits,
    AllocationReason Reason, bool Historical, IReadOnlyList<InventoryStorageKey> Sources)
{
    public long Remaining => Requested - Moved;
    public long SourceLeft
    {
        get; init;
    }
    public int LocalReleased
    {
        get; init;
    }
    public int Transfers
    {
        get; init;
    }
    public bool HasChange => Moved > 0 || LocalReleased > 0;
    public bool Included => !Historical && Reason is AllocationReason.Included or AllocationReason.Partial;
}
public sealed record OrganizationSimulation(IReadOnlyList<StorageChange> Changes, IReadOnlyList<Allocation> Rows,
    int Retainers, int MissingSlots)
{
    public int BagReleased => Rows.Where(x => x.Included).Sum(x => x.BagReleased);
    public int NetReleased => Rows.Where(x => x.Included).Sum(x => x.NetReleased);
    public int Peak => Rows.Select(x => x.TemporarySlots).DefaultIfEmpty().Max();
}

/// <summary>只模拟最终占格；同一物品互斥意图先拦截。每个目标试算只持有该物品的局部副本。</summary>
public static class OrganizationSimulator
{
    private static readonly InventoryStorageKey Bag = new("current");
    private sealed record Stack(InventoryStorageKey Store, long Count, StorageLocation? Raw);
    private sealed record Trial(Allocation Row, Dictionary<InventoryStorageKey, int> Freed, long RemainingRoom, long BagSpent);

    public static OrganizationSimulation Run(IReadOnlyList<StorageContainer> storage, IEnumerable<int> roster,
        IReadOnlyList<OrganizationIntent> intents, OrganizationMode mode, CancellationToken token = default)
    {
        if (intents.Count > InventoryOrganizationChecklist.MaximumEntries || !Enum.IsDefined(mode))
            throw new InvalidDataException("Invalid organization plan.");
        var usage = InventoryCapacity.Calculate(storage, roster, token);
        var stores = usage.ToDictionary(x => x.Storage);
        var freed = usage.ToDictionary(x => x.Storage, _ => 0);
        var items = InventoryCapacity.PlanningStacks(storage)
            .ToLookup(x => x.Location.Item, x => new Stack(x.Store, x.Location.Quantity, x.Raw));
        var rows = new List<Allocation>();
        var visits = new HashSet<int>();
        var missing = 0;
        var grouped = intents.GroupBy(i => i.Item).ToDictionary(g => g.Key, g => g.ToArray());
        var seen = new HashSet<(ItemKey, InventorySourceFilter, InventoryStorageKey?, StorageLocation?)>();
        var spent = new Dictionary<ItemKey, long>();
        var headroom = new Dictionary<(ItemKey, InventoryStorageKey), long>();
        var changedBags = new HashSet<ItemKey>();
        // 历史试算不能为后续当前方案支付空位。两者共用接收余量，但历史释放只作提示。
        var available = usage.ToDictionary(x => x.Storage, x => x.Empty);
        foreach (var intent in intents.OrderByDescending(i => i.BoundSlot != null).ThenByDescending(i => i.Explicit))
        {
            token.ThrowIfCancellationRequested();
            var key = intent.Item;
            var stacks = items[key].ToArray();
            bool Selects(OrganizationIntent plan, InventoryStorageKey store) => InventoryCapacity.MatchesSource(store, plan.Source)
                && (plan.From == null || plan.From == store) && (mode == OrganizationMode.Consolidate || store == Bag);
            bool IsSource(InventoryStorageKey store) => Selects(intent, store);
            bool Includes(OrganizationIntent plan, Stack stack) => Selects(plan, stack.Store)
                && (plan.BoundSlot == null || plan.BoundSlot == stack.Raw);
            var sources = stacks.Where(x => Includes(intent, x)).OrderBy(x => x.Count).ToArray();
            var quantity = intent.Quantity ?? sources.Sum(x => x.Count);
            void Reject(AllocationReason reason) => rows.Add(new(intent.Id, null, quantity, 0, 0, 0, 0, 0, 0, reason, false, []));
            if (intent.Block is { } blocked)
            {
                Reject(blocked);
                continue;
            }
            if (intent.BoundSlot != null && (sources.Length != 1 || intent.From != sources[0].Store
                || !Known(sources[0].Store) || stores[sources[0].Store].Quality != DataQuality.Fresh))
            {
                Reject(AllocationReason.Changed);
                continue;
            }
            var siblings = grouped[key].Where(x => x.Block == null && x.Id != intent.Id).ToArray();
            bool Duplicate(OrganizationIntent other) => other.Source == intent.Source && other.From == intent.From && other.BoundSlot == intent.BoundSlot
                && other.Quantity == intent.Quantity && other.BagLimit == intent.BagLimit && other.AllowNew == intent.AllowNew
                && other.Preference == intent.Preference && other.PreferNet == intent.PreferNet && other.Targets.SequenceEqual(intent.Targets);
            // 来源必须真正互斥，且不能把另一条的接收仓再当来源。这样每个原始堆只会支出一次，
            // 多来源可以共用同一目标；接收余量则只在选定方案后扣减，失败试算不污染后续条目。
            if (siblings.Any(x => x.StackSize != intent.StackSize || !Duplicate(x)
                && (sources.Any(s => Includes(x, s) || x.Targets.Contains(s.Store))
                    || stacks.Any(s => Includes(x, s) && intent.Targets.Contains(s.Store)))))
            {
                Reject(AllocationReason.Conflict);
                continue;
            }
            if (intent.StackSize <= 0 || sources.Length == 0 || sources.Any(x => !Known(x.Store) || x.Count > intent.StackSize))
            {
                Reject(AllocationReason.Unknown);
                continue;
            }
            if (!seen.Add((key, intent.Source, intent.From, intent.BoundSlot)))
            {
                Reject(AllocationReason.Duplicate);
                continue;
            }

            // 各条绑定来源共用同品质随身/备料约束；冲突口径采用更严格的上限。
            var bagCeiling = grouped[key].Where(x => x.Block == null && Selects(x, Bag))
                .Select(x => x.BagLimit ?? long.MaxValue).DefaultIfEmpty(long.MaxValue).Min();
            Trial? best = null;
            var targets = intent.Targets.Distinct();
            if (intent.Preference == StoragePreference.Concentrate)
                targets = targets.OrderByDescending(t => stacks.Where(s => s.Store == t).Sum(x => x.Count));
            else if (intent.Preference == StoragePreference.FewMoves)
                targets = targets.OrderByDescending(t => stacks.Count(s => s.Store == t))
                    .ThenByDescending(t => stacks.Where(s => s.Store == t).Sum(x => intent.StackSize - x.Count));
            foreach (var target in targets)
            {
                if (!Known(target) || intent.BoundSlot != null && intent.From == target || mode != OrganizationMode.Consolidate && target == Bag
                    || stacks.Any(x => x.Store == target && x.Count > intent.StackSize))
                    continue;
                var trial = TryTarget(target);
                if (!intent.PreferNet && trial.Row.HasChange && trial.Row.Remaining == 0 && trial.Row.Shortage == 0)
                {
                    best = trial;
                    break;
                }
                if (best is null || Rank(trial.Row).CompareTo(Rank(best.Row)) > 0)
                    best = trial;
            }
            if (best is null)
            {
                Reject(AllocationReason.NoTarget);
                continue;
            }
            var row = best.Row;
            rows.Add(row);
            missing = Math.Max(missing, row.Shortage);
            if (row.Shortage != 0 || !row.HasChange)
                continue;
            spent[key] = checked(spent.GetValueOrDefault(key) + best.BagSpent);
            headroom[(key, row.Target!.Value)] = best.RemainingRoom;
            if (row.Target == Bag || row.Sources.Contains(Bag))
                changedBags.Add(key);
            foreach (var (store, delta) in best.Freed)
            {
                if (row.Included)
                    freed[store] += delta;
                available[store] += row.Included ? delta : Math.Min(0, delta);
                if (available[store] < 0 || freed[store] > stores[store].Occupied || -freed[store] > stores[store].Empty)
                    throw new InvalidDataException("Invalid simulated capacity.");
            }
            foreach (var store in row.Sources.Append(row.Target!.Value))
                if (store.Source == "retainer")
                    visits.Add(store.Owner);

            bool Known(InventoryStorageKey store) => stores.TryGetValue(store, out var u)
                && u.Unknown == 0 && u.Quality is DataQuality.Fresh or DataQuality.Stale;
            (int, int, bool, long) Rank(Allocation a) => (a.Shortage > 0 ? 0 : !a.HasChange ? -1 : a.Historical ? 1 : 2,
                intent.PreferNet ? a.NetReleased : 0, a.Remaining == 0, a.Moved);

            Trial TryTarget(InventoryStorageKey target)
            {
                var size = intent.StackSize;
                var existing = stacks.Where(s => s.Store == target).ToArray();
                var incoming = sources.Where(s => s.Store != target).ToArray();
                var sourceTotal = incoming.Sum(x => x.Count);
                var requested = intent.Quantity ?? sourceTotal;
                var bagLimit = Math.Max(0, bagCeiling - spent.GetValueOrDefault(key));
                long bagSpent = 0;
                if (!headroom.TryGetValue((key, target), out var room))
                    room = existing.Sum(x => size - x.Count);
                var newSlots = intent.AllowNew && mode != OrganizationMode.ExistingStacks ? available[target] : 0;
                var deltas = new Dictionary<InventoryStorageKey, int>();
                var used = new HashSet<InventoryStorageKey>();
                var historical = stores[target].Quality != DataQuality.Fresh;
                long moved = 0;
                var splits = 0;
                var transfers = 0;
                var peak = 0;
                var shortage = 0;
                var limited = false;
                // 原有堆的余量优先接收，只有剩余空间还能合出整格时才计同仓合并。
                var capacity = room + (long)newSlots * size;
                foreach (var source in incoming)
                {
                    if (moved >= requested || moved >= capacity)
                        break;
                    var amount = Math.Min(source.Count, Math.Min(requested - moved, capacity - moved));
                    if (source.Store == Bag)
                    {
                        limited |= amount > bagLimit;
                        amount = Math.Min(amount, bagLimit);
                        bagLimit -= amount;
                        bagSpent += amount;
                    }
                    if (amount == 0)
                        continue;
                    var split = amount < source.Count;
                    if (split)
                        splits++;
                    var transit = source.Store != Bag && target != Bag;
                    var needsBag = transit && (changedBags.Contains(key)
                        || !stacks.Any(s => s.Store == Bag && !IsSource(Bag) && size - s.Count >= amount));
                    transfers += transit ? 2 : 1;
                    var temp = (needsBag ? 1 : 0) + (split && source.Store == Bag ? 1 : 0);
                    var splitOutside = split && source.Store != Bag;
                    peak = Math.Max(peak, temp + (splitOutside ? 1 : 0));
                    shortage = Math.Max(shortage, Math.Max(0, temp - available[Bag])
                        + (splitOutside && available[source.Store] == 0 ? 1 : 0));
                    if (transit || temp != 0)
                        historical |= !Known(Bag) || stores[Bag].Quality != DataQuality.Fresh;
                    used.Add(source.Store);
                    historical |= stores[source.Store].Quality != DataQuality.Fresh;
                    if (!split)
                        deltas[source.Store] = deltas.GetValueOrDefault(source.Store) + 1;
                    moved += amount;
                }
                var opened = moved <= room ? 0 : (int)(1 + (moved - room - 1) / size);
                var local = mode == OrganizationMode.Consolidate && IsSource(target) && intent.Quantity == null
                    ? (int)(Math.Max(0, room - moved) / size) : 0;
                if (local > 0)
                    used.Add(target);
                deltas[target] = local - opened;
                var left = historical ? Math.Max(0, room - moved - (long)local * size)
                    : checked(room - moved + (long)(opened - local) * size);
                if (left < 0 || moved > sourceTotal || moved > requested)
                    throw new InvalidDataException("Invalid simulated transfer.");
                var reason = shortage > 0 ? splits > 0 ? AllocationReason.Split : AllocationReason.Transit
                    : moved == 0 && local == 0 ? limited ? AllocationReason.Reserve : requested == 0 ? AllocationReason.NoChange : AllocationReason.Full
                    : moved != requested ? AllocationReason.Partial
                    : historical ? AllocationReason.Historical : AllocationReason.Included;
                return new(new(intent.Id, target, requested, moved, deltas.GetValueOrDefault(Bag), deltas.Values.Sum(),
                    peak, shortage, splits, reason, historical, used.ToArray())
                {
                    SourceLeft = sourceTotal - moved,
                    LocalReleased = local,
                    Transfers = transfers
                }, deltas, left, bagSpent);
            }
        }
        return new(usage.Select(x => new StorageChange(x, freed[x.Storage])).ToArray(), rows.AsReadOnly(), visits.Count, missing);
    }
}
