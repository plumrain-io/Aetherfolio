using System.Diagnostics;

using Aetherfolio.Core;

var tests = new List<(string Name, Func<Task> Run)>();
void Test(string name, Action test) => tests.Add((name, () =>
{
    test();
    return Task.CompletedTask;
}
));
void TestAsync(string name, Func<Task> test) => tests.Add((name, test));
FishAndExternalReferenceTests.Register(Test);
void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected {expected}; actual {actual}.");
}
void True(bool condition)
{
    if (!condition)
        throw new Exception("Expected true.");
}
void Throws<T>(Action action) where T : Exception
{
    try
    {
        action();
    }
    catch (T)
    {
        return;
    }
    throw new Exception($"Expected {typeof(T).Name}.");
}
InventorySnapshot Empty() => new("test.complete", "mock", DataQuality.Fresh, isComplete: true);
MaterialRequirement Row(MaterialPlan plan, uint id, bool hq = false) => plan.Requirements.Single(x => x.Item == new ItemKey(id, hq));

Test("Search, resource and clipboard boundaries handle missing inputs explicitly", () =>
{
    Throws<ArgumentNullException>(() => _ = new ItemSearchExpression(null!));
    Throws<ArgumentNullException>(() => ItemNameSearchIndex.Build(null!));
    True(!ItemNameSearchName.IsPhoneticQuery(null!));
    Throws<ArgumentNullException>(() => _ = new ItemBrowser([], null!, [], new PersonalData()));
    Throws<ArgumentNullException>(() => _ = new ItemBrowser([], Empty(), [], null!));
    Throws<ArgumentNullException>(() => TextResourceValidator.GetPlaceholders(null!));
    Throws<ArgumentNullException>(() => RetainerWithdrawal.Parse(null!));
});
Test("Production UI resources construct with semantic keys and every template formats", () =>
{
    var localizer = new TextLocalizer(Aetherfolio.Infrastructure.UiText.Resources);
    foreach (var key in new[] { "common.remove", "page.refresh.inventory", "page.refresh.optimization",
        "retainer.page.bagUsage", "retainer.page.bagUsed", "retainer.page.bagPartial",
        "retainer.page.bagQuantityOnly", "retainer.page.inventoryUnread", "retainer.page.market",
        "retainer.page.marketListings", "retainer.page.marketHint",
        "storage.capturedAtLabel", "storage.recorded", "ui.retainerState.unobserved",
        "craftingList.catalogUnavailable", "craftingList.unknownRecipe", "craftingList.viewSources",
        "craftingList.viewSourcesHint" })
        True(localizer.Resources.ContainsKey(key));
    foreach (var pair in localizer.Resources)
    {
        var values = TextResourceValidator.GetPlaceholders(pair.Value).ToDictionary(x => x, _ => (object?)1);
        // Tooltip 分组标题使用方括号作为原生提示中的视觉边界；其他资源仍禁止以
        // 方括号开头，以便发现未翻译/占位回退文本。
        True(pair.Key == "info.tooltipItemLocations" || !localizer.T(pair.Key, values).StartsWith("["));
    }
    foreach (var quality in Enum.GetValues<DataQuality>())
        True(localizer.Resources.ContainsKey("ui.inventoryQuality." + quality.ToString().ToLowerInvariant()));
    foreach (var state in Enum.GetValues<IntegrationState>())
    {
        var name = state.ToString();
        True(localizer.Resources.ContainsKey("ui.integrationState." + char.ToLowerInvariant(name[0]) + name[1..]));
    }
});
Test("Production English resources load and preserve placeholders", () =>
{
    var bundles = Aetherfolio.Infrastructure.UiText.LoadAll();
    True(bundles.ContainsKey("zh-CN"));
    True(bundles.ContainsKey("en-US"));
    var localizer = new TextLocalizer(bundles);
    True(localizer.SetLocale("en-US"));
    Equal("Save personal strategy", localizer.T("common.save"));
    Equal("Targeted retainer ventures (3)", localizer.T("info.ventures", new
    {
        count = 3
    }));
    Equal("English", localizer.T("settings.locale.enUS"));
});
Test("External locale bundles load by locale resource name and require complete compatible templates", () =>
{
    var baseResources = new Dictionary<string, string>
    {
        ["test.locale.value"] = "{count} items",
        ["test.locale.fixed"] = "ready",
    };
    var translated = new Dictionary<string, string>
    {
        ["test.locale.value"] = "{count} objets",
        ["test.locale.fixed"] = "prêt",
    };
    var text = new TextLocalizer(new Dictionary<string, IReadOnlyDictionary<string, string>>
    {
        ["zh-CN"] = baseResources,
        ["fr-FR"] = translated,
    });
    Equal(2, text.AvailableLocales.Count);
    Equal("1 items", text.T("test.locale.value", new
    {
        count = 1
    }));
    True(text.SetLocale("fr-fr"));
    Equal("1 objets", text.T("test.locale.value", new
    {
        count = 1
    }));
    Throws<ArgumentException>(() => new TextLocalizer(new Dictionary<string, IReadOnlyDictionary<string, string>>
    {
        ["zh-CN"] = baseResources,
        ["fr-FR"] = new Dictionary<string, string> { ["test.locale.value"] = "{name}" },
    }));
});

