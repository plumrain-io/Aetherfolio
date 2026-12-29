using System.Text.Json;

namespace Aetherfolio.Core;

public enum RetainerCaptureState
{
    Unknown, Waiting, Stabilizing, Captured, Unavailable, Error
}

/// <summary>雇员缓存加载失败的脱敏分类；不暴露原始异常文本、文件路径或角色身份。</summary>
public enum RetainerCacheFailureCode
{
    InvalidJson,
    FutureSchema,
    ScopeMismatch,
    OwnerList,
    Container,
    Position,
    Snapshot,
    Generation,
    Unknown
}

public sealed record RetainerCacheFailure(RetainerCacheFailureCode Code, bool RequiresReset);

/// <summary>最近一次真实物品栏格位样本；可能早于当前数量样本，仅作为历史展示。</summary>
public sealed class RetainerPositionHistory
{
    public DateTimeOffset CapturedAt
    {
        get;
    }
    public IReadOnlyList<StorageContainer> Containers
    {
        get;
    }
    public IReadOnlyList<InventorySlotAddress>? Order
    {
        get;
    }
    public RetainerPositionHistory(DateTimeOffset capturedAt, IEnumerable<StorageContainer> containers,
        IEnumerable<InventorySlotAddress>? order)
    {
        var frozen = containers.OrderBy(x => x.Container).ToArray();
        if (capturedAt == default || frozen.Length != 8
            || !frozen.Select(x => x.Container).SequenceEqual(Enumerable.Range(10000, 7).Select(x => (uint)x).Append(12001u))
            || frozen.Any(x => x.Source != "retainer" || x.Owner != 0 || !x.IsComplete || x.PositionKind != SlotPositionKind.Storage
                || x.Capacity != (x.Container == 12001 ? 18 : 25) || x.Slots.Count != x.Capacity))
            throw new InvalidDataException("Invalid historical retainer positions.");
        var mapping = order?.ToArray();
        if (mapping is not null && (mapping.Length != 175 || mapping.Any(x => x.Page is < 0 or > 6 || x.Slot is < 0 or > 24)
            || mapping.Distinct().Count() != 175))
            throw new InvalidDataException("Invalid historical retainer order.");
        CapturedAt = capturedAt;
        Containers = Array.AsReadOnly(frozen.Select(x => new StorageContainer("retainer", 0, x.Container, x.Capacity,
            DataQuality.Stale, true, SlotPositionKind.Storage, x.Slots)).ToArray());
        Order = mapping is null ? null : Array.AsReadOnly(mapping);
    }
    public IReadOnlyList<StorageContainer> Present(int alias)
    {
        if (alias < 1)
            throw new ArgumentOutOfRangeException(nameof(alias));
        if (Order is null)
            return Array.AsReadOnly(Containers.Select(x => new StorageContainer("retainer", alias, x.Container,
            x.Capacity, DataQuality.Stale, true, SlotPositionKind.Storage, x.Slots)).ToArray());
        var bags = Enumerable.Range(0, 5).Select(page => new StorageContainer("retainer", alias, (uint)(10000 + page),
            35, DataQuality.Stale, true, SlotPositionKind.Display, Enumerable.Range(0, 35).Select(slot =>
            {
                var source = Order[page * 35 + slot];
                return Containers[source.Page].Slots[source.Slot] with
                {
                    Index = slot
                };
            })));
        return Array.AsReadOnly(bags.Append(new("retainer", alias, 12001, 18, DataQuality.Stale, true,
            SlotPositionKind.Display, Containers[^1].Slots)).ToArray());
    }
}

