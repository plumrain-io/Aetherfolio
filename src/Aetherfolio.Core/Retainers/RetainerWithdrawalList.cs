namespace Aetherfolio.Core;

/// <summary>可编辑/保存的需求与一次执行的剩余量分离，修改及合并先完整验证后发布。</summary>
public static class RetainerWithdrawalList
{
    public const int MaximumEntries = 200;
    public const long MaximumQuantity = 999999;

    public static IReadOnlyList<RetainerWithdrawalItem> Validate(IEnumerable<RetainerWithdrawalItem> items)
    {
        var rows = items.Take(MaximumEntries + 1).ToArray();
        if (rows.Length > MaximumEntries || rows.Any(x => x is null || x.ItemId < 2
            || x.Quantity is < 1 or > MaximumQuantity) || rows.Select(x => x.Key).Distinct().Count() != rows.Length)
            throw new ArgumentException("retainer.withdraw.invalid");
        return Array.AsReadOnly(rows);
    }

    public static IReadOnlyList<RetainerWithdrawalItem> Merge(IEnumerable<RetainerWithdrawalItem> current,
        IEnumerable<RetainerWithdrawalItem> additions)
    {
        var merged = Validate(current).ToDictionary(x => x.Key, x => x.Quantity);
        foreach (var row in Validate(additions))
        {
            var quantity = checked(merged.GetValueOrDefault(row.Key) + row.Quantity);
            if (quantity > MaximumQuantity)
                throw new ArgumentException("retainer.withdraw.invalid");
            merged[row.Key] = quantity;
        }
        return Validate(merged.Select(x => new RetainerWithdrawalItem(x.Key.ItemId, x.Value, x.Key.IsHQ)));
    }

    public static bool CanPrepare(InventoryOrganizationEntry entry) => !entry.Completed && !entry.Row.Protected
        && entry.Origin?.Source is null or "retainer" && entry.Destination?.Source is null or "current"
        && entry.Row.Locations.Any(x => x.Source == "retainer" && x.Quantity > 0 && x.Item == entry.Row.Key
            && (entry.Origin == null || entry.Origin.Value.Owner == x.Owner));

    /// <summary>未指定时同一雇员/物品只取最新记录；有指定时不能让旧的全量条目扩大预览。</summary>
    public static IReadOnlyList<RetainerWithdrawalItem> FromChecklist(IEnumerable<InventoryOrganizationEntry> entries)
    {
        var result = new List<RetainerWithdrawalItem>();
        foreach (var group in entries.Where(x => !x.Completed).GroupBy(x => x.Row.Key))
        {
            var specified = group.Where(x => x.Origin != null || x.Destination != null || x.Requested != null).ToArray();
            if (specified.Length > 1 && specified.Select(x => (x.Origin, x.Destination, x.Requested, x.BoundSlot)).Distinct().Count() > 1)
                throw new ArgumentException("Conflicting checklist sources.");
            IEnumerable<InventoryOrganizationEntry> selected = specified.Length == 0 ? group : specified;
            var amount = selected.Where(CanPrepare).OrderByDescending(x => x.CreatedAt)
                .SelectMany(entry => entry.Row.Locations.Where(x => x.Source == "retainer" && x.Item == group.Key
                        && (entry.Origin == null || entry.Origin.Value.Owner == x.Owner))
                    .GroupBy(x => x.Owner).Select(g => (Owner: g.Key, Quantity: g.Sum(x => x.Quantity))))
                .GroupBy(x => x.Owner).Sum(g => g.First().Quantity);
            if (specified.FirstOrDefault() is { } choice)
            {
                amount = Math.Min(amount, choice.BoundSlot?.Quantity ?? long.MaxValue);
                amount = Math.Min(amount, choice.Requested ?? long.MaxValue);
            }
            if (amount > 0)
                result.Add(new(group.Key.ItemId, amount, group.Key.IsHQ));
        }
        return Validate(result);
    }
}