Test("Item identity separates HQ without slot dependence", () =>
{
    True(new ItemKey(1) != new ItemKey(1, true));
    Equal(new ItemKey(1, true), new ItemKey(1, true));
});
Test("Artisan export preserves recipe identity, craft count and stable fields", () =>
{
    var json = ArtisanImportSerializer.Serialize("测试清单",
        [new CraftingListEntry(20, 2), new CraftingListEntry(10, 3)]);
    using var document = System.Text.Json.JsonDocument.Parse(json);
    var root = document.RootElement;
    Equal(0U, root.GetProperty("ID").GetUInt32());
    Equal("测试清单", root.GetProperty("Name").GetString());
    var recipes = root.GetProperty("Recipes");
    Equal(2, recipes.GetArrayLength());
    Equal(10U, recipes[0].GetProperty("ID").GetUInt32());
    Equal(3, recipes[0].GetProperty("Quantity").GetInt32());
    Equal(20U, recipes[1].GetProperty("ID").GetUInt32());
    Equal(false, recipes[0].GetProperty("ListItemOptions").GetProperty("NQOnly").GetBoolean());
    Equal(true, root.GetProperty("TidyAfter").GetBoolean());
});
Test("Artisan export merges duplicate recipes without converting by output yield", () =>
{
    var normalized = ArtisanImportSerializer.Normalize(
        [new CraftingListEntry(42, 2), new CraftingListEntry(42, 3)]);
    Equal(1, normalized.Count);
    Equal(new CraftingListEntry(42, 5), normalized[0]);
    var json = ArtisanImportSerializer.Serialize("", [new CraftingListEntry(42, 5)]);
    True(json.Contains("\"Quantity\": 5", StringComparison.Ordinal));
    True(json.Contains("\"Name\": \"Aetherfolio Crafting List\"", StringComparison.Ordinal));
    Throws<ArgumentOutOfRangeException>(() => ArtisanImportSerializer.Normalize([new CraftingListEntry(0, 1)]));
    Throws<ArgumentOutOfRangeException>(() => ArtisanImportSerializer.Normalize([new CraftingListEntry(42, 9000), new CraftingListEntry(42, 1000)]));
});
Test("Direct material analysis aggregates only first-level ingredients", () =>
{
    var recipes = new[]
    {
        new Recipe(10, new(100), 3, [new(new(1), 2), new(new(2), 1)]),
        new Recipe(20, new(200), 5, [new(new(1), 4)]),
        new Recipe(30, new(300), 1, [new(new(100), 9)]),
    };
    var result = CraftingMaterialAnalyzer.Analyze(
        [new CraftingListEntry(10, 2), new CraftingListEntry(20, 3)], recipes);
    Equal(2, result.Requirements.Count);
    Equal(16L, result.Requirements.Single(x => x.Item == new ItemKey(1)).RequiredQuantity);
    Equal(2L, result.Requirements.Single(x => x.Item == new ItemKey(2)).RequiredQuantity);
    True(result.IsComplete);
    // The ingredient of recipe 10 is not recursively expanded through recipe 30.
    True(!result.Requirements.Any(x => x.Item == new ItemKey(100)));
});
Test("Direct material analysis reports unknown recipes without inventing materials", () =>
{
    var result = CraftingMaterialAnalyzer.Analyze(
        [new CraftingListEntry(99, 2)],
        [new Recipe(10, new(100), 1, [new(new(1), 1)])]);
    True(!result.IsComplete && result.UnknownRecipeIds.SequenceEqual([99U]));
    Equal(0, result.Requirements.Count);
});
Test("Material source candidates preserve quality, conditional offers, and unavailable evidence", () =>
{
    var knowledge = new ItemKnowledgeIndex(
        [new(1, 10, 1, "木工", 20, [new(2, 1)], true), new(2, 10, 1, "锻铁", 10, [new(3, 1)], false)],
        [new(1, "商人", 10, "金币商店", VendorKind.Gil, [new(new(10), 1)], [], [], false),
         new(2, "兑换商", 11, "条件兑换", VendorKind.Exchange, [new(new(10, true), 1)], [new(20, 5, "代币")], [], true)],
        gathering: [new(10, 100, 200, 300, "采集点", "采矿", 50, null, null, 0, false, false,
            new(1, 2, 1, 0, 1, "地区"), GatheringLocationKind.Node, GatheringSchedule.Unknown)]);
    var hq = MaterialSourceResolver.Resolve(new(10, true), knowledge);
    True(hq.VendorOffers.Single().Conditional);
    True(hq.OtherQualityVendorOffers.Single().Kind == VendorKind.Gil);
    True(hq.RecipeSources.Single().CanHq && hq.OtherQualityRecipeSources.Single().CanHq == false);
    True(hq.GatheringSources.Count == 1 && hq.HasEvidence);
    var nq = MaterialSourceResolver.Resolve(new(10), knowledge);
    True(nq.VendorOffers.Single().Kind == VendorKind.Gil && nq.RecipeSources.Count == 2);
    True(!MaterialSourceResolver.Resolve(new(99), new([], [], vendorDataAvailable: false,
        gatheringDataAvailable: false, fishingDataAvailable: false)).VendorDataAvailable);
    True(!MaterialSourceResolver.Resolve(new(99), knowledge).HasEvidence);
    var summary = MaterialSourceResolver.Summarize(hq);
    True(summary.Known.HasFlag(MaterialSourceKind.Vendor));
    True(summary.Known.HasFlag(MaterialSourceKind.Recipe));
    True(summary.Known.HasFlag(MaterialSourceKind.Gathering));
    True(summary.OtherQuality.HasFlag(MaterialSourceKind.Vendor));
    True(!summary.HasNoRecord);
    var unavailable = MaterialSourceResolver.Summarize(
        MaterialSourceResolver.Resolve(new(99), new([], [], vendorDataAvailable: false,
            gatheringDataAvailable: false, fishingDataAvailable: false, ventureDataAvailable: false,
            collectableDataAvailable: false)));
    True(unavailable.Unavailable.HasFlag(MaterialSourceKind.Vendor));
    True(unavailable.Unavailable.HasFlag(MaterialSourceKind.Gathering));
    True(unavailable.HasUnavailableSource);
    True(!unavailable.HasNoRecord);
});
Test("Unavailable and partial inventory do not become zero", () =>
{
    Equal<long?>(null, new InventorySnapshot("source", "mock", DataQuality.Unavailable).GetCount(new(1)).Quantity);
    Equal<long?>(null, new InventorySnapshot("source", "mock", DataQuality.Fresh).GetCount(new(1)).Quantity);
    Equal<long?>(0, Empty().GetCount(new(1)).Quantity);
    Throws<ArgumentException>(() => new InventoryCount(0, DataQuality.Unavailable));
    Throws<ArgumentOutOfRangeException>(() => new InventoryCount(0, (DataQuality)99));
    Throws<ArgumentOutOfRangeException>(() => new InventorySnapshot("source", "mock", (DataQuality)99));
});
Test("Snapshot copies input and preserves stale evidence", () =>
{
    var counts = new Dictionary<ItemKey, long> { [new(1)] = 7 };
    var snapshot = new InventorySnapshot("source", "mock", DataQuality.Stale, counts, true);
    counts[new(1)] = 0;
    Equal<long?>(7, snapshot.GetCount(new(1)).Quantity);
    Equal(DataQuality.Stale, snapshot.GetCount(new(1)).Quality);
});
Test("Armoire requires two complete stable visible reads; stale, interrupted and foreign checks are not negatives", () =>
{
    var state = new CabinetObservation();
    var time = DateTimeOffset.UtcNow;
    var scope = System.Collections.Frozen.FrozenSet.ToFrozenSet(new uint[] { 0, 3, 1047, 1048, 1200 });
    var items = new HashSet<uint> { 0, 1200 };
    state.Observe(1, scope, items, time);
    state.Observe(1, scope, items, time.AddMilliseconds(100));
    True(state.Current == null && state.Last == null);
    state.Observe(2, scope, items, time.AddSeconds(1));
    True(state.Current == null);
    state.Observe(2, scope, items, time.AddSeconds(2));
    var confirmed = state.Current;
    True(confirmed?.Contains(0) == true && confirmed.Contains(3) == false && confirmed.Contains(2) == null);
    True(confirmed?.Contains(1047) == false && confirmed.Contains(1048) == null && confirmed.Contains(1200) == true);
    items.Clear();
    state.Observe(2, scope, items, time.AddSeconds(3));
    True(state.Current == null && state.Last == confirmed && state.Last!.Contains(0) == true);
    state.Suspend();
    state.Observe(2, scope, items, time.AddSeconds(4));
    True(state.Current == null && state.VerifiedAt == time.AddSeconds(2));
    state.Observe(2, scope, [99], time.AddSeconds(5));
    True(state.Current == null && state.Last == confirmed);
    state.Reset();
    True(state.Current == null && state.Last == null && state.VerifiedAt == null);
});
Test("Armoire eligibility is independent of ownership and missing coverage; equipment marks stay per raw slot", () =>
{
    var row = new ItemBrowseRow(new(42, "ring", "gear", false), new(42), new(null, DataQuality.Unknown), 0, [], false, 0, false);
    var eligible = new ItemSearchExpression("", options: new(Cabinet: CabinetFilter.Eligible));
    var unknown = new ItemSearchExpression("", options: new(Cabinet: CabinetFilter.Unknown));
    True(!eligible.Matches(row) && unknown.Matches(row));
    True(eligible.Matches(row with
    {
        Item = row.Item with
        {
            Cabinet = new(0, "gear")
        }
    }));
    True(!unknown.Matches(row with
    {
        Item = row.Item with
        {
            Cabinet = CabinetEntry.NotApplicable
        }
    }));
    var at = DateTimeOffset.UtcNow;
    var marks = new EquipmentEvidence([new(3, 34, new(42), InstanceMark.Dyed)],
        Enumerable.Range(0, 140).Reverse().Select(i => new InventorySlotAddress(i / 35, i % 35)).ToArray(), at, [42]);
    True(marks.HasRegistration(42, at) && !marks.HasRegistration(43, at) && !marks.HasRegistration(42, at.AddSeconds(6)));
    var location = new StorageLocation("current", 0, 0, 0, 1, new(42), DataQuality.Fresh, SlotPositionKind.Display);
    Equal<InstanceMark?>(InstanceMark.Dyed, marks.Read(location, at));
    True(marks.HasMarkedInstance([location], at));
    True(!marks.HasMarkedInstance([location with { Slot = 1 }, location with { Source = "retainer", Owner = 1 }], at));
    True(!marks.HasMarkedInstance([location], at.AddSeconds(6)));
    True(marks.Read(location with
    {
        Slot = 1
    }, at) == null && marks.Read(location with
    {
        Item = new(42, true)
    }, at) == null);
    True(marks.Read(location with
    {
        Quality = DataQuality.Stale
    }, at) == null && marks.Read(location, at.AddSeconds(6)) == null);
});
Test("Bounded reverse usage counts direct and indirect recipes with cycles", () =>
{
    var index = new ItemKnowledgeIndex([
        new(1, 100, 1, "CRP", 20, [new(1, 1)]),
        new(2, 200, 1, "CRP", 40, [new(100, 1)]),
        new(3, 100, 1, "CRP", 30, [new(200, 1)])
    ], []);
    var use = index.Usage(1);
    Equal(1, use.DirectCount);
    Equal(2, use.IndirectCount);
    Equal(40, use.HighestLevel);
    True(use.HasCycle);
    True(index.Usage(999).DataAvailable);
});
Test("Crafting preview shares intermediate stock, reserves outputs first and rounds units", () =>
{
    Recipe[] recipes = [
        new(1, new(100), 3, [new(new(10), 2)]),
        new(2, new(200), 2, [new(new(10), 1)]),
        new(3, new(10), 3, [new(new(20), 4)])];
    var bag = new InventorySnapshot("bag", "mock", DataQuality.Fresh,
        new Dictionary<ItemKey, long> { [new(100)] = 5, [new(200)] = 1, [new(10)] = 3, [new(10, true)] = 50 }, true);
    CraftingSupplyGoal[] goals = [new(1, CraftingGoalKind.AdditionalItems, 4),
        new(2, CraftingGoalKind.StockTarget, 4), new(3, CraftingGoalKind.StockTarget, 2)];
    var plan = CraftingSupplyPlan.Build(goals, recipes, bag, new HashSet<ItemKey>());
    Equal(new CraftingBatch(new(100), 4, 0, 2, 2), plan.Batches[0]);
    Equal(new CraftingBatch(new(200), 4, 1, 2, 1), plan.Batches[1]);
    Equal(0L, plan.Batches[2].Crafts);
    Equal(6L, Row(plan.Materials, 10).RequiredQuantity);
    Equal<long?>(5, Row(plan.Materials, 10).MissingQuantity);
    Equal<long?>(2, Row(plan.Materials, 10).Crafts);
    Equal(8L, Row(plan.Materials, 20).RequiredQuantity);
    var ambiguous = CraftingSupplyPlan.Build([new(1, CraftingGoalKind.AdditionalCrafts, 2)],
        [.. recipes, recipes[2] with { RecipeId = 4 }], bag, new HashSet<ItemKey>());
    Equal(6L, ambiguous.Batches[0].Requested);
    Equal<long?>(1, ambiguous.Materials.Procurement.Single().MissingQuantity);
    Throws<InvalidOperationException>(() => CraftingSupplyPlan.Build(goals, recipes,
        new("bag", "mock", DataQuality.Stale), new HashSet<ItemKey>()));
});
Test("Shared intermediate batches aggregate before rounding", () =>
{
    Recipe[] recipes =
    [
        new(1, new(100), 1, [new(new(10), 1)]),
        new(2, new(200), 1, [new(new(10), 1)]),
        new(3, new(10), 3, [new(new(1), 2)]),
    ];
    var planner = new MaterialPlanner(recipes);
    var plan = planner.Expand([new(new(100), 1), new(new(200), 1)], Empty());
    Equal(2L, Row(plan, 10).RequiredQuantity);
    Equal<long?>(1, Row(plan, 10).Crafts);
    Equal(2L, Row(plan, 1).RequiredQuantity);
    Equal<long?>(2, Row(plan, 1).MissingQuantity);
    var reversed = planner.Expand([new(new(200), 1), new(new(100), 1)], Empty());
    True(plan.Requirements.SequenceEqual(reversed.Requirements));
});
Test("Inventory of intermediate reduces upstream craft inputs once", () =>
{
    var planner = new MaterialPlanner([new(1, new(10), 3, [new(new(1), 2)])]);
    var inventory = new InventorySnapshot("source", "mock", DataQuality.Fresh,
        new Dictionary<ItemKey, long> { [new(10)] = 2 }, true);
    var plan = planner.Expand([new(new(10), 5)], inventory);
    Equal<long?>(3, Row(plan, 10).MissingQuantity);
    Equal<long?>(1, Row(plan, 10).Crafts);
    Equal(2L, Row(plan, 1).RequiredQuantity);
});
Test("Inventory satisfying target does not create phantom ingredient rows", () =>
{
    var planner = new MaterialPlanner([new(1, new(10), 3, [new(new(1), 2)])]);
    var inventory = new InventorySnapshot("source", "mock", DataQuality.Fresh,
        new Dictionary<ItemKey, long> { [new(10)] = 6 }, true);
    var plan = planner.Expand([new(new(10), 5)], inventory);
    Equal(1, plan.Requirements.Count);
    Equal<long?>(0, Row(plan, 10).Crafts);
});
Test("Cycle reports closed business identity path", () =>
{
    var planner = new MaterialPlanner([
        new(1, new(10), 1, [new(new(20), 1)]),
        new(2, new(20), 1, [new(new(10), 1)]),
    ]);
    try
    {
        planner.Expand([new(new(10), 1)], Empty());
    }
    catch (MaterialCycleException ex)
    {
        Equal(3, ex.Path.Count);
        Equal(ex.Path[0], ex.Path[^1]);
        return;
    }
    throw new Exception("Cycle was not detected.");
});
Test("Direct purchase cuts dependency expansion and breaks recipe cycle", () =>
{
    var planner = new MaterialPlanner([
        new(1, new(10), 1, [new(new(20), 2)]),
        new(2, new(20), 1, [new(new(10), 1)]),
    ]);
    var plan = planner.Expand([new(new(10), 1)], Empty(), new HashSet<ItemKey> { new(20) });
    Equal(2, plan.Requirements.Count);
    True(Row(plan, 20).IsDirectPurchase);
    Equal<long?>(2, Row(plan, 20).MissingQuantity);
    Equal<long?>(null, Row(plan, 20).Crafts);
});
Test("Unknown inventory propagates through dependency chain", () =>
{
    var planner = new MaterialPlanner([new(1, new(10), 2, [new(new(1), 3)])]);
    var plan = planner.Expand([new(new(10), 3)]);
    True(plan.HasUnknownInventory);
    Equal<long?>(null, Row(plan, 10).MissingQuantity);
    Equal<long?>(null, Row(plan, 1).MissingQuantity);
    Equal(6L, Row(plan, 1).RequiredQuantity);
    True(Row(plan, 1).IsEstimate);
});
Test("Stale counts remain visible but cannot silently reduce material plan", () =>
{
    var planner = new MaterialPlanner([new(1, new(10), 2, [new(new(1), 3)])]);
    var stale = new InventorySnapshot("source", "mock", DataQuality.Stale,
        new Dictionary<ItemKey, long> { [new(10)] = 100 }, true);
    var plan = planner.Expand([new(new(10), 3)], stale);
    Equal<long?>(100, Row(plan, 10).AvailableQuantity);
    Equal<long?>(null, Row(plan, 10).MissingQuantity);
    Equal(6L, Row(plan, 1).RequiredQuantity);
});
Test("HQ inventory cannot satisfy NQ keyed requirement automatically", () =>
{
    var inventory = new InventorySnapshot("source", "mock", DataQuality.Fresh,
        new Dictionary<ItemKey, long> { [new(10, true)] = 100 }, true);
    var plan = new MaterialPlanner([]).Expand([new(new(10), 3)], inventory);
    Equal<long?>(3, Row(plan, 10).MissingQuantity);
});
Test("Quantity arithmetic overflow is explicit", () =>
{
    var planner = new MaterialPlanner([new(1, new(10), 1, [new(new(1), 2)])]);
    Throws<OverflowException>(() => planner.Expand([new(new(10), long.MaxValue)], Empty()));
    Throws<ArgumentOutOfRangeException>(() => planner.Expand([new(new(10), -1)], Empty()));
});
Test("Material catalog freezes mutable ingredient input after validation", () =>
{
    var ingredients = new List<RecipeIngredient> { new(new(1), 3) };
    var planner = new MaterialPlanner([new(1, new(10), 1, ingredients)]);
    ingredients[0] = new(new(1), -99);
    var plan = planner.Expand([new(new(10), 2)], Empty());
    Equal(6L, Row(plan, 1).RequiredQuantity);
    Throws<ArgumentException>(() => new MaterialPlanner([new(0, new(10), 1, [new(new(1), 1)])]));
});
Test("Unknown intermediate propagates despite known abundant upstream inventory", () =>
{
    var planner = new MaterialPlanner([
        new(1, new(100), 1, [new(new(10), 2)]),
        new(2, new(10), 1, [new(new(1), 3)]),
    ]);
    var partial = new InventorySnapshot("source", "mock", DataQuality.Fresh,
        new Dictionary<ItemKey, long> { [new(100)] = 0, [new(1)] = 1_000_000 });
    var plan = planner.Expand([new(new(100), 1)], partial);
    Equal<long?>(1, Row(plan, 100).MissingQuantity);
    Equal<long?>(null, Row(plan, 10).MissingQuantity);
    Equal<long?>(1_000_000, Row(plan, 1).AvailableQuantity);
    Equal<long?>(null, Row(plan, 1).MissingQuantity);
    True(Row(plan, 1).IsEstimate);
});
Test("Seeded acyclic graphs match independent path-summing requirements", () =>
{
    var random = new Random(2486);
    for (var sample = 0; sample < 30; sample++)
    {
        var recipes = Enumerable.Range(3, 8).Select(id => new Recipe((uint)id, new((uint)id), 1,
            Enumerable.Range(0, 2).Select(_ => new RecipeIngredient(new((uint)random.Next(1, id)), random.Next(1, 4))).ToArray())).ToArray();
        MaterialTarget[] targets = [new(new(9), random.Next(1, 4)), new(new(10), random.Next(1, 4))];
        var expected = new Dictionary<ItemKey, long>();
        foreach (var target in targets)
            SumPaths(target.Item, target.Quantity);
        var plan = new MaterialPlanner(recipes).Expand(targets, Empty());
        Equal(expected.Count, plan.Requirements.Count);
        foreach (var row in plan.Requirements)
        {
            Equal(expected[row.Item], row.RequiredQuantity);
            Equal<long?>(expected[row.Item], row.MissingQuantity);
        }
        void SumPaths(ItemKey item, long quantity)
        {
            expected[item] = expected.GetValueOrDefault(item) + quantity;
            var recipe = recipes.FirstOrDefault(x => x.Output == item);
            if (recipe is not null)
                foreach (var ingredient in recipe.Ingredients)
                    SumPaths(ingredient.Item, quantity * ingredient.Quantity);
        }
    }
});