/// <summary>自有完整原始快照。Token仅在角色分区内关联；名字仅用于插件 UI，不写诊断。</summary>
public sealed class RetainerSnapshot
{
    public ulong Token
    {
        get;
    }
    public DateTimeOffset CapturedAt
    {
        get;
    }
    public DateTimeOffset? PositionCapturedAt
    {
        get;
    }
    public RetainerPositionHistory? HistoricalPositions
    {
        get;
    }
    public string? Name
    {
        get;
    }
    public IReadOnlyList<StorageContainer> Containers
    {
        get;
    }
    public IReadOnlyList<InventorySlotAddress>? Order
    {
        get;
    }
    public bool HasPositions => Containers[0].PositionKind == SlotPositionKind.Storage;
    public RetainerSnapshot(ulong token, DateTimeOffset capturedAt, IEnumerable<StorageContainer> containers,
        IEnumerable<InventorySlotAddress>? order = null, string? name = null, DateTimeOffset? positionCapturedAt = null,
        RetainerPositionHistory? historicalPositions = null)
    {
        var frozen = containers.OrderBy(x => x.Container).ToArray();
        var knownPositions = frozen.FirstOrDefault()?.PositionKind == SlotPositionKind.Storage;
        var expected = knownPositions ? Enumerable.Range(10000, 7).Select(x => (uint)x).Append(12001u) : new uint[] { 12001, 12999 };
        if (token == 0 || capturedAt == default || !frozen.Select(x => x.Container).SequenceEqual(expected)
            || frozen.Any(x => x.Source != "retainer" || x.Owner != 0 || !x.IsComplete
                || x.PositionKind != frozen[0].PositionKind || x.PositionKind is not (SlotPositionKind.Storage or SlotPositionKind.Unknown)
                || x.Capacity != (x.Container == 12001 ? 18 : x.Container == 12999 ? 175 : 25) || x.Slots.Count != x.Capacity
                || x.Slots.Any(slot => slot.Item is null && slot.Quantity != 0)))
            throw new InvalidDataException("Invalid retainer snapshot.");
        if (name is not null && (string.IsNullOrWhiteSpace(name) || name.Length > 32 || name.Any(char.IsControl)))
            throw new InvalidDataException("Invalid retainer name.");
        if (positionCapturedAt is { } positionTime && positionTime == default)
            throw new InvalidDataException("Invalid retainer position capture time.");
        if (historicalPositions is not null && (knownPositions || historicalPositions.CapturedAt > capturedAt))
            throw new InvalidDataException("Invalid historical retainer position time.");
        Token = token;
        CapturedAt = capturedAt;
        PositionCapturedAt = knownPositions ? positionCapturedAt ?? capturedAt : null;
        HistoricalPositions = historicalPositions;
        Name = name;
        Containers = Array.AsReadOnly(frozen.Select(x => new StorageContainer("retainer", 0, x.Container, x.Capacity,
            DataQuality.Stale, true, x.PositionKind, x.Slots)).ToArray());
        var mapping = order?.ToArray();
        if (mapping is not null && (!HasPositions || mapping.Length != 175 || mapping.Any(x => x.Page is < 0 or > 6 || x.Slot is < 0 or > 24)
            || mapping.Distinct().Count() != 175))
            throw new InvalidDataException("Invalid retainer order.");
        Order = mapping is null ? null : Array.AsReadOnly(mapping);
    }
    public bool SameContents(RetainerSnapshot other) => Token == other.Token && Name == other.Name && HasPositions == other.HasPositions
        && Containers.Zip(other.Containers).All(x => x.First.Slots.SequenceEqual(x.Second.Slots))
        && (Order is null ? other.Order is null : other.Order is not null && Order.SequenceEqual(other.Order));
    public bool SameQuantities(RetainerSnapshot other)
    {
        if (Token != other.Token)
            return false;
        static Dictionary<ItemKey, long> Counts(RetainerSnapshot x) => x.Containers.SelectMany(c => c.Locations)
            .GroupBy(s => s.Item).ToDictionary(g => g.Key, g => g.Sum(s => s.Quantity));
        var left = Counts(this);
        var right = Counts(other);
        return left.Count == right.Count && left.All(x => right.TryGetValue(x.Key, out var quantity) && quantity == x.Value);
    }
    /// <summary>
    /// Reuses this snapshot's verified positions with a newer complete quantity sample.
    /// Positions remain timestamped at their original capture; ambiguous stack changes and
    /// newly appearing items are rejected instead of being assigned invented slots.
    /// </summary>
    public bool TryOverlayQuantities(RetainerSnapshot observed, out RetainerSnapshot? overlaid)
    {
        overlaid = null;
        if (!HasPositions || Token != observed.Token)
            return false;
        // 现场格位比数量汇总提供了更强的反证。合并、拆分、移动或排序后不能再把
        // 相同总数量叠加到旧格位；保留历史参考，等待受检完整样本替换。
        if (observed.HasPositions && (
            (Order is not null && observed.Order is not null && !Order.SequenceEqual(observed.Order))
            || Containers.Zip(observed.Containers).Any(pair => pair.First.Slots.Zip(pair.Second.Slots)
                .Any(slots => slots.Second.Item is not null &&
                    (slots.First.Item != slots.Second.Item || slots.First.Excluded != slots.Second.Excluded)))
            || Containers.SelectMany(c => c.Locations).GroupBy(x => x.Item).Where(g => g.Count() > 1)
                .Any(g => g.Any(old => observed.Containers.Single(c => c.Container == old.Container).Slots[old.Slot].Quantity != old.Quantity))))
            return false;

        static Dictionary<(bool Crystals, ItemKey Item), (uint Container, StorageSlot Slot)[]> OccupiedSlots(RetainerSnapshot snapshot)
            => snapshot.Containers
                .SelectMany(container => container.Slots
                    .Where(slot => slot.Item is not null)
                    .Select(slot => (Key: (Crystals: container.Container == 12001, Item: slot.Item!.Value),
                        Container: container.Container, Slot: slot)))
                .GroupBy(x => x.Key)
                .ToDictionary(group => group.Key, group => group.Select(x => (x.Container, x.Slot)).ToArray());

        var cached = OccupiedSlots(this);
        var current = OccupiedSlots(observed);
        if (current.Keys.Any(key => !cached.ContainsKey(key)))
            return false;

        var updated = Containers.ToDictionary(x => x.Container, x => x.Slots.ToDictionary(slot => slot.Index));
        foreach (var (key, cachedSlots) in cached)
        {
            if (!current.TryGetValue(key, out var currentSlots))
            {
                foreach (var (container, slot) in cachedSlots)
                    updated[container][slot.Index] = new(slot.Index, null, 0);
                continue;
            }
            var cachedTotal = cachedSlots.Sum(x => x.Slot.Quantity);
            var currentTotal = currentSlots.Sum(x => x.Slot.Quantity);
            if (!observed.HasPositions)
            {
                if (cachedSlots.Length == 1)
                {
                    var (container, position) = cachedSlots[0];
                    updated[container][position.Index] = position with
                    {
                        Quantity = currentTotal
                    };
                }
                else if (cachedTotal != currentTotal)
                    return false;
                continue;
            }

            if (cachedSlots.Length != currentSlots.Length)
                return false;
            if (cachedSlots.Length == 1)
            {
                var (container, position) = cachedSlots[0];
                updated[container][position.Index] = position with
                {
                    Quantity = currentTotal
                };
                continue;
            }

            var cachedQuantities = cachedSlots.Select(x => x.Slot.Quantity).Order().ToArray();
            var currentQuantities = currentSlots.Select(x => x.Slot.Quantity).Order().ToArray();
            if (cachedQuantities.Sum() != currentQuantities.Sum()
                || observed.HasPositions && !cachedQuantities.SequenceEqual(currentQuantities))
                return false;
        }

        var containers = Containers.Select(container => new StorageContainer(container.Source, container.Owner,
            container.Container, container.Capacity, container.Quality, container.IsComplete, container.PositionKind,
            updated[container.Container].Values)).ToArray();
        var result = new RetainerSnapshot(Token, observed.CapturedAt, containers, Order, observed.Name ?? Name,
            PositionCapturedAt, HistoricalPositions);
        if (!result.SameQuantities(observed))
            return false;

        overlaid = result;
        return true;
    }

