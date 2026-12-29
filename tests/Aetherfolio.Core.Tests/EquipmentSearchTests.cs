using Aetherfolio.Core;

static class EquipmentSearchTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Equipment search assertion failed.");
    }
    private static void Throws<T>(Action action) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private static uint Mask(params ItemEquipmentSlot[] slots) => slots.Aggregate(0u, (mask, slot) => mask | (1u << (int)slot));
    private static ItemBrowser Browser()
    {
        ItemSearchFacts Facts(ItemEquipmentSearchFacts? equipment, string jobs = "CRP")
            => new(90, 600, 2, 1, true, false, true, true, jobs, "", equipment);
        CatalogItem[] items = [
            new(10, "作业帽", "头部防具", true, Facts: Facts(new(Mask(ItemEquipmentSlot.Head), 2, true))),
            new(20, "戒指", "戒指", true, Facts: Facts(new(Mask(ItemEquipmentSlot.LeftFinger, ItemEquipmentSlot.RightFinger), 0, false))),
            new(30, "连体装", "身体防具", false, Facts: Facts(new(Mask(ItemEquipmentSlot.Body, ItemEquipmentSlot.Head), 1, false), "WHM")),
            new(40, "未知装备", "防具", false, Facts: Facts(null)),
            new(50, "材料", "木材", false, Facts: new(1, 1, 1, 0, true, false, false, false)),
            new(60, "缺少元数据", "", false),
            new(70, "无效定义", "防具", false, Facts: Facts(new(0, 0, false)))];
        return new(items, new("test", "test", DataQuality.Unknown), [], new());
    }
    private static uint[] Ids(ItemBrowser browser, ItemSearchOptions? options = null, string text = "", bool regex = false,
        ItemQualityFilter quality = ItemQualityFilter.Any)
        => browser.Query(new(Text: text, Scope: ItemBrowseScope.Catalog, Options: options, UseRegex: regex, Quality: quality))
            .Rows.Select(x => x.Key.ItemId).Order().ToArray();
    public static void Register(Action<string, Action> test)
    {
        test("Equipment slot filters retain multi-slot and both finger definitions without conflating non-equipment", () =>
        {
            var browser = Browser();
            Check(Ids(browser, text: "[slot:head]").SequenceEqual(new uint[] { 10, 30 }));
            Check(Ids(browser, text: "[slot:body]").SequenceEqual(new uint[] { 30 }));
            foreach (var slot in new[] { ItemEquipmentSlot.LeftFinger, ItemEquipmentSlot.RightFinger })
                Check(Ids(browser, text: "[slot:" + slot + "]").SequenceEqual(new uint[] { 20 }));
            Check(Ids(browser, text: "[slot:feet]").Length == 0);
        });
        test("Zero materia is a real equipment condition and false overmelding never matches unknown facts", () =>
        {
            var browser = Browser();
            Check(Ids(browser).Length == 7);
            Check(Ids(browser, new(MaxMateriaSlots: 0)).SequenceEqual(new uint[] { 20 }));
            Check(Ids(browser, new(MinMateriaSlots: 0)).SequenceEqual(new uint[] { 10, 20, 30 }));
            Check(Ids(browser, new(AdvancedMelding: false)).SequenceEqual(new uint[] { 20, 30 }));
            Check(Ids(browser, new(AdvancedMelding: true)).SequenceEqual(new uint[] { 10 }));
            Check(Ids(browser, new(MinMateriaSlots: 1, MaxMateriaSlots: 1)).SequenceEqual(new uint[] { 30 }));
        });
        test("Equipment options intersect regex exact IDs quality and ordinary query expressions", () =>
        {
            var browser = Browser();
            var options = new ItemSearchOptions(Equippable: true, MinMateriaSlots: 2);
            Check(Ids(browser, options, "^作业", true).SequenceEqual(new uint[] { 10 }));
            Check(Ids(browser, options, "30", true).Length == 0);
            Check(Ids(browser, options, "10", true, ItemQualityFilter.Hq).SequenceEqual(new uint[] { 10 }));
            var page = browser.Query(new(Scope: ItemBrowseScope.Catalog, Options: options));
            Check(page.Rows.Single().CatalogQualities is { MatchesNq: true, MatchesHq: true });
            Check(Ids(browser, text: "[slot:HeAd] [materia:1-2] [overmeld:false] [job:WHM]").SequenceEqual(new uint[] { 30 }));
            Check(Ids(browser, text: "[materia:0] [overmeld:false]").SequenceEqual(new uint[] { 20 }));
            Check(Ids(browser, text: "[slot:body] [slot:head]").SequenceEqual(new uint[] { 30 }));
        });
        test("Invalid equipment ranges enum values and numeric slot aliases fail with bounded query errors", () =>
        {
            foreach (var options in new[] { new ItemSearchOptions(MinMateriaSlots: -1), new(MaxMateriaSlots: 6),
                new(MinMateriaSlots: 3, MaxMateriaSlots: 2) })
                Throws<ItemQueryException>(() => new ItemSearchExpression("", true, options));
            foreach (var text in new[] { "[materia:6]", "[materia:-1]", "[materia:2-1]", "[materia:1-a]", "[slot:2]", "[slot:nonsense]", "[overmeld:maybe]" })
                Throws<ItemQueryException>(() => new ItemSearchExpression(text));
            Check(!new ItemEquipmentSearchFacts(uint.MaxValue, 1, true).IsValid);
            Check(!new ItemEquipmentSearchFacts(Mask(ItemEquipmentSlot.Head), 6, false).IsValid);
            Check(!new ItemEquipmentSearchFacts(0, 0, false).IsValid);
        });
        test("Saved equipment filters round trip zero ranges and reject invalid definitions without mutating stored conditions", () =>
        {
            var directory = Path.Combine(Path.GetTempPath(), "af-equipment-filter-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var store = new PersonalDataStore(Path.Combine(directory, "personal.json"));
                var data = new PersonalData();
                var filter = new ItemBrowseFilter(Text: "戒指", Scope: ItemBrowseScope.Catalog, UseRegex: true,
                    Options: new(Equippable: true, MinMateriaSlots: 0, MaxMateriaSlots: 0, AdvancedMelding: false));
                var saved = SavedItemFilterRegistry.Create(data, "无孔戒指", filter);
                store.Save(data);
                var loaded = store.Load().Data.SavedFilters.Single();
                Check(loaded.Id == saved.Id && loaded.Filter == filter);
                Check(Browser().Query(loaded.Filter.ToQuery()).Rows.Single().Key.ItemId == 20);
                foreach (var invalid in new[] { filter with { Options = new(MinMateriaSlots: 6) },
                    filter with { Text = "[slot:unknown]", UseRegex = false } })
                    Throws<InvalidDataException>(() => SavedItemFilterRegistry.Create(data, "错误", invalid));
                Check(data.SavedFilters.Count == 1 && store.Load().Data.SavedFilters.Single().Filter == filter);
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        });
    }
}