Test("Completed recipe readback removes selection and material demand", () =>
{
    var goals = new[] { new RecipeGoal(1, new(10), 2, GoalProgress.Incomplete) };
    var selected = new HashSet<uint> { 1 };
    Equal(1, GoalSelection.Actionable(selected, goals).Count);
    var refreshed = new[] { goals[0] with { Progress = GoalProgress.Complete } };
    var reconciled = GoalSelection.Reconcile(selected, refreshed);
    Equal(0, reconciled.Count);
    Equal(1, selected.Count);
    // 即使调用方尚未替换选择集合，完成状态本身也必须阻止旧目标继续产生需求。
    var targets = GoalSelection.Actionable(selected, refreshed).Select(x => new MaterialTarget(x.Output, x.Yield));
    var plan = new MaterialPlanner([new(1, new(10), 2, [new(new(1), 3)])]).Expand(targets, Empty());
    Equal(0, plan.Requirements.Count);
});
Test("Unknown locked and missing goals keep selection but cannot execute", () =>
{
    RecipeGoal[] goals = [new(1, new(10), 1, GoalProgress.Unknown), new(2, new(20), 1, GoalProgress.Locked)];
    var reconciled = GoalSelection.Reconcile([1, 2, 99], goals);
    True(reconciled.SetEquals([1, 2, 99]));
    Equal(0, GoalSelection.Actionable(reconciled, goals).Count);
    goals[0] = goals[0] with
    {
        Progress = GoalProgress.Incomplete
    };
    Equal(1U, GoalSelection.Actionable(reconciled, goals).Single().RecipeId);
});
Test("Same-output recipe conflict is explicit and deselection resolves it", () =>
{
    RecipeGoal[] goals = [new(2, new(10), 3, GoalProgress.Incomplete), new(1, new(10), 1, GoalProgress.Incomplete)];
    try
    {
        GoalSelection.Actionable([1, 2], goals);
    }
    catch (AmbiguousGoalException ex)
    {
        Equal(new ItemKey(10), ex.Output);
        True(ex.RecipeIds.SequenceEqual([1U, 2U]));
        Equal(2U, GoalSelection.Actionable([2], goals).Single().RecipeId);
        return;
    }
    throw new Exception("Conflicting recipe goals were silently merged.");
});
Test("Completed alternatives resolve conflict while HQ remains an independent goal", () =>
{
    RecipeGoal[] goals = [
        new(1, new(10), 1, GoalProgress.Complete),
        new(2, new(10), 1, GoalProgress.Incomplete),
        new(3, new(10, true), 1, GoalProgress.Incomplete),
        new(4, new(10), 1, GoalProgress.Unknown),
    ];
    var selected = GoalSelection.Reconcile([1, 2, 3, 4], goals);
    True(selected.SetEquals([2, 3, 4]));
    True(GoalSelection.Actionable(selected, goals).Select(x => x.RecipeId).SequenceEqual([2U, 3U]));
});
Test("Session survives missing inventory identity then resets on logout and next owner", () =>
{
    var session = new CharacterSessionTracker();
    True(session.Observe(true, true, 1));
    True(!session.Observe(true, true, 0));
    Equal<ulong?>(1, session.ConfirmedOwner);
    True(!session.CanRead);
    True(session.Observe(false, false, 0));
    Equal<ulong?>(null, session.ConfirmedOwner);
    True(!session.Observe(false, false, 0));
    True(session.Observe(true, true, 2));
    Equal<ulong?>(2, session.ConfirmedOwner);
});
Test("Temporarily unloaded player pauses without replacing confirmed owner", () =>
{
    var session = new CharacterSessionTracker();
    session.Observe(true, true, 1);
    True(!session.Observe(true, false, 999));
    True(!session.CanRead);
    Equal<ulong?>(1, session.ConfirmedOwner);
    True(!session.Observe(true, true, 1));
    True(session.CanRead);
});
Test("Confirmed owner switch resets even without a logout observation", () =>
{
    var session = new CharacterSessionTracker();
    True(!session.Observe(false, false, 0));
    True(!session.Observe(true, false, 0));
    True(session.Observe(true, true, 1));
    True(session.Observe(true, true, 2));
    Equal<ulong?>(2, session.ConfirmedOwner);
    True(!session.Observe(true, true, 2));
});

