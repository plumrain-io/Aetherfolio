using System.Collections.Frozen;
using System.Globalization;

namespace Aetherfolio.Core;

public sealed record CatalogItem(uint Id, string Name, string Category, bool CanHq, uint IconId = 0, ItemSearchFacts? Facts = null, GameItemCategory? NativeCategory = null, int? StackSize = null, uint? NpcBuyPrice = null, uint? NpcSellPrice = null)
{
    public CabinetEntry? Cabinet
    {
        get; init;
    }
    public ItemNameSearchName? SearchName
    {
        get; init;
    }
}
public sealed record InventoryPresence(ItemKey Item, int Slots);
public enum ItemBrowseScope
{
    Inventory, Catalog, Personal
}
public enum ItemQualityFilter
{
    Any, Nq, Hq
}
public enum ItemPolicyFilter
{
    Any, Tagged, Protected, Excess, Shortage
}
public enum ItemBrowseSort
{
    Id, Name, Quantity, Excess
}
public sealed record ItemBrowseQuery(string Text = "", ItemBrowseScope Scope = ItemBrowseScope.Inventory,
    string Category = "", string Tag = "", ItemQualityFilter Quality = ItemQualityFilter.Any,
    ItemPolicyFilter Policy = ItemPolicyFilter.Any, ItemBrowseSort Sort = ItemBrowseSort.Id, int Page = 0, int PageSize = 30,
    InventorySourceFilter Source = InventorySourceFilter.Current, int Owner = 0, uint? Container = null,
    long? MinQuantity = null, long? MaxQuantity = null, DataQuality? Status = null, bool ReverseSort = false,
    ItemSearchOptions? Options = null, bool UseRegex = false, int? CategoryGroup = null, bool OwnedOnly = false);

/// <summary>可保存的检索条件；不保存页码，应用时从第一页开始。</summary>
public sealed record ItemBrowseFilter(
    string Text = "", ItemBrowseScope Scope = ItemBrowseScope.Inventory, string Category = "", string Tag = "",
    ItemQualityFilter Quality = ItemQualityFilter.Any, ItemPolicyFilter Policy = ItemPolicyFilter.Any,
    ItemBrowseSort Sort = ItemBrowseSort.Id, InventorySourceFilter Source = InventorySourceFilter.Current,
    uint? Container = null, long? MinQuantity = null, long? MaxQuantity = null,
    DataQuality? Status = null, bool ReverseSort = false, ItemSearchOptions? Options = null,
    bool UseRegex = false, int? CategoryGroup = null)
{
    public static ItemBrowseFilter FromQuery(ItemBrowseQuery query)
        => new(query.Text, query.Scope, query.Category, query.Tag, query.Quality, query.Policy, query.Sort,
            query.Source, query.Container, query.MinQuantity, query.MaxQuantity, query.Status,
            query.ReverseSort, query.Options, query.UseRegex, query.CategoryGroup);

    public ItemBrowseQuery ToQuery() => new(
        Text: Text, Scope: Scope, Category: Category, Tag: Tag, Quality: Quality, Policy: Policy, Sort: Sort,
        Page: 0, PageSize: 30, Source: Source, Owner: 0, Container: Container, MinQuantity: MinQuantity,
        MaxQuantity: MaxQuantity, Status: Status, ReverseSort: ReverseSort, Options: Options, UseRegex: UseRegex,
        CategoryGroup: CategoryGroup);
}

public sealed record ItemBrowseRow(CatalogItem Item, ItemKey Key, InventoryCount Count, int Slots,
    IReadOnlyList<string> Tags, bool IsProtected, long RetainQuantity, bool HasPolicy)
{
    public IReadOnlyList<StorageLocation> Locations { get; init; } = [];
    // 来源筛选只影响匹配与定位；数量分布保留完整当前角色和所属雇员快照。
    public ItemHoldings Holdings { get; init; } = new(Count, null, []);
    // 目录按ItemId分页，品质事实和匹配仍按ItemKey保留；库存与个人策略行不合并。
    public ItemCatalogQualities? CatalogQualities
    {
        get; init;
    }
    // 未设置保留量、受保护、未知或历史数量均不能产生确定的整理余量。
    public long? ExcessQuantity => Count.Quality == DataQuality.Fresh && Count.Quantity.HasValue
        && RetainQuantity > 0 && !IsProtected ? Math.Max(0, Count.Quantity.Value - RetainQuantity) : null;
    public long? RetainShortage => Count.Quality == DataQuality.Fresh && Count.Quantity.HasValue
        && RetainQuantity > 0 ? Math.Max(0, RetainQuantity - Count.Quantity.Value) : null;
}

