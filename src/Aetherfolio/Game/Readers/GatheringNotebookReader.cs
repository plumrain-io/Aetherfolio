using Aetherfolio.Core;

using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

/// <summary>只读采集笔记自身目录的普通物品资格；不保留Excel行，不从通用采集表推断入口。</summary>
internal static class GatheringNotebookReader
{
    public static GatheringNotebookIndex Read(ExcelModule excel, CancellationToken token, Action<Exception>? reportFault = null)
    {
        var records = ReadRecordability(excel, token, reportFault);
        return new(Ids(), id => records.TryGetValue(id, out var tracked) ? tracked : null);
        IEnumerable<(uint ItemId, ushort GatheringItemId)> Ids()
        {
            var items = excel.GetSheet<Item>();
            var gathering = excel.GetSheet<GatheringItem>();
            foreach (var page in excel.GetSheet<GatheringNotebookList>())
            {
                token.ThrowIfCancellationRequested();
                // 第0页也可能包含有效目录；只过滤空引用，不根据隐藏标志或鱼表猜资格。
                foreach (var reference in page.GatheringItem)
                {
                    token.ThrowIfCancellationRequested();
                    if (reference.RowId is > 0 and <= ushort.MaxValue && gathering.TryGetRow(reference.RowId, out var row)
                        && row.Item.Is<Item>() && row.Item.RowId is > 0 and <= ushort.MaxValue
                        && items.TryGetRow(row.Item.RowId, out var item) && !item.Name.IsEmpty)
                        yield return (item.RowId, (ushort)row.RowId);
                }
            }
        }
    }

    // 国服当前表的两个独立号段见 notebook-navigation.md。Unknown0 是经逐行核对的 GatheringItem 引用，
    // 不是“计入成就”标记；紧凑行号不能代替原生查询的 GatheringItem.RowId。
    private static Dictionary<ushort, bool> ReadRecordability(ExcelModule excel, CancellationToken token,
        Action<Exception>? reportFault)
    {
        try
        {
            var result = new Dictionary<ushort, bool>();
            var previous = 0;
            foreach (var row in excel.GetSheet<GatheringNotebookItem>())
            {
                token.ThrowIfCancellationRequested();
                var id = row.Unknown0;
                if (row.RowId != result.Count || id <= previous || id > ushort.MaxValue)
                    return [];
                if (row.RowId < 815 && id <= 823)
                    result.Add((ushort)id, true);
                else if (row.RowId is >= 815 and <= 1159 && id is >= 10187 and <= 10856)
                    result.Add((ushort)id, false);
                else
                    return []; // 紧凑表或分段变化，等待重新核对；不能把 false 一律解读成未采集。
                previous = id;
            }
            return result.Count == 1160 && result.ContainsKey(823) && result.ContainsKey(10187) ? result : [];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 附加表不可读不影响目录、地点与笔记入口。
            reportFault?.Invoke(ex);
            return [];
        }
    }
}