void WithStore(Action<PersonalDataStore> body)
{
    var directory = Path.Combine(Path.GetTempPath(), "aetherfolio-core-tests-" + Guid.NewGuid().ToString("N"));
    try
    {
        Directory.CreateDirectory(directory);
        body(new(Path.Combine(directory, "personal.json")));
    }
    finally
    {
        if (Directory.Exists(directory))
            Directory.Delete(directory, true);
    }
}
Test("Policies survive save and a new store instance", () => WithStore(store =>
{
    var data = store.Load().Data;
    var profile = data.GetOrCreate(new(42, true));
    profile.Tags.AddRange(["保护", "任务相关"]);
    TagRegistry.Create(data, "保护");
    TagRegistry.Create(data, "任务相关");
    profile.Note = "保留历史装备";
    profile.IsProtected = true;
    profile.RetainQuantity = 12;
    store.Save(data);
    var restarted = new PersonalDataStore(store.FilePath).Load().Data.Items.Single();
    Equal(new ItemKey(42, true), restarted.Item);
    Equal("保留历史装备", restarted.Note);
    True(restarted.IsProtected);
    Equal(12L, restarted.RetainQuantity);
    Equal(2, restarted.Tags.Count);
}));
Test("v1 schema migrates only the documented added defaults", () => WithStore(store =>
{
    File.WriteAllText(store.FilePath, """{"schemaVersion":1,"locale":"zh-CN","items":[{"item":{"itemId":42,"isHQ":false},"tags":["任务"],"note":"旧记录","isProtected":true}]}""");
    var result = store.Load();
    True(result.WasMigrated);
    Equal(PersonalDataStore.CurrentSchemaVersion, result.Data.SchemaVersion);
    Equal(0L, result.Data.Items.Single().RetainQuantity);
    True(result.Data.Items.Single().IsProtected);
    store.Save(result.Data);
    True(!store.Load().WasMigrated);
}));
Test("v6 single crafting list migrates to the active list collection", () => WithStore(store =>
{
    File.WriteAllText(store.FilePath,
        """{"schemaVersion":6,"locale":"zh-CN","items":[],"tagDefinitions":[],"savedFilters":[],"recipeTargets":[],"directPurchaseItems":[],"craftingListName":"采集准备","craftingList":[{"recipeId":42,"crafts":3}]}""");
    var loaded = store.Load();
    True(loaded.WasMigrated);
    Equal(1, loaded.Data.CraftingLists.Count);
    Equal("采集准备", loaded.Data.CraftingLists[0].Name);
    Equal(new CraftingListEntry(42, 3), loaded.Data.CraftingLists[0].Entries.Single());
    Equal(loaded.Data.CraftingLists[0].Id, loaded.Data.ActiveCraftingListId);
    store.Save(loaded.Data);
    var restored = store.Load().Data;
    Equal(1, restored.CraftingLists.Count);
    Equal("采集准备", restored.CraftingLists[0].Name);
}));
Test("Multiple crafting lists roundtrip independently", () => WithStore(store =>
{
    var first = new CraftingListDefinition(Guid.NewGuid(), "主线", [new(10, 2)]);
    var second = new CraftingListDefinition(Guid.NewGuid(), "家具", [new(20, 4)]);
    var data = new PersonalData
    {
        CraftingLists = [first, second],
        ActiveCraftingListId = second.Id
    };
    store.Save(data);
    var restored = store.Load().Data;
    Equal(second.Id, restored.ActiveCraftingListId);
    Equal(new CraftingListEntry(20, 4), restored.CraftingLists.Single(x => x.Id == second.Id).Entries.Single());
    Equal(new CraftingListEntry(10, 2), restored.CraftingLists.Single(x => x.Id == first.Id).Entries.Single());
}));
Test("Future schema is refused on load and save without overwriting", () => WithStore(store =>
{
    const string future = """{"schemaVersion":99,"items":[],"futureProperty":"preserve"}""";
    File.WriteAllText(store.FilePath, future);
    Throws<UnsupportedSchemaVersionException>(() => store.Load());
    Throws<UnsupportedSchemaVersionException>(() => store.Save(new PersonalData()));
    Equal(future, File.ReadAllText(store.FilePath));
    Equal(0, Directory.GetFiles(Path.GetDirectoryName(store.FilePath)!, "*.tmp").Length);
}));
Test("Atomic replacement keeps previous valid backup and recovers corruption", () => WithStore(store =>
{
    var data = new PersonalData();
    data.GetOrCreate(new(42)).Note = "first";
    store.Save(data);
    data.Items.Single().Note = "second";
    store.Save(data);
    True(File.Exists(store.BackupPath));
    Equal("second", store.Load().Data.Items.Single().Note);
    File.WriteAllText(store.FilePath, "{broken");
    var recovered = store.Load();
    True(recovered.RecoveredFromBackup);
    Equal("first", recovered.Data.Items.Single().Note);
    recovered.Data.Items.Single().Note = "recovered";
    store.Save(recovered.Data);
    Equal("recovered", store.Load().Data.Items.Single().Note);
    True(Directory.GetFiles(Path.GetDirectoryName(store.FilePath)!, "*.corrupt.*").Length == 1);
}));
Test("Invalid profile cannot overwrite previously saved data", () => WithStore(store =>
{
    var data = new PersonalData();
    data.GetOrCreate(new(42));
    store.Save(data);
    var before = File.ReadAllText(store.FilePath);
    data.Items[0].RetainQuantity = -1;
    Throws<InvalidDataException>(() => store.Save(data));
    Equal(before, File.ReadAllText(store.FilePath));
}));
Test("Malformed schema type recovers backup and missing primary recovers too", () => WithStore(store =>
{
    var data = new PersonalData();
    data.GetOrCreate(new(42)).Note = "valid";
    store.Save(data);
    store.Save(data);
    File.WriteAllText(store.FilePath, """{"schemaVersion":"invalid","items":[]}""");
    True(store.Load().RecoveredFromBackup);
    File.Delete(store.FilePath);
    var recovered = store.Load();
    True(recovered.RecoveredFromBackup);
    Equal("valid", recovered.Data.Items.Single().Note);
}));
Test("Valid JSON missing required root data recovers rather than becoming empty", () => WithStore(store =>
{
    var data = new PersonalData();
    data.GetOrCreate(new(42)).Note = "preserve";
    store.Save(data);
    store.Save(data);
    File.WriteAllText(store.FilePath, """{"schemaVersion":2}""");
    var recovered = store.Load();
    True(recovered.RecoveredFromBackup);
    Equal("preserve", recovered.Data.Items.Single().Note);
}));
Test("Future-schema backup cannot be overwritten when primary is missing or corrupt", () => WithStore(store =>
{
    const string future = """{"schemaVersion":99,"items":[],"futureProperty":"preserve"}""";
    File.WriteAllText(store.BackupPath, future);
    Throws<UnsupportedSchemaVersionException>(() => store.Save(new PersonalData()));
    True(!File.Exists(store.FilePath));
    File.WriteAllText(store.FilePath, "{broken");
    Throws<UnsupportedSchemaVersionException>(() => store.Save(new PersonalData()));
    Equal("{broken", File.ReadAllText(store.FilePath));
    Equal(future, File.ReadAllText(store.BackupPath));
}));
Test("Mixed-case schema metadata cannot bypass future-version protection", () => WithStore(store =>
{
    const string future = """{"schemaVersion":2,"SchemaVersion":99,"locale":"zh-CN","items":[]}""";
    File.WriteAllText(store.FilePath, future);
    Throws<UnsupportedSchemaVersionException>(() => store.Load());
    Throws<UnsupportedSchemaVersionException>(() => store.Save(new PersonalData()));
    Equal(future, File.ReadAllText(store.FilePath));
}));

