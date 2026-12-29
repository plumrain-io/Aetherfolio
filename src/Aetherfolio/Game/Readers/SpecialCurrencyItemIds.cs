namespace Aetherfolio.Game;

/// <summary>已核实的特殊货币桶编号；不是普通物品ID，也不是神典石编号。</summary>
internal static class SpecialCurrencyItemIds
{
    // CurrencyManager.SpecialItemBucket 是独立编号空间；映射经当前游戏静态表核对。
    // 新编号保持未知；此映射不读取原生货币容器或当前角色余额。
    public static uint? Resolve(uint currency) => currency switch
    {
        1 => 25199,
        2 => 33913,
        3 => 25200,
        4 => 33914,
        5 => 10307,
        6 => 41784,
        7 => 41785,
        _ => null,
    };
}
