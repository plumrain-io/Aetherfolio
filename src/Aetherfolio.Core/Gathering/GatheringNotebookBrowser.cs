using System.Text;
using System.Text.RegularExpressions;

namespace Aetherfolio.Core;

public sealed record GatheringNotebookFact(uint ItemId, string Name, IReadOnlyList<ItemGatheringSource> Sources,
    GatheringCompletion Completion);

[Flags]
public enum GatheringJobMask
{
    None = 0, Miner = 1, Botanist = 2, Fisher = 4, All = 7
}

public sealed record GatheringNotebookQuery(string Text = "", GatheringMapKey? Map = null, GatheringCompletion? Completion = null,
    int MinLevel = 1, int MaxLevel = 100, GatheringJobMask Jobs = GatheringJobMask.All)
{
    public bool IncludeSpecialSources
    {
        get; init;
    }
}

public sealed record GatheringNotebookQueryResult(IReadOnlyList<GatheringNotebookFact> Rows, string? ErrorCode = null);

/// <summary>
/// 单页持有的可替换托管视图；输入为不可变快照，不持有全量物品目录。
/// 离页、关窗或换角时清除派生引用。
/// </summary>
public sealed class GatheringNotebookBrowser(TimeProvider? timeProvider = null)
{
    public const int MaximumItems = 20_000;
    private const int MaximumSources = 100_000;
    private static readonly TimeSpan QueryBudget = TimeSpan.FromMilliseconds(50);
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private IReadOnlyList<GatheringNotebookFact>? snapshot;
    private IReadOnlyList<GatheringArea> maps = [];
    private IReadOnlyList<GatheringArea> allMaps = [];
    private GatheringJobMask jobs;
    private GatheringJobMask allJobs;
    private bool oversized;
    private GatheringNotebookQuery? previousQuery;
    private GatheringNotebookQueryResult? result;
    private int namesRevision = -1;
    private Dictionary<uint, ItemNameSearchName>? names;

    public IReadOnlyList<GatheringArea> Maps(IReadOnlyList<GatheringNotebookFact> facts, bool includeSpecialSources = false)
    {
        Bind(facts);
        return includeSpecialSources ? allMaps : maps;
    }

    public GatheringJobMask Jobs(IReadOnlyList<GatheringNotebookFact> facts, bool includeSpecialSources = false)
    {
        Bind(facts);
        return includeSpecialSources ? allJobs : jobs;
    }

    private void Bind(IReadOnlyList<GatheringNotebookFact> facts)
    {
        if (ReferenceEquals(snapshot, facts))
            return;
        Clear();
        snapshot = facts;
        if (facts.Count > MaximumItems)
        {
            oversized = true;
            return;
        }
        var places = new Dictionary<GatheringMapKey, GatheringArea>();
        var allPlaces = new Dictionary<GatheringMapKey, GatheringArea>();
        var sourceCount = 0;
        foreach (var fact in facts)
            foreach (var source in fact.Sources)
            {
                if (++sourceCount > MaximumSources)
                {
                    oversized = true;
                    maps = [];
                    allMaps = [];
                    jobs = default;
                    allJobs = default;
                    return;
                }
                if (source.Area is { } area)
                {
                    AddArea(allPlaces, area);
                    if (!source.IsSpecialContentSource)
                        AddArea(places, area);
                }
                var job = Job(source.GatheringTypeId);
                allJobs |= job;
                if (!source.IsSpecialContentSource)
                    jobs |= job;
            }
        maps = Array.AsReadOnly(places.Values.Order(AreaComparer.Instance).ToArray());
        allMaps = Array.AsReadOnly(allPlaces.Values.Order(AreaComparer.Instance).ToArray());

        static void AddArea(Dictionary<GatheringMapKey, GatheringArea> places, GatheringArea area)
        {
            // 地区总项包含未知楼层；具体地图只显示有额外层级名称的项。
            var territory = new GatheringMapKey(area.TerritoryId);
            if (!places.ContainsKey(territory))
                places.Add(territory, area with
                {
                    MapId = 0,
                    Map = "",
                    SubArea = ""
                });
            if (area.MapId != 0 && area.Detail.Length > 0)
                places.TryAdd(area.Key, area);
        }
    }