Test("CLI handles whitespace, case and Chinese item query", () =>
{
    var parser = new CommandParser();
    Equal(CommandAction.Open, parser.Parse(" \t ").Action);
    Equal(CommandAction.Help, parser.Parse("HELP").Action);
    Equal("铁矿 石", parser.Parse("  ItEm   铁矿 石  ").Query);
    Equal("42", parser.Parse("item\t42").Query);
    Equal("铁矿石", parser.Parse("item\u3000铁矿石").Query);
    Equal("42", parser.Parse("item\u00a042").Query);
    Equal(CommandAction.Item, parser.Parse("item").Action);
    Equal<string?>(null, parser.Parse("item \t\u3000").Query);
    Equal(TextKeys.CommandUnexpectedArguments, parser.Parse("settings extra").ErrorKey);
    Equal(TextKeys.CommandUnknown, parser.Parse("unknown").ErrorKey);
});
Test("CLI does not advertise unavailable modules", () =>
{
    var parser = new CommandParser([CommandAction.Item, CommandAction.Settings]);
    Equal(CommandAction.Invalid, parser.Parse("goals").Action);
    Equal(CommandAction.Item, parser.Parse("item 42").Action);
    Equal(CommandAction.Invalid, parser.Parse("search 42").Action);
});
Test("Owned search command accepts optional raw regex and multiword queries", () =>
{
    var parser = new CommandParser();
    Equal(CommandAction.Search, parser.Parse("SEARCH").Action);
    Equal<string?>(null, parser.Parse("search").Query);
    Equal("^(铁矿|原木)\\s+HQ$", parser.Parse(" search\u3000^(铁矿|原木)\\s+HQ$ ").Query);
    Equal("item search 名称", parser.Parse("search item search 名称").Query);
    True(parser.EnabledActions.Contains(CommandAction.Search));
});
Test("Localization uses named values and locale numeric formatting", () =>
{
    var text = new TextLocalizer(new Dictionary<string, string> { ["test.progress.value"] = "{done}/{total}，{{预览}}" });
    Equal("3/8，{预览}", text.T("test.progress.value", new
    {
        total = 8,
        done = 3
    }));
    Equal("共 1,234 件物品", text.T("inventory.count.value", new
    {
        count = 1234
    }));
    Throws<FormatException>(() => text.T("test.progress.value", new { done = 3 }));
    Throws<FormatException>(() => text.T("inventory.count.value", new { count = "wrong" }));
});
Test("Localization missing key has explicit fallback and notification", () =>
{
    var text = new TextLocalizer();
    string? missing = null;
    text.MissingKey += key => missing = key;
    Equal("[test.not.found]", text.T("test.not.found"));
    Equal("test.not.found", missing);
    Equal(1, text.AvailableLocales.Count);
    var changes = 0;
    text.LocaleChanged += (_, _) => changes++;
    True(!text.SetLocale("en-US"));
    True(text.SetLocale("ZH-cn"));
    Equal(0, changes);
    Equal("zh-CN", text.Locale);
});
Test("Resource validator detects key duplication, control IDs and template mismatch", () =>
{
    Throws<ArgumentException>(() => new TextLocalizer(new Dictionary<string, string> { ["common.action.save"] = "保存" }));
    var entries = new KeyValuePair<string, string>[] { new("test.key", "保存##id"), new("test.key", "{bad") };
    True(TextResourceValidator.Validate(entries).Count >= 3);
    True(TextResourceValidator.ValidatePlaceholderCompatibility(
        new Dictionary<string, string> { ["test.key"] = "{count}" },
        new Dictionary<string, string> { ["test.key"] = "{value}" }).Count == 1);
    Equal(0, TextResourceValidator.Validate(new TextLocalizer().Resources).Count);
});