    public RetainerPositionHistory? PositionHistory() => HasPositions
        ? new(PositionCapturedAt!.Value, Containers, Order) : HistoricalPositions;

    /// <summary>
    /// 发布已完成双读和雇员身份核验的数量，但不把活动容器的位置提前发布。
    /// 等按雇员键的数量对账通过后，再由调用方发布带格位的样本。
    /// </summary>
    public RetainerSnapshot AsQuantityOnly(RetainerPositionHistory? history = null)
    {
        if (!HasPositions)
            return this;

        var counts = Containers.Where(x => x.Container != 12001)
            .SelectMany(x => x.Slots)
            .Where(x => x.Item is not null)
            .GroupBy(x => (Item: x.Item!.Value, x.Excluded))
            .OrderBy(x => x.Key.Item.ItemId)
            .ThenBy(x => x.Key.Item.IsHQ)
            .ThenBy(x => x.Key.Excluded)
            .Select((group, index) => new StorageSlot(index, group.Key.Item,
                group.Sum(x => x.Quantity), group.Key.Excluded))
            .ToList();
        while (counts.Count < 175)
            counts.Add(new(counts.Count, null, 0));

        var crystals = Containers.Single(x => x.Container == 12001).Slots;
        return new(Token, CapturedAt,
        [
            new("retainer", 0, 12001, 18, DataQuality.Stale, true, SlotPositionKind.Unknown, crystals),
            new("retainer", 0, 12999, 175, DataQuality.Stale, true, SlotPositionKind.Unknown, counts)
        ], name: Name, historicalPositions: history ?? HistoricalPositions);
    }