public sealed record ItemCatalogQualities(ItemBrowseRow? Nq, ItemBrowseRow? Hq, bool MatchesNq, bool MatchesHq)
{
    public ItemBrowseRow? Matching(bool hq) => hq ? MatchesHq ? Hq : null : MatchesNq ? Nq : null;
    public long? MatchedQuantity => Sum(x => x.Count.Quantity);
    public long? MatchedExcess => Sum(x => x.ExcessQuantity);
    private long? Sum(Func<ItemBrowseRow, long?> value)
    {
        var nq = MatchesNq && Nq is not null ? value(Nq) : 0;
        var hq = MatchesHq && Hq is not null ? value(Hq) : 0;
        return nq.HasValue && hq.HasValue ? checked(nq.Value + hq.Value) : null;
    }
}

public sealed record ItemBrowsePage(IReadOnlyList<ItemBrowseRow> Rows, int Total, int Page, int PageCount)
{
    public IReadOnlySet<ItemKey> MatchingItems { get; init; } = FrozenSet<ItemKey>.Empty;
}

/// <summary>冻结事实与个人策略的托管索引；只在输入改变时重建，查询不读取游戏或磁盘。</summary>
public sealed class ItemBrowser
{
    private readonly ItemBrowseRow[] rows;
    private readonly IReadOnlyDictionary<ItemKey, ItemBrowseRow> byKey;
    private readonly StorageContainer[] storage;
    public IReadOnlyList<string> Categories
    {
        get;
    }
    public IReadOnlyList<string> Tags
    {
        get;
    }
    public IReadOnlyList<GameItemCategory> NativeCategories
    {
        get;
    }

    public ItemBrowser(IEnumerable<CatalogItem> catalog, InventorySnapshot snapshot,
        IEnumerable<InventoryPresence> presence, PersonalData personal, IEnumerable<StorageContainer>? storage = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(presence);
        ArgumentNullException.ThrowIfNull(personal);
        this.storage = storage?.ToArray() ?? [];
        if (this.storage.Select(x => (x.Source, x.Owner, x.Container)).Distinct().Count() != this.storage.Length)
            throw new InvalidDataException("Duplicate storage source.");
        var locations = this.storage.SelectMany(x => x.Locations).GroupBy(x => x.Item).ToDictionary(x => x.Key, x => x.ToArray());
        var armoryComplete = ArmoryInventory.IsCompleteFresh(this.storage);
        var equippedComplete = EquippedInventory.IsCompleteFresh(this.storage);
        var facts = catalog.ToDictionary(x => x.Id);
        var slots = presence.GroupBy(x => x.Item).ToDictionary(x => x.Key, x => checked(x.Sum(y => y.Slots)));
        if (slots.Any(x => x.Value < 0))
            throw new ArgumentOutOfRangeException(nameof(presence));
        var policies = personal.Items.ToDictionary(x => x.Item);
        var keys = facts.Values.SelectMany(x => x.CanHq ? new[] { new ItemKey(x.Id), new ItemKey(x.Id, true) } : [new ItemKey(x.Id)])
            .Concat(slots.Keys).Concat(policies.Keys).Concat(locations.Keys).Distinct();
        rows = keys.Select(key =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fact = facts.GetValueOrDefault(key.ItemId) ?? new(key.ItemId, "#" + key.ItemId.ToString(CultureInfo.InvariantCulture), "", key.IsHQ);
            var policy = policies.GetValueOrDefault(key);
            var tags = policy?.Tags.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
            var meaningful = tags.Length > 0 || !string.IsNullOrWhiteSpace(policy?.Note) || policy?.IsProtected == true || policy?.RetainQuantity > 0;
            var current = snapshot.GetCount(key);
            var itemLocations = locations.GetValueOrDefault(key) ?? [];
            return new ItemBrowseRow(fact, key, current, slots.GetValueOrDefault(key),
                Array.AsReadOnly(tags), policy?.IsProtected ?? false, policy?.RetainQuantity ?? 0, meaningful)
            {
                Locations = Array.AsReadOnly(itemLocations),
                Holdings = ItemHoldings.FromLocations(current, itemLocations, armoryComplete, equippedComplete)
            };
        }).ToArray();
        byKey = rows.ToFrozenDictionary(x => x.Key);
        Categories = Array.AsReadOnly(rows.Select(x => x.Item.Category).Where(x => x.Length > 0).Distinct().Order(StringComparer.Ordinal).ToArray());
        NativeCategories = Array.AsReadOnly(facts.Values.Where(x => x.NativeCategory is not null).Select(x => x.NativeCategory!)
            .Distinct().OrderBy(x => x.MajorOrder).ThenBy(x => x.MinorOrder).ThenBy(x => x.Id).ToArray());
        Tags = Array.AsReadOnly(personal.TagDefinitions.Select(x => x.Name).Concat(rows.SelectMany(x => x.Tags)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray());
        CoreTrace.Verbose(9000, $"items.index.created; rows={rows.Length}; quality={snapshot.Quality}");
    }

