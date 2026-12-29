using Aetherfolio.Game;

static class VendorScriptLinkTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Vendor script link assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Vendor script links preserve the complete encoded Excel row ID", () =>
        {
            foreach (var (instruction, id, kind) in new[]
            {
                ("REPLICA_SHOP0", 0x00040306u, VendorHandlerKind.GilShop),
                ("MATERIASHOP", 0x001B0003u, VendorHandlerKind.SpecialShop),
                ("NEST_HANDLER_FCCSHOP", 0x002A0002u, VendorHandlerKind.FreeCompanyCreditShop),
                ("SHOP_DISPOSAL", 0x00350001u, VendorHandlerKind.DisposalShop),
            })
            {
                Check(VendorScriptLinkReader.TryResolve(instruction, id, h => h.RowId == id && h.Kind == kind, out var link));
                Check(link.RowId == id && link.Kind == kind);
            }
        });
        test("Vendor script links reject missing targets and mismatched parameter types", () =>
        {
            Check(!VendorScriptLinkReader.TryResolve("SHOP0", 0x001B0066, _ => false, out var link) && link == default);
            Check(!VendorScriptLinkReader.TryResolve("REPLICA_SHOP0", 0x001B0066, _ => throw new Exception(), out _));
            Check(!VendorScriptLinkReader.TryResolve("SHOP_DISPOSAL", 0x00040306, _ => throw new Exception(), out _));
            Check(!VendorScriptLinkReader.TryResolve("SHOP_HANDLER_ID", 0x00340003, _ => throw new Exception(), out _));
        });
        test("Vendor script links do not treat arbitrary numbers or instructions as handlers", () =>
        {
            foreach (var instruction in new[] { "", "QUEST", "FATESHOP_REWARD", "MATERIALIZE", "PROCUREMENT_MISSION",
                "SHOP_REWARD", "SHOP0_EXTRA", "shop0", "SHOP", "SHOP_", "SHOP_999", "SHOP_１" })
                Check(!VendorScriptLinkReader.TryResolve(instruction, 0x001B0066, _ => throw new Exception(), out _));
            Check(!VendorScriptLinkReader.TryResolve("SHOP0", 0x66, _ => throw new Exception(), out _));
            Check(!VendorScriptLinkReader.TryResolve("SHOP0", 0, _ => throw new Exception(), out _));
        });
        test("Vendor script numbered families and deep dungeon references use the same checked resolver", () =>
        {
            foreach (var instruction in new[] { "SHOP0", "SHOP12", "SHOP_0", "SHOP_10", "SPECIAL_SHOP3",
                "SPSHOP4_HANDLER_ID", "DEEP_DUNGEON_TOKEN2_SHOP", "DEEP_DUNGEON2_WEAPON_SHOP" })
                Check(VendorScriptLinkReader.TryResolve(instruction, 0x001B0066, _ => true, out _));
        });
        test("Vendor script links integrate with graph deduplication and keep alternative entry quests", () =>
        {
            var graph = new VendorEntryGraph<VendorHandler>();
            var first = new VendorHandler(VendorHandlerKind.CustomTalk, 0x000B0001);
            var second = new VendorHandler(VendorHandlerKind.CustomTalk, 0x000B0002);
            graph.AddRoot(first);
            graph.AddRoot(second);
            graph.SetQuest(first, new(Aetherfolio.Core.VendorConditionKind.EntryQuest, 10, "Quest"));
            Check(VendorScriptLinkReader.TryResolve("SHOP0", 0x001B0066, _ => true, out var shop));
            Check(graph.AddLink(first, shop));
            Check(!graph.AddLink(first, shop));
            Check(!graph.AddLink(second, shop));
            var routes = graph.Resolve(default)[shop];
            Check(!routes.Incomplete && routes.Paths.Count == 2);
            Check(routes.Paths.Any(x => x.Requirements.Count == 0) && routes.Paths.Any(x => x.Requirements.SingleOrDefault()?.Id == 10));
        });
    }
}
