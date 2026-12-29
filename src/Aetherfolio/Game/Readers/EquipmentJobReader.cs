using System.Reflection;

using Aetherfolio.Core;

using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

/// <summary>只按明确的ClassJob缩写列解析，不按列序号猜Unknown字段，不推导基础职业与特职关系。</summary>
internal static class EquipmentJobReader
{
    private const int MaximumColumns = 128;
    private static readonly PropertyInfo[] Flags = typeof(ClassJobCategory).GetProperties()
        .Where(x => x.PropertyType == typeof(bool) && x.GetIndexParameters().Length == 0).ToArray();

    public static ItemJobRestriction Read(ExcelModule excel, Item item)
    {
        if (item.EquipSlotCategory.RowId == 0 || item.ClassJobCategory.RowId == 0
            || item.ClassJobCategory.ValueNullable is not { } category)
            return ItemJobRestriction.Unknown;
        if (Flags.Length > MaximumColumns)
            return new(category.RowId, category.Name.ToString(), [], false);
        // 只在本次详情读取中持有行/装箱对象；结果冻结为托管事实，不扩充全量检索目录。
        object boxed = category;
        return Resolve(category.RowId, category.Name.ToString(),
            Flags.Select(x => new KeyValuePair<string, bool>(x.Name, (bool)x.GetValue(boxed)!)),
            excel.GetSheet<ClassJob>().Select(x => new EquipmentJobDefinition(x.RowId, x.Abbreviation.ToString(), x.Name.ToString())));
    }

    internal static ItemJobRestriction Resolve(uint categoryId, string description,
        IEnumerable<KeyValuePair<string, bool>> flags, IEnumerable<EquipmentJobDefinition> definitions)
    {
        if (categoryId == 0)
            return ItemJobRestriction.Unknown;
        var columns = flags.Take(MaximumColumns + 1).ToArray();
        var jobs = definitions.Take(MaximumColumns + 1).ToArray();
        if (columns.Length > MaximumColumns || jobs.Length > MaximumColumns)
            return new(categoryId, description, [], false);
        var byAbbreviation = jobs.Where(x => x.Abbreviation.Length > 0)
            .GroupBy(x => x.Abbreviation, StringComparer.Ordinal).ToDictionary(x => x.Key, x => x.ToArray(), StringComparer.Ordinal);
        var duplicateIds = jobs.GroupBy(x => x.Id).Where(x => x.Count() > 1).Select(x => x.Key).ToHashSet();
        var seenColumns = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<ItemWearableJob>();
        var complete = true;
        foreach (var column in columns)
        {
            if (!seenColumns.Add(column.Key))
            {
                complete = false;
                continue;
            }
            if (!column.Value)
                continue;
            if (!byAbbreviation.TryGetValue(column.Key, out var matches) || matches.Length != 1
                || duplicateIds.Contains(matches[0].Id) || matches[0].Name.Length == 0)
            {
                complete = false;
                continue;
            }
            var job = matches[0];
            // 0是“冒险者”占位，不能画成一种可选择的战斗/生产职业。
            if (job.Id != 0)
                result.Add(new(job.Id, job.Name));
        }
        return new(categoryId, description, Array.AsReadOnly(result.OrderBy(x => x.ClassJobId).ToArray()), complete && result.Count > 0);
    }
}

internal readonly record struct EquipmentJobDefinition(uint Id, string Abbreviation, string Name);
