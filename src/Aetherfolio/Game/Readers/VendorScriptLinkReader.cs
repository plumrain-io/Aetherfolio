namespace Aetherfolio.Game;

internal enum VendorHandlerKind : ushort
{
    GilShop = 0x0004,
    CustomTalk = 0x000B,
    Array = 0x000D,
    GrandCompanyShop = 0x0016,
    SpecialShop = 0x001B,
    FreeCompanyCreditShop = 0x002A,
    TopicSelect = 0x0032,
    DisposalShop = 0x0035,
    PreHandler = 0x0036,
    InclusionShop = 0x003A,
    CollectablesShop = 0x003B,
    CustomTalkNestHandlers = 0x0100,
    // 仅用于内部入口图，不是游戏事件处理器类型。
    InclusionCategory = 0xFF00,
}

internal readonly record struct VendorHandler(VendorHandlerKind Kind, uint RowId);

/// <summary>仅解析已核实的商店参数命名；不解释脚本条件或角色资格。</summary>
internal static class VendorScriptLinkReader
{
    public static bool TryResolve(string instruction, uint argument, Func<VendorHandler, bool> exists,
        out VendorHandler handler)
    {
        handler = default;
        if (argument == 0 || string.IsNullOrEmpty(instruction) || instruction.Length > 64)
            return false;
        var kind = (VendorHandlerKind)(argument >> 16);
        var supported = kind switch
        {
            VendorHandlerKind.GilShop => instruction == "SHOP_HANDLER_ID"
                || Numbered(instruction, "SHOP") || Numbered(instruction, "SHOP_")
                || Numbered(instruction, "REPLICA_SHOP"),
            VendorHandlerKind.SpecialShop => Numbered(instruction, "SHOP") || Numbered(instruction, "SHOP_")
                || Numbered(instruction, "SPECIAL_SHOP")
                || instruction is "MATERIASHOP" or "MOBSHOP1" or "MOBSHOP2"
                    or "SHOP_BATTLE" or "SHOP_BATTLE2" or "SHOP_COMMON" or "SHOP_GATHERING"
                    or "SHOP_GATHERING2" or "SHOP_SPOIL"
                    or "SPSHOP_HANDLER_ID" or "SPSHOP2_HANDLER_ID" or "SPSHOP3_HANDLER_ID" or "SPSHOP4_HANDLER_ID"
                    or "DEEP_DUNGEON_TOKEN_SHOP" or "DEEP_DUNGEON_TOKEN2_SHOP" or "DEEP_DUNGEON_WEAPON_SHOP"
                    or "DEEP_DUNGEON1_TOKEN_SHOP" or "DEEP_DUNGEON1_WEAPON_SHOP"
                    or "DEEP_DUNGEON2_TOKEN_SHOP" or "DEEP_DUNGEON2_WEAPON_SHOP",
            VendorHandlerKind.FreeCompanyCreditShop => instruction == "NEST_HANDLER_FCCSHOP",
            VendorHandlerKind.DisposalShop => instruction == "SHOP_DISPOSAL",
            _ => false,
        };
        if (!supported)
            return false;
        // 这些Excel表的RowId包含处理器类型，不能截成低16位；还须核对目标表存在。
        var candidate = new VendorHandler(kind, argument);
        if (!exists(candidate))
            return false;
        handler = candidate;
        return true;
    }

    private static bool Numbered(string value, string prefix)
    {
        if (!value.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        var suffix = value.AsSpan(prefix.Length);
        if (suffix.Length is < 1 or > 2)
            return false;
        foreach (var c in suffix)
            if (c is < '0' or > '9')
                return false;
        return true;
    }
}
