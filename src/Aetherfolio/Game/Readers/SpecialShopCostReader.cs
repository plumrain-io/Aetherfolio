using Aetherfolio.Core;

namespace Aetherfolio.Game;

/// <summary>只解析静态兑换成本；回调及辅助索引由本次来源读取持有。</summary>
internal sealed class SpecialShopCostReader(
    Func<uint, (bool HasName, bool CanBeHq)?> item,
    Func<uint, uint?> tomestone)
{
    public VendorCost Read(uint id, uint quantity, byte type, ushort collectability)
    {
        // 以明确的成本类型区分编号空间，不用UseCurrencyType或编号大小猜货币。
        // FFCS AgentInclusionShop.Item明确标注0=物品、1=HQ、2=神典石、3=特殊货币。
        // 当前没有已核实的收藏价值成本样本，不能丢掉门槛并当作普通交付物。
        if (id == 0 || quantity == 0 || collectability != 0)
            return Unknown(quantity);
        var itemId = type switch
        {
            0 or 1 => id,
            2 => tomestone(id),
            3 => SpecialCurrencyItemIds.Resolve(id),
            _ => null,
        };
        if (itemId is not { } resolvedId || resolvedId == 0
            || item(resolvedId) is not { } definition
            || !definition.HasName
            || type == 1 && !definition.CanBeHq)
            return Unknown(quantity);
        // 显示名称沿用公共物品目录；来源只保存ID和品质，不重复持有数千份名称。
        return new(resolvedId, quantity, "")
        {
            IsHQ = type == 1
        };
    }

    internal static Dictionary<uint, uint?> IndexTomestones(
        IEnumerable<(uint Currency, uint Item)> rows, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = new Dictionary<uint, uint?>();
        foreach (var (currency, itemId) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (currency == 0)
                continue;
            uint? candidate = itemId == 0 ? null : itemId;
            if (!result.TryAdd(currency, candidate) && result[currency] != candidate)
                result[currency] = null;
        }
        return result;
    }

    private static VendorCost Unknown(uint quantity) => new(null, quantity, "", false);
}