TestAsync("Optional dependency absence is a normal non-executing state", async () =>
{
    var adapter = new MockIntegrationAdapter();
    var gateway = new IntegrationGateway(adapter);
    Equal(IntegrationState.NotInstalled, (await gateway.CheckAsync()).State);
    True(!(await gateway.ExecuteAsync("craft.submit", "{}")).Accepted);
    Equal(0, adapter.ExecuteCount);
    Equal(ExecutionState.Draft, gateway.Execution);
});
TestAsync("Runtime recovery and capability gates do not require a gateway restart", async () =>
{
    var adapter = new MockIntegrationAdapter { State = IntegrationState.Incompatible };
    var gateway = new IntegrationGateway(adapter);
    Equal(IntegrationState.Incompatible, (await gateway.CheckAsync()).State);
    adapter.State = IntegrationState.Ready;
    Equal(IntegrationState.Ready, (await gateway.CheckAsync()).State);
    True(!(await gateway.ExecuteAsync("not.supported", "{}")).Accepted);
    Equal(0, adapter.ExecuteCount);
    True((await gateway.ExecuteAsync("craft.submit", "{}")).Accepted);
    Equal(ExecutionState.Submitted, gateway.Execution);
});
TestAsync("Execution dependency loss cannot become completed", async () =>
{
    var adapter = new MockIntegrationAdapter { State = IntegrationState.Ready };
    var gateway = new IntegrationGateway(adapter);
    await gateway.ExecuteAsync("craft.submit", "{}");
    adapter.State = IntegrationState.DisabledOrUnavailable;
    await gateway.CheckAsync();
    Equal(ExecutionState.Unknown, gateway.Execution);
    adapter.State = IntegrationState.Ready;
    await gateway.CheckAsync();
    Equal(ExecutionState.Unknown, gateway.Execution);
    gateway.ObserveAuthoritativeCompletion(true);
    Equal(ExecutionState.Completed, gateway.Execution);
});
TestAsync("IPC exception affects only its adapter and leaves execution unknown", async () =>
{
    var adapter = new MockIntegrationAdapter { State = IntegrationState.Ready, ThrowOnExecute = true };
    var gateway = new IntegrationGateway(adapter);
    True(!(await gateway.ExecuteAsync("craft.submit", "{}")).Accepted);
    Equal(IntegrationState.Error, gateway.Status.State);
    Equal(ExecutionState.Unknown, gateway.Execution);
    var independent = new IntegrationGateway(new MockIntegrationAdapter { State = IntegrationState.Ready });
    Equal(IntegrationState.Ready, (await independent.CheckAsync()).State);
});
TestAsync("Probe exceptions and timeouts are contained", async () =>
{
    var throwing = new IntegrationGateway(new MockIntegrationAdapter { ThrowOnProbe = true });
    Equal(IntegrationState.Error, (await throwing.CheckAsync()).State);
    var slow = new IntegrationGateway(new MockIntegrationAdapter { Delay = TimeSpan.FromSeconds(10) }, TimeSpan.FromMilliseconds(20));
    Equal(IntegrationState.Error, (await slow.CheckAsync()).State);
});
TestAsync("Execution timeout stays unknown even when a noncooperative adapter later accepts", async () =>
{
    var adapter = new DeferredExecutionAdapter();
    var gateway = new IntegrationGateway(adapter, TimeSpan.FromMilliseconds(20));
    True(!(await gateway.ExecuteAsync("craft.submit", "{}")).Accepted);
    Equal(IntegrationState.Error, gateway.Status.State);
    Equal(ExecutionState.Unknown, gateway.Execution);
    adapter.Complete();
    await adapter.Result;
    Equal(ExecutionState.Unknown, gateway.Execution);
});
TestAsync("User cancellation during execution is propagated with unknown result", async () =>
{
    var adapter = new DeferredExecutionAdapter();
    var gateway = new IntegrationGateway(adapter);
    using var cancellation = new CancellationTokenSource();
    var pending = gateway.ExecuteAsync("craft.submit", "{}", cancellation.Token);
    await adapter.Entered.WaitAsync(TimeSpan.FromSeconds(2));
    cancellation.Cancel();
    var canceled = false;
    try
    {
        await pending;
    }
    catch (OperationCanceledException)
    {
        canceled = true;
    }
    True(canceled);
    Equal(ExecutionState.Unknown, gateway.Execution);
    adapter.Complete();
    await adapter.Result;
    Equal(ExecutionState.Unknown, gateway.Execution);
});
TestAsync("Malformed optional adapter metadata is contained before any execution", async () =>
{
    var gateway = new IntegrationGateway(new MalformedIntegrationAdapter());
    Equal(IntegrationState.Error, (await gateway.CheckAsync()).State);
    True(!(await gateway.ExecuteAsync("craft.submit", "{}")).Accepted);
    Equal(ExecutionState.Draft, gateway.Execution);
});
TestAsync("Core trace covers decisions and failures without private data", async () =>
{
    const string secret = "private-note-path-owner-payload-marker";
    var capture = new TraceCapture();
    CoreTrace.Source.Listeners.Add(capture);
    try
    {
        WithStore(store =>
        {
            var data = new PersonalData();
            data.GetOrCreate(new(42)).Note = secret;
            store.Save(data);
            store.Save(data);
            File.WriteAllText(store.FilePath, "{broken");
            True(store.Load().RecoveredFromBackup);
        });
        var planner = new MaterialPlanner([new(1, new(10), 1, [new(new(1), 2)])]);
        planner.Expand([new(new(10), 1)], Empty());
        var cycle = new MaterialPlanner([new(1, new(10), 1, [new(new(10), 1)])]);
        Throws<MaterialCycleException>(() => cycle.Expand([new(new(10), 1)]));
        GoalSelection.Reconcile([1], [new(1, new(10), 1, GoalProgress.Complete)]);
        new CharacterSessionTracker().Observe(true, true, 12345678912345678UL);
        new CommandParser().Parse("item " + secret);
        new TextLocalizer().SetLocale(secret);
        var gateway = new IntegrationGateway(new MockIntegrationAdapter(secret) { ThrowOnProbe = true });
        await gateway.ExecuteAsync("craft.submit", secret);
        foreach (var id in new[] { 1001, 1091, 1101, 2002, 2090, 2099, 3000, 4000, 5099, 5102, 6000, 7000, 8000 })
            True(capture.Events.Any(x => x.Id == id));
        var messages = string.Join("\n", capture.Events.Select(x => x.Message));
        True(!messages.Contains(secret, StringComparison.Ordinal));
        True(!messages.Contains("12345678912345678", StringComparison.Ordinal));
        True(!messages.Contains("Simulated probe failure", StringComparison.Ordinal));
    }
    finally
    {
        CoreTrace.Source.Listeners.Remove(capture);
        capture.Dispose();
    }
});
Test("Diagnostic listener failure cannot break successful persistence or calculation", () =>
{
    var capture = new TraceCapture { ThrowOnTrace = true };
    CoreTrace.Source.Listeners.Add(capture);
    try
    {
        WithStore(store =>
{
    store.Save(new PersonalData());
    Equal(0, store.Load().Data.Items.Count);
});
        var plan = new MaterialPlanner([]).Expand([new(new(1), 2)], Empty());
        Equal<long?>(2, Row(plan, 1).MissingQuantity);
    }
    finally
    {
        CoreTrace.Source.Listeners.Remove(capture);
        capture.Dispose();
    }
});
Test("Material diagnostics remain bounded as dependency count grows", () =>
{
    var capture = new TraceCapture();
    CoreTrace.Source.Listeners.Add(capture);
    try
    {
        var recipes = Enumerable.Range(2, 50).Select(id => new Recipe((uint)id, new((uint)id), 1, [new(new((uint)id - 1), 1)]));
        Equal(51, new MaterialPlanner(recipes).Expand([new(new(51), 1)], Empty()).Requirements.Count);
        True(capture.Events.Count(x => x.Id is >= 2000 and < 3000) < 10);
    }
    finally
    {
        CoreTrace.Source.Listeners.Remove(capture);
        capture.Dispose();
    }
});

