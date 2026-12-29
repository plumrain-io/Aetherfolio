namespace Aetherfolio.Core;

/// <summary>
/// 单角色物品提示按持有者汇总时的最大位置行数。
/// 背包、装备中、兵装库、鸟包和 10 个雇员各占一行；不跨角色统计。
/// </summary>
public static class ItemTooltipLimits
{
    public const int MaximumLocationRows = 14;
}