    public GatheringNotebookQueryResult Query(IReadOnlyList<GatheringNotebookFact> facts, GatheringNotebookQuery query,
        IReadOnlyList<CatalogItem> catalog, int itemNamesRevision, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Bind(facts);
        if (namesRevision != itemNamesRevision)
        {
            namesRevision = itemNamesRevision;
            names = null;
            result = null;
        }
        if (previousQuery == query && result is not null)
            return result;
        previousQuery = query;
        result = null;
        if (oversized)
            return result = new([], "gatheringNotebook.dataTooLarge");
        if (query.Text.Length > 512)
            return result = new([], "search.tooLong");
        if (query.MinLevel < 1 || query.MaxLevel > 100 || query.MinLevel > query.MaxLevel
            || (query.Jobs & ~GatheringJobMask.All) != 0
            || query.Map is { TerritoryId: 0 }
            || query.Completion is { } completion && !Enum.IsDefined(completion))
            throw new ArgumentException("Invalid gathering notebook filter.", nameof(query));
        if (query.Jobs == GatheringJobMask.None)
            return result = new([]);

        var started = clock.GetTimestamp();
        void CheckBudget()
        {
            token.ThrowIfCancellationRequested();
            if (clock.GetElapsedTime(started) >= QueryBudget)
                throw new QueryBudgetExceededException();
        }

        try
        {
            Regex? regex = null;
            if (!string.IsNullOrWhiteSpace(query.Text))
                regex = new(query.Text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(10));
            var phonetic = regex is not null && ItemNameSearchName.IsPhoneticQuery(query.Text);
            if (phonetic && names is null)
            {
                var ids = new HashSet<uint>();
                foreach (var fact in facts)
                {
                    CheckBudget();
                    ids.Add(fact.ItemId);
                }
                var selectedNames = new Dictionary<uint, ItemNameSearchName>();
                foreach (var item in catalog)
                {
                    CheckBudget();
                    if (ids.Contains(item.Id) && item.SearchName is not null)
                        selectedNames[item.Id] = item.SearchName;
                }
                names = selectedNames; // 仅共享图鉴成员的已有读音，不复制全量目录。
            }

            var rows = new List<GatheringNotebookFact>();
            foreach (var fact in facts)
            {
                CheckBudget();
                if (query.Completion is { } required && fact.Completion != required)
                    continue;
                List<ItemGatheringSource>? selected = null;
                foreach (var source in fact.Sources)
                {
                    CheckBudget();
                    if ((query.IncludeSpecialSources || !source.IsSpecialContentSource)
                        && (query.Map is null || source.Area is { } area && area.TerritoryId == query.Map.Value.TerritoryId
                            && (query.Map.Value.MapId == 0 || area.MapId == query.Map.Value.MapId))
                        && (Job(source.GatheringTypeId) & query.Jobs) != 0
                        && source.NodeLevel >= query.MinLevel && source.NodeLevel <= query.MaxLevel)
                        (selected ??= []).Add(source);
                }
                // 缺失来源不能证明符合特定职业、地图或等级条件。
                if (selected is null && (fact.Sources.Count > 0 || query.Map is not null
                    || query.Jobs != GatheringJobMask.All || query.MinLevel != 1 || query.MaxLevel != 100))
                    continue;
                if (regex is not null)
                {
                    var text = new StringBuilder(fact.Name);
                    if (selected is not null)
                        foreach (var source in selected)
                        {
                            CheckBudget();
                            text.Append('\n').Append(source.Node).Append('\n').Append(source.GatheringType)
                                .Append('\n').Append(source.Area?.Hierarchy ?? source.Location?.Place);
                        }
                    var matches = regex.IsMatch(text.ToString())
                        || phonetic && names?.GetValueOrDefault(fact.ItemId)?.Matches(query.Text) == true;
                    CheckBudget();
                    if (!matches)
                        continue;
                }
                rows.Add(selected is null || selected.Count == fact.Sources.Count ? fact
                    : fact with
                    {
                        Sources = selected.AsReadOnly()
                    });
            }
            CheckBudget();
            return result = new(rows.AsReadOnly());
        }
        catch (RegexMatchTimeoutException)
        {
            return result = new([], "search.regexTimeout");
        }
        catch (QueryBudgetExceededException)
        {
            return result = new([], "gatheringNotebook.queryTimeout");
        }
        catch (ArgumentException)
        {
            return result = new([], "gatheringNotebook.invalidRegex");
        }
    }

    public void Clear()
    {
        snapshot = null;
        maps = [];
        allMaps = [];
        jobs = default;
        allJobs = default;
        oversized = false;
        previousQuery = null;
        result = null;
        names = null;
        namesRevision = -1;
    }

    public static GatheringJobMask Job(uint gatheringTypeId)
        => gatheringTypeId switch
        {
            // GatheringType 是“采掘 / 碎石 / 采伐 / 割草 / 鱼叉”的节点类型，
            // 不是职业编号；同一职业对应两个普通节点类型。
            0 or 1 => GatheringJobMask.Miner,
            2 or 3 => GatheringJobMask.Botanist,
            4 or 5 => GatheringJobMask.Fisher,
            _ => GatheringJobMask.None
        };

    public static GatheringJobMask Profession(uint classJobId)
        => classJobId switch
        {
            16 => GatheringJobMask.Miner,
            17 => GatheringJobMask.Botanist,
            18 => GatheringJobMask.Fisher,
            _ => GatheringJobMask.None
        };

    private sealed class AreaComparer : IComparer<GatheringArea?>
    {
        public static readonly AreaComparer Instance = new();
        public int Compare(GatheringArea? x, GatheringArea? y)
        {
            if (ReferenceEquals(x, y))
                return 0;
            if (x is null)
                return 1;
            if (y is null)
                return -1;
            var comparison = string.CompareOrdinal(x.Region, y.Region);
            if (comparison != 0)
                return comparison;
            comparison = string.CompareOrdinal(x.Territory, y.Territory);
            if (comparison != 0)
                return comparison;
            comparison = x.TerritoryId.CompareTo(y.TerritoryId);
            if (comparison != 0)
                return comparison;
            comparison = string.CompareOrdinal(x.Detail, y.Detail);
            return comparison != 0 ? comparison : x.MapId.CompareTo(y.MapId);
        }
    }

    private sealed class QueryBudgetExceededException : Exception;
}