ItemBrowserTests.Register(Test);
ItemDescriptionSearchTests.Register(Test);
NotebookNavigationTests.Register(Test);
GatheringNotebookBrowserTests.Register(Test);
AchievementBrowserTests.Register(Test);
ItemSearchTextTests.Register(Test);
RecipeBrowserTests.Register(Test);
GameReadinessTests.Register(Test);
StorageAndTagTests.Register(Test);
PlanningPersistenceTests.Register(Test);
ItemHoldingsTests.Register(Test);
RetainerMarketTests.Register(Test);
RetainerEquipmentTests.Register(Test);
ItemTooltipHoldingsTests.Register(Test);
ItemTooltipContentTests.Register(Test);
ItemFirstCraftTooltipTests.Register(Test);
RetainerInventoryTests.Register(Test);
SaddlebagInventoryTests.Register(Test);
CharacterInventoryCacheTests.Register(Test);
InventoryCacheResetTests.Register(Test);
InventoryExportTests.Register(Test);
ItemKnowledgeTests.Register(Test);
VendorLocationReferenceTests.Register(Test);
ItemDetailPresentationTests.Register(Test);
IngredientPatchIndexTests.Register(Test);
GatheringScheduleTests.Register(Test);
EquipmentSearchTests.Register(Test);
ConsumableDetailsTests.Register(Test);
ItemNameSearchTests.Register(Test);
InventoryOptimizationTests.Register(Test);
RetainerInventorySummaryTests.Register(Test);
RetainerVentureHoldingsTests.Register(Test);
RetainerVentureBrowserTests.Register(Test);
PersonalItemBatchTests.Register(Test);
PersonalItemTagsTests.Register(Test);
InventoryOrganizationChecklistTests.Register(Test);
OrganizationSimulationTests.Register(Test);
LocalTableTests.Register(Test);
LocalTableProjectionTests.Register(Test);
UiMigrationPerformanceTests.Register(Test);
LocalTablePreferenceTests.Register(Test);
ItemViewStateTests.Register(Test);
NotebookViewStateTests.Register(Test);
OptimizationTagSelectionTests.Register(Test);
MapOpenAttemptTests.Register(Test);
RetainerAutomationTests.Register(Test);
Test("Visit plan recomputes marginal coverage and respects the allowed set and quality", () =>
{
    WithdrawalSource Source(ulong token, long a, long b, long c) => new(token, DateTimeOffset.UnixEpoch,
        new Dictionary<ItemKey, long> { [new(100)] = a, [new(101)] = b, [new(102)] = c, [new(101, true)] = 99 }, null);
    var needs = new RetainerWithdrawal([new(100, 20), new(101, 10), new(102, 15)]).Remaining;
    var sources = new[] { Source(1, 99, 0, 0), Source(2, 20, 10, 15), Source(3, 0, 50, 0), Source(4, 50, 0, 99) };
    var plan = WithdrawalVisitPlan.Estimate(needs, sources);
    Equal(2UL, plan.Visits.Single().Token);
    Equal(45L, plan.Visits.Single().Contribution.Values.Sum());
    Equal(0, plan.Missing.Count);
    var shortfall = new Dictionary<ItemKey, long> { [new(101)] = 4 };
    var next = WithdrawalVisitPlan.Estimate(shortfall, [sources[0], sources[2], sources[3]]);
    Equal(3UL, next.Visits.Single().Token);
    Equal(4L, next.Visits.Single().Contribution.Values.Single());
    Equal(4L, WithdrawalVisitPlan.Estimate(shortfall, [sources[0], sources[3]]).Missing.Single().Value);
});
RetainerWithdrawalListTests.Register(Test);

