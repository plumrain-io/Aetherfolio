namespace Aetherfolio.Core;

public sealed record RetainerVentureRow(CatalogItem Item, ItemVentureSource Source);
public sealed record RetainerVentureQuery(string Text = "", bool LimitToRetainer = false,
    RetainerProfession? Profession = null);
public sealed record RetainerVentureQueryResult(IReadOnlyList<RetainerVentureRow> Rows, string? ErrorCode = null);

/// <summary>
/// 单页静态任务目录。只保留任务成员，不延长完整知识索引或物品目录的生命周期。
/// 职业、等级和读音版本都是缓存条件；离页、关窗、换角时由持有者Clear。
/// </summary>
public sealed class RetainerVentureBrowser(TimeProvider? timeProvider = null)
{
    public const int MaximumTasks = 20_000;
    public const int MaximumCatalogItems = 100_000;
    private static readonly TimeSpan QueryBudget = TimeSpan.FromMilliseconds(50);
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private WeakReference<ItemKnowledgeIndex>? knowledgeKey;
    private WeakReference<IReadOnlyList<CatalogItem>>? catalogKey;
    private int namesRevision = -1;
    private IReadOnlyList<RetainerVentureRow>? members;
    private RetainerVentureQuery? previousQuery;
    private RetainerVentureQueryResult? result;

    public RetainerVentureQueryResult Query(ItemKnowledgeIndex knowledge, IReadOnlyList<CatalogItem> catalog,
        int itemNamesRevision, RetainerVentureQuery query, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (knowledgeKey?.TryGetTarget(out var oldKnowledge) != true || !ReferenceEquals(oldKnowledge, knowledge)
            || catalogKey?.TryGetTarget(out var oldCatalog) != true || !ReferenceEquals(oldCatalog, catalog)
            || namesRevision != itemNamesRevision)
        {
            Clear();
            knowledgeKey = new(knowledge);
            catalogKey = new(catalog);
            namesRevision = itemNamesRevision;
        }
        if (previousQuery == query && result is not null)
            return result;
        previousQuery = query;
        result = null;
        if (!knowledge.VentureDataAvailable)
            return result = new([], "info.venturesUnavailable");
        if (knowledge.VentureSourceCount > MaximumTasks || catalog.Count > MaximumCatalogItems)
            return result = new([], "retainer.ventureDataTooLarge");
        if (query.Text.Length > 512)
            return result = new([], "search.tooLong");

        var started = clock.GetTimestamp();
        void CheckBudget()
        {
            token.ThrowIfCancellationRequested();
            if (clock.GetElapsedTime(started) >= QueryBudget)
                throw new QueryBudgetExceededException();
        }
        try
        {
            // 即使职业未知，也先校验输入；没有资格事实时不扫描整个物品目录。
            var expression = new ItemSearchExpression(query.Text, useRegex: true);
            expression.StartQueryBudget();
            CheckBudget();
            if (query.LimitToRetainer && query.Profession is not { IsValid: true })
                return result = new([]);
            if (members is null)
            {
                var tasks = new List<ItemVentureSource>();
                var ids = new HashSet<uint>();
                foreach (var task in knowledge.VentureTasks)
                {
                    CheckBudget();
                    if (tasks.Count == MaximumTasks)
                        return result = new([], "retainer.ventureDataTooLarge");
                    tasks.Add(task);
                    ids.Add(task.ItemId);
                }
                var items = new Dictionary<uint, CatalogItem>();
                if (ids.Count > 0)
                    foreach (var item in catalog)
                    {
                        CheckBudget();
                        if (ids.Contains(item.Id))
                            items.TryAdd(item.Id, item);
                    }
                var rows = new List<RetainerVentureRow>();
                foreach (var task in tasks)
                {
                    CheckBudget();
                    if (items.TryGetValue(task.ItemId, out var item))
                        rows.Add(new(item, task));
                }
                var ordered = rows.OrderBy(x => x.Source.Level).ThenBy(x => x.Item.Id)
                    .ThenBy(x => x.Source.TaskId).ToArray();
                CheckBudget();
                members = Array.AsReadOnly(ordered);
            }
            var matches = new List<RetainerVentureRow>();
            foreach (var row in members)
            {
                CheckBudget();
                if (query.LimitToRetainer && !RetainerVentureCatalog.MatchesProfession(row.Source, query.Profession!))
                    continue;
                var item = new ItemBrowseRow(row.Item, new(row.Item.Id), new(null, DataQuality.Unknown),
                    0, [], false, 0, false);
                if (expression.Matches(item))
                    matches.Add(row);
            }
            CheckBudget();
            return result = new(matches.AsReadOnly());
        }
        catch (QueryBudgetExceededException)
        {
            return result = new([], "retainer.ventureQueryTimeout");
        }
        catch (ItemQueryException ex)
        {
            return result = new([], ex.Code);
        }
    }

    /// <summary>显式搜索允许重试失败查询，成功构建的成员目录仍可复用。</summary>
    public void RetryQuery() => result = null;

    public void Clear()
    {
        knowledgeKey = null;
        catalogKey = null;
        namesRevision = -1;
        members = null;
        previousQuery = null;
        result = null;
    }

    private sealed class QueryBudgetExceededException : Exception;
}
