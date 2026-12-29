using Aetherfolio.Core;

namespace Aetherfolio.UI;

internal enum PreviewQuantityKind
{
    CapturedStack, EstimatedStack, ItemTotal
}
internal sealed record StoragePreviewCell(ItemKey Item, long Quantity, PreviewQuantityKind Kind);
internal sealed record StorageIllustrativeGroup(string Source, int Owner, bool HasRawPositions,
    IReadOnlyList<StoragePreviewCell> Cells, int OmittedRows)
{
    public int PageCount => (Cells.Count + 34) / 35;
}

/// <summary>仅供UI示意；不生成StorageSlot/Location，不参与占格、空位或优化计算。</summary>
internal static class StorageIllustrativeGrid
{
    // 正常雇员不超过175堆。损坏/异常数量也不能展开为无界图标或阻塞绘制线程。
    internal const int MaximumCells = 350;
    public static IReadOnlyList<StorageIllustrativeGroup> Build(IEnumerable<StorageContainer> containers,
        Func<uint, uint?> stackSize)
    {
        var result = new List<StorageIllustrativeGroup>();
        foreach (var owner in containers.Where(x => x.Source != "armory" && x.PositionKind != SlotPositionKind.Display && x.Container is not (2001 or 12001 or 12002))
            .GroupBy(x => (x.Source, x.Owner)))
        {
            var rows = new List<StoragePreviewCell>();
            // 已采到存储位但缺少显示排序时保留每个真实堆，不重新合并家具等物品。
            rows.AddRange(owner.Where(x => x.PositionKind == SlotPositionKind.Storage).OrderBy(x => x.Container)
                .SelectMany(x => x.Locations.OrderBy(s => s.Slot)).Select(x => new StoragePreviewCell(x.Item, x.Quantity, PreviewQuantityKind.CapturedStack)));
            rows.AddRange(owner.Where(x => x.PositionKind == SlotPositionKind.Unknown).SelectMany(x => x.Locations)
                .GroupBy(x => x.Item).OrderBy(x => x.Key.ItemId).ThenBy(x => x.Key.IsHQ)
                .Select(x => new StoragePreviewCell(x.Key, checked(x.Sum(s => s.Quantity)), PreviewQuantityKind.ItemTotal)));
            var cells = new List<StoragePreviewCell>();
            var included = Math.Min(rows.Count, MaximumCells);
            for (var i = 0; i < included; i++)
            {
                var row = rows[i];
                if (row.Kind == PreviewQuantityKind.CapturedStack)
                {
                    cells.Add(row);
                    continue;
                }
                var limit = stackSize(row.Item.ItemId);
                if (limit is null or 0)
                {
                    cells.Add(row);
                    continue;
                }
                // 为后续物品各保留一个图标；超限部分明确显示为物品总量，绝不伪装成一堆。
                var budget = MaximumCells - cells.Count - (included - i - 1);
                var remaining = row.Quantity;
                while (remaining > 0 && budget-- > 0)
                {
                    var aggregate = budget == 0 && remaining > limit.Value;
                    var quantity = aggregate ? remaining : Math.Min(remaining, limit.Value);
                    cells.Add(new(row.Item, quantity, aggregate ? PreviewQuantityKind.ItemTotal : PreviewQuantityKind.EstimatedStack));
                    remaining -= quantity;
                }
            }
            result.Add(new(owner.Key.Source, owner.Key.Owner, owner.Any(x => x.PositionKind == SlotPositionKind.Storage),
                cells.AsReadOnly(), rows.Count - included));
        }
        return result.AsReadOnly();
    }
}