    public ItemBrowsePage Query(ItemBrowseQuery query, CancellationToken cancellationToken = default,
        Func<uint, string?>? readDescription = null, CabinetEvidence? cabinet = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(query);
        if (query.PageSize is < 1 or > 100)
            throw new ArgumentOutOfRangeException(nameof(query), "PageSize must be between 1 and 100.");
        if (query.MinQuantity < 0 || query.MaxQuantity < 0 || query.MinQuantity > query.MaxQuantity)
            throw new ArgumentOutOfRangeException(nameof(query));
        if (!Enum.IsDefined(query.Scope) || !Enum.IsDefined(query.Quality) || !Enum.IsDefined(query.Policy) || !Enum.IsDefined(query.Sort))
            throw new ArgumentOutOfRangeException(nameof(query));
        if (!Enum.IsDefined(query.Source) || query.Status.HasValue && !Enum.IsDefined(query.Status.Value) || query.Owner < 0)
            throw new ArgumentOutOfRangeException(nameof(query));
        var expression = new ItemSearchExpression(query.Text, query.UseRegex, query.Options, cabinet);
        expression.StartQueryBudget();
        // 查询内至多暂存一条说明供相邻NQ/HQ复用，不写入目录、结果或长期索引。
        uint? descriptionItem = null;
        string? descriptionText = null;
        string? Description(uint id)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (descriptionItem != id)
            {
                descriptionText = readDescription?.Invoke(id);
                descriptionItem = id;
            }
            return descriptionText;
        }
        Func<uint, string?>? descriptionReader = query.Options?.IncludeDescription == true && readDescription is not null
            ? Description : null;
        var type = new ItemTypeFilter(query.CategoryGroup, query.Category, query.Options?.Equippable);
        // 每次查询只选一次容器；无位置或无需改来源的行复用冻结对象，避免每行扫描全部容器和分配空数组。
        var containers = storage.Where(x => MatchesSource(x.Source, x.Owner, x.Container, query)).ToArray();
        var completeFresh = query.Source switch
        {
            InventorySourceFilter.Equipped => EquippedInventory.IsCompleteFresh(containers),
            InventorySourceFilter.Armory when query.Container is null => ArmoryInventory.IsCompleteFresh(containers),
            InventorySourceFilter.Current or InventorySourceFilter.Armory => containers.Length > 0
                && containers.All(x => x.Quality == DataQuality.Fresh && x.IsComplete),
            _ => false
        };
        var filtered = new List<ItemBrowseRow>();
        foreach (var original in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (query.Scope == ItemBrowseScope.Personal && !original.HasPolicy
                || query.Quality != ItemQualityFilter.Any && original.Key.IsHQ != (query.Quality == ItemQualityFilter.Hq)
                || !type.Matches(original.Item.Category, original.Item.NativeCategory, original.Item.Facts?.Equippable)
                || query.Tag.Length > 0 && !original.Tags.Contains(query.Tag, StringComparer.OrdinalIgnoreCase))
                continue;
            var row = ForSource(original, query, completeFresh);
            if ((query.Scope == ItemBrowseScope.Inventory || query.Scope == ItemBrowseScope.Catalog && query.OwnedOnly)
                && !(row.Count.Quantity > 0 && row.Slots > 0)
                || query.MinQuantity.HasValue && !(row.Count.Quantity >= query.MinQuantity)
                || query.MaxQuantity.HasValue && !(row.Count.Quantity <= query.MaxQuantity)
                || query.Status.HasValue && row.Count.Quality != query.Status
                || !MatchesPolicy(row, query.Policy)
                || !expression.Matches(row, descriptionReader))
                continue;
            filtered.Add(row);
        }
        // 在排序/分页之前合并目录，不把一页内的变体临时合并导致漏项或重复页。
        var matchingItems = filtered.Select(x => x.Key).ToFrozenSet();
        IEnumerable<ItemBrowseRow> displayRows = filtered;
        if (query.Scope == ItemBrowseScope.Catalog)
        {
            displayRows = filtered.GroupBy(x => x.Key.ItemId).Select(group =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var matchesNq = group.FirstOrDefault(x => !x.Key.IsHQ);
                var matchesHq = group.FirstOrDefault(x => x.Key.IsHQ);
                var nq = byKey.TryGetValue(new(group.Key), out var normal) ? ForSource(normal, query, completeFresh) : null;
                var hq = byKey.TryGetValue(new(group.Key, true), out var high) ? ForSource(high, query, completeFresh) : null;
                return (matchesNq ?? matchesHq!) with
                {
                    CatalogQualities = new(nq, hq, matchesNq is not null, matchesHq is not null)
                };
            });
        }
        long? Quantity(ItemBrowseRow row) => row.CatalogQualities is { } pair ? pair.MatchedQuantity : row.Count.Quantity;
        long? Excess(ItemBrowseRow row) => row.CatalogQualities is { } pair ? pair.MatchedExcess : row.ExcessQuantity;
        IOrderedEnumerable<ItemBrowseRow> ordered = query.Sort switch
        {
            ItemBrowseSort.Name => displayRows.OrderBy(x => x.Item.Name, StringComparer.OrdinalIgnoreCase),
            ItemBrowseSort.Quantity => displayRows.OrderByDescending(x => Quantity(x).HasValue).ThenByDescending(Quantity),
            ItemBrowseSort.Excess => displayRows.OrderByDescending(x => Excess(x).HasValue).ThenByDescending(Excess),
            _ => displayRows.OrderBy(x => x.Key.ItemId)
        };
        var all = ordered.ThenBy(x => x.Key.ItemId).ThenBy(x => x.Key.IsHQ).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        if (query.ReverseSort)
            Array.Reverse(all);
        var pages = Math.Max(1, (all.Length + query.PageSize - 1) / query.PageSize);
        var page = Math.Clamp(query.Page, 0, pages - 1);
        CoreTrace.Verbose(9001, $"items.query.complete; scope={query.Scope}; rows={all.Length}; page={page}");
        return new(Array.AsReadOnly(all.Skip(page * query.PageSize).Take(query.PageSize).ToArray()), all.Length, page, pages)
        {
            MatchingItems = matchingItems
        };
    }

    private static ItemBrowseRow ForSource(ItemBrowseRow row, ItemBrowseQuery query, bool completeFresh)
    {
        var locations = row.Locations.Count == 0 ? row.Locations
            : Array.AsReadOnly(row.Locations.Where(x => MatchesSource(x.Source, x.Owner, x.Container, query)).ToArray());
        if (query.Source == InventorySourceFilter.Current && query.Owner == 0 && query.Container is null)
            return ReferenceEquals(locations, row.Locations) ? row : row with
            {
                Locations = locations
            };
        var known = locations.Count > 0 || completeFresh;
        var quality = known ? completeFresh ? DataQuality.Fresh : DataQuality.Stale : DataQuality.Unknown;
        var count = new InventoryCount(known ? checked(locations.Sum(x => x.Quantity)) : null, quality);
        if (ReferenceEquals(locations, row.Locations) && row.Count == count && row.Slots == locations.Count)
            return row;
        return row with
        {
            Count = count,
            Slots = locations.Count,
            Locations = locations
        };
    }
    public static bool MatchesSource(string source, int owner, uint container, ItemBrowseQuery query)
        => (query.Source switch
        {
            InventorySourceFilter.All => true,
            InventorySourceFilter.Current => source == "current",
            InventorySourceFilter.Equipped => source == "equipped",
            InventorySourceFilter.Armory => source == "armory",
            InventorySourceFilter.Retainers => source == "retainer",
            InventorySourceFilter.Saddlebags => source == "saddlebag",
            _ => false
        })
            && (query.Owner == 0 || query.Owner == owner) && (!query.Container.HasValue || query.Container == container);

    private static bool MatchesPolicy(ItemBrowseRow row, ItemPolicyFilter policy) => policy switch
    {
        ItemPolicyFilter.Tagged => row.Tags.Count > 0,
        ItemPolicyFilter.Protected => row.IsProtected,
        ItemPolicyFilter.Excess => row.ExcessQuantity > 0,
        ItemPolicyFilter.Shortage => row.RetainShortage > 0,
        _ => true
    };
}
