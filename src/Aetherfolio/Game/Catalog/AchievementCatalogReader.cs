using Aetherfolio.Core;

using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

/// <summary>只冻结名称和标量；表行、ExcelPage与辅助查找均不逃逸读取任务。</summary>
internal static class AchievementCatalogReader
{
    public static IReadOnlyList<AchievementEntry> Read(ExcelModule excel, CancellationToken token)
    {
        var entries = new List<AchievementEntry>();
        var groups = new Dictionary<uint, AchievementGroup>();
        var categories = new Dictionary<uint, AchievementGroup>();
        foreach (var row in excel.GetSheet<Achievement>())
        {
            token.ThrowIfCancellationRequested();
            if (row.RowId == 0 || row.Name.IsEmpty || row.AchievementCategory.ValueNullable is not { } category
                || category.Name.IsEmpty || category.AchievementKind.ValueNullable is not { } kind || kind.Name.IsEmpty)
                continue;
            if (!groups.TryGetValue(kind.RowId, out var group))
                groups.Add(kind.RowId, group = new(kind.RowId, kind.Name.ToString(), kind.Order));
            if (!categories.TryGetValue(category.RowId, out var subgroup))
                categories.Add(category.RowId, subgroup = new(category.RowId, category.Name.ToString(), category.Order));
            var reward = row.Item.ValueNullable;
            var title = row.Title.ValueNullable;
            var titles = title is { RowId: not 0 } t ? new[] { t.Masculine.ToString(), t.Feminine.ToString() }
                .Where(x => x.Length != 0).Distinct(StringComparer.Ordinal).ToArray() : [];
            var related = new HashSet<string>(StringComparer.Ordinal);
            var relatedEntries = new Dictionary<uint, string>();
            if (row.Type == 2)
            {
                AddRelated(row.Key);
                foreach (var reference in row.Data)
                    AddRelated(reference);
            }
            entries.Add(new(row.RowId, row.Name.ToString(), row.Description.ToString(), group, subgroup,
                row.Order, row.Points, reward is { RowId: not 0 } ? reward.Value.RowId : 0,
                reward?.Name.ToString() ?? "", string.Join(" / ", titles), Array.AsReadOnly(related.ToArray()))
            {
                RelatedAchievements = Array.AsReadOnly(relatedEntries.Select(x => new AchievementRelation(x.Key, x.Value)).ToArray())
            });
            if (entries.Count > 20000)
                throw new InvalidDataException("Achievement catalog exceeds bounded size.");

            void AddRelated(RowRef reference)
            {
                if (reference.TryGetValue<Achievement>(out var linked) && linked.RowId != row.RowId && !linked.Name.IsEmpty)
                {
                    var name = linked.Name.ToString();
                    related.Add(name);
                    relatedEntries[linked.RowId] = name;
                }
            }
        }
        return entries.AsReadOnly();
    }
}