var failures = 0;
foreach (var test in tests)
{
    try
    {
        await test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {test.Name}: {ex}");
    }
}
Console.WriteLine($"{tests.Count - failures}/{tests.Count} passed.");
return failures == 0 ? 0 : 1;

sealed class TraceCapture : TraceListener
{
    public List<(int Id, string Message)> Events { get; } = [];
    public bool ThrowOnTrace
    {
        get; init;
    }
    public override void Write(string? message)
    {
    }
    public override void WriteLine(string? message)
    {
    }
    public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
    {
        if (ThrowOnTrace)
            throw new InvalidOperationException("Simulated diagnostic listener failure.");
        Events.Add((id, message ?? ""));
    }
}

sealed class DeferredExecutionAdapter : IIntegrationAdapter
{
    private readonly TaskCompletionSource<IntegrationCallResult> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Name => "Deferred test adapter";
    public Task Entered => entered.Task;
    public Task<IntegrationCallResult> Result => result.Task;
    public void Complete() => result.TrySetResult(new(true, TextKeys.IntegrationSubmitted));
    public Task<IntegrationStatus> ProbeAsync(CancellationToken cancellationToken)
        => Task.FromResult(new IntegrationStatus(Name, IntegrationState.Ready, null, ["craft.submit"], DateTimeOffset.UtcNow));
    public Task<IntegrationCallResult> ExecuteAsync(string capability, string payload, CancellationToken cancellationToken)
    {
        entered.TrySetResult();
        return result.Task;
    }
}

sealed class MalformedIntegrationAdapter : IIntegrationAdapter
{
    public string Name => "Malformed test adapter";
    public Task<IntegrationStatus> ProbeAsync(CancellationToken cancellationToken)
        => Task.FromResult(new IntegrationStatus(Name, IntegrationState.Ready, null, null!, DateTimeOffset.UtcNow));
    public Task<IntegrationCallResult> ExecuteAsync(string capability, string payload, CancellationToken cancellationToken)
        => throw new Exception("Malformed adapter must never execute.");
}