    public IReadOnlyList<StorageContainer> Present(int alias)
    {
        // 会话别名不复用：名单重排/解雇后，已展示或正在查询的旧别名不能指向另一名雇员。
        if (alias < 1)
            throw new ArgumentOutOfRangeException(nameof(alias));
        if (Order is null)
            return Array.AsReadOnly(Containers.Select(x => new StorageContainer("retainer", alias, x.Container,
            x.Capacity, DataQuality.Stale, true, x.Container == 12001 ? SlotPositionKind.Display : x.PositionKind, x.Slots)).ToArray());
        var bags = Enumerable.Range(0, 5).Select(page => new StorageContainer("retainer", alias, (uint)(10000 + page),
            35, DataQuality.Stale, true, SlotPositionKind.Display, Enumerable.Range(0, 35).Select(slot =>
            {
                var source = Order[page * 35 + slot];
                return Containers[source.Page].Slots[source.Slot] with
                {
                    Index = slot
                };
            })));
        return Array.AsReadOnly(bags.Append(new("retainer", alias, 12001, 18, DataQuality.Stale, true,
            SlotPositionKind.Display, Containers[^1].Slots)).ToArray());
    }
}

/// <summary>两次定时采样一致且身份稳定后才接收格位；数量由活动容器的单次完整双读独立发布。</summary>
public sealed class RetainerCaptureGate
{
    private RetainerSnapshot? candidate;
    private DateTimeOffset since;
    public void Reset()
    {
        candidate = null;
        since = default;
    }
    public bool Accept(RetainerSnapshot sample)
    {
        if (candidate is null || !candidate.SameContents(sample))
        {
            candidate = sample;
            since = sample.CapturedAt;
            return false;
        }
        if (sample.CapturedAt - since < TimeSpan.FromSeconds(2))
            return false;
        candidate = sample;
        return true;
    }
}

/// <summary>只读写本工具当前角色分区；严格schema与范围，原子替换，未来文件/备份不可覆盖。</summary>
public sealed record RetainerInventoryCacheState(IReadOnlyList<RetainerSnapshot> Entries,
    RetainerCacheMembership? Membership = null);

public sealed class RetainerCacheStore(string path, string scope)
{
    private readonly InventoryCacheFile file = new(path, scope, 3);
    public string FilePath => file.FilePath;
    public bool RequiresUpgrade
    {
        get; private set;
    }
    public RetainerCacheFailure? LastLoadFailure
    {
        get; private set;
    }
    public bool RecoveredOnLoad => file.RecoveredOnLoad;
    public IReadOnlyList<RetainerSnapshot> Load() => LoadState()?.Entries ?? [];
    public RetainerInventoryCacheState? LoadState()
    {
        RequiresUpgrade = false;
        LastLoadFailure = null;
        try
        {
            return file.Load(Read);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or UnsupportedSchemaVersionException or InvalidOperationException)
        {
            LastLoadFailure = Classify(ex);
            throw;
        }
    }
    public void Save(IReadOnlyList<RetainerSnapshot> snapshots) => Save(new RetainerInventoryCacheState(snapshots));

    public void Save(RetainerInventoryCacheState state)
    {
        ValidateList(state.Entries);
        var initial = new RetainerInventoryCacheState(
            state.Entries.Where(x => state.Membership?.Includes(x.Token) != false).ToArray(), state.Membership);
        file.Save(Document(initial), json =>
        {
            var existing = Read(json);
            var membership = RetainerCacheMembership.Latest(existing.Membership, state.Membership);
            var merged = Merge(existing.Entries.Where(x => membership?.Includes(x.Token) != false),
                state.Entries.Where(x => membership?.Includes(x.Token) != false));
            ValidateList(merged);
            return Document(new(merged, membership));
        });
        RequiresUpgrade = false;
    }
    private static RetainerSnapshot[] Merge(IEnumerable<RetainerSnapshot> existing, IEnumerable<RetainerSnapshot> incoming)
    {
        var result = existing.ToDictionary(x => x.Token);
        foreach (var sample in incoming)
        {
            if (!result.TryGetValue(sample.Token, out var previous))
            {
                result.Add(sample.Token, sample);
                continue;
            }
            if (previous.CapturedAt > sample.CapturedAt)
                continue;
            var history = sample.HasPositions ? null : sample.HistoricalPositions ?? previous.PositionHistory() ?? previous.HistoricalPositions;
            result[sample.Token] = new(sample.Token, sample.CapturedAt, sample.Containers, sample.Order, sample.Name,
                sample.PositionCapturedAt, history);
        }
        return result.Values.OrderBy(x => x.Token).ToArray();
    }
    private CacheDocument Document(RetainerInventoryCacheState state) => new(3, scope,
        state.Entries.Select(x => new CacheEntry(x.Token, x.CapturedAt,
            x.Containers.Select(c => new CacheContainer(c.Container, c.Slots.ToArray(), c.PositionKind)).ToArray(), x.Order?.ToArray(), x.Name,
            x.PositionCapturedAt,
            x.HistoricalPositions is { } history ? new PositionEntry(history.CapturedAt,
                history.Containers.Select(c => new CacheContainer(c.Container, c.Slots.ToArray(), c.PositionKind)).ToArray(),
                history.Order?.ToArray()) : null)).ToArray(), state.Membership);
    private RetainerInventoryCacheState Read(JsonElement json)
    {
        var document = json.Deserialize<CacheDocument>(InventoryCacheFile.Options);
        // 旧格式只在持久化边界读取，保留真实样本及位置历史；下一次后台原子保存统一写schema3。
        var upgrading = document?.Schema is 1 or 2;
        if (document is null || document.Schema is not (1 or 2 or 3) || document.Scope != scope || document.Entries is null || document.Entries.Length > 10
            || document.Entries.Any(x => x is null || x.Containers is null || x.Containers.Any(c => c is null || c.Slots is null || c.Slots.Any(s => s is null))))
            throw new InvalidDataException("Invalid retainer cache metadata.");
        var snapshots = document.Entries.Select(x => new RetainerSnapshot(x.Token, x.CapturedAt,
            (x.Containers ?? throw new InvalidDataException("Missing containers.")).Select(c => new StorageContainer("retainer", 0,
                c.Container, c.Container == 12001 ? 18 : c.Container == 12999 ? 175 : 25, DataQuality.Stale, true, c.PositionKind,
                c.Slots ?? throw new InvalidDataException("Missing slots."))), x.Order, x.Name,
            x.PositionCapturedAt,
            x.History is { } history ? new RetainerPositionHistory(history.CapturedAt, history.Containers.Select(c => new StorageContainer("retainer", 0,
                c.Container, c.Container == 12001 ? 18 : 25, DataQuality.Stale, true, c.PositionKind,
                c.Slots ?? throw new InvalidDataException("Missing historical slots."))), history.Order) : null)).ToArray();
        ValidateList(snapshots);
        if (snapshots.Any(x => document.Membership?.Includes(x.Token) == false))
            throw new InvalidDataException("Retainer inventory is outside the confirmed roster.");
        RequiresUpgrade |= upgrading;
        return new(Array.AsReadOnly(snapshots), document.Membership);
    }
    internal static RetainerCacheFailure Classify(Exception exception)
    {
        // 未来版本、作用域或代次不匹配必须保留原文件，避免旧插件覆盖未知数据。
        if (exception is UnsupportedSchemaVersionException)
            return new(RetainerCacheFailureCode.FutureSchema, false);
        if (exception is InventoryCacheScopeMismatchException)
            return new(RetainerCacheFailureCode.ScopeMismatch, false);
        if (exception is InvalidOperationException)
            return new(RetainerCacheFailureCode.Generation, false);
        if (exception is JsonException)
            return new(RetainerCacheFailureCode.InvalidJson, true);
        if (exception is not InvalidDataException data)
            return new(RetainerCacheFailureCode.Unknown, true);
        var message = data.Message;
        if (message.Contains("owners", StringComparison.OrdinalIgnoreCase))
            return new(RetainerCacheFailureCode.OwnerList, true);
        if (message.Contains("position", StringComparison.OrdinalIgnoreCase)
            || message.Contains("order", StringComparison.OrdinalIgnoreCase))
            return new(RetainerCacheFailureCode.Position, true);
        if (message.Contains("container", StringComparison.OrdinalIgnoreCase)
            || message.Contains("slots", StringComparison.OrdinalIgnoreCase))
            return new(RetainerCacheFailureCode.Container, true);
        if (message.Contains("snapshot", StringComparison.OrdinalIgnoreCase)
            || message.Contains("name", StringComparison.OrdinalIgnoreCase)
            || message.Contains("time", StringComparison.OrdinalIgnoreCase))
            return new(RetainerCacheFailureCode.Snapshot, true);
        if (message.Contains("generation", StringComparison.OrdinalIgnoreCase))
            return new(RetainerCacheFailureCode.Generation, false);
        return new(RetainerCacheFailureCode.Unknown, true);
    }
    private static void ValidateList(IReadOnlyList<RetainerSnapshot> snapshots)
    {
        if (snapshots.Count > 10 || snapshots.Select(x => x.Token).Distinct().Count() != snapshots.Count)
            throw new InvalidDataException("Invalid retainer cache owners.");
    }
    private sealed record CacheDocument(int Schema, string Scope, CacheEntry[] Entries, RetainerCacheMembership? Membership = null);
    private sealed record CacheEntry(ulong Token, DateTimeOffset CapturedAt, CacheContainer[] Containers, InventorySlotAddress[]? Order, string? Name,
        DateTimeOffset? PositionCapturedAt = null, PositionEntry? History = null);
    private sealed record PositionEntry(DateTimeOffset CapturedAt, CacheContainer[] Containers, InventorySlotAddress[]? Order);
    private sealed record CacheContainer(uint Container, StorageSlot[] Slots, SlotPositionKind PositionKind);
}
