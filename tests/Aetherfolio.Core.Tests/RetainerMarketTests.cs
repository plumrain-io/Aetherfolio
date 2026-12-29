using System.Text.Json.Nodes;

using Aetherfolio.Core;

static class RetainerMarketTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Retainer market assertion failed.");
    }
    private static void Reject<T>(Action action) where T : Exception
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
    internal static RetainerMarketSnapshot Sample(DateTimeOffset at, long quantity = 3, ulong token = 55)
        => new(token, at, Enumerable.Range(0, 20).Select(i => i == 4 && quantity > 0
            ? new StorageSlot(i, new ItemKey(10), quantity) : new StorageSlot(i, null, 0)));
    public static void Register(Action<string, Action> test)
    {
        test("Uniform sale stacks scale by roster count, keep HQ, and never fabricate physical slots", () =>
        {
            var at = DateTimeOffset.UtcNow;
            var prior = new RetainerMarketSnapshot(55, at, Enumerable.Range(0, 20)
                .Select(i => new StorageSlot(i, new ItemKey(10, true), 99)));
            var next = RetainerMarketSnapshot.FromRoster(55, at.AddSeconds(1), 17, prior);
            var market = next.Present(1);
            Check(next.Slots.Count == 0 && !market.IsComplete && market.PositionKind == SlotPositionKind.Unknown);
            Check(RetainerInventorySummary.Create(1, [market], null).MarketListings == 17);
            var inventory = new InventorySnapshot("test", "test", DataQuality.Unknown);
            var holdings = ItemHoldings.Read(new(10, true), inventory, [market]);
            Check(holdings.MarketEstimated && holdings.RetainerMarketKnownQuantity == 1683
                && holdings.RetainersKnownQuantity is null && ItemHoldings.Read(new(10), inventory, [market]).RetainerMarketKnownQuantity is null);
            Check(ReferenceEquals(next, RetainerMarketSnapshot.FromRoster(55, at.AddSeconds(2), 17, next)));
            Check(ReferenceEquals(next, RetainerMarketSnapshot.FromRoster(55, at, 0, next)));
            var increased = RetainerMarketSnapshot.FromRoster(55, at.AddSeconds(3), 19, next);
            Check(increased.Present(1).Locations.Single().Quantity == 1881);
            var zero = RetainerMarketSnapshot.FromRoster(55, at.AddSeconds(4), 0, increased);
            Check(!zero.Present(1).Locations.Any() && zero.Listings == 0);
            var relisted = RetainerMarketSnapshot.FromRoster(55, at.AddSeconds(5), 2, zero);
            Check(!relisted.Present(1).Locations.Any() && relisted.Listings == 2);
            Reject<InvalidDataException>(() => RetainerMarketSnapshot.FromRoster(56, at, 3, next));
            Reject<InvalidDataException>(() => RetainerMarketSnapshot.FromRoster(55, at, 21, next));
        });
        test("Changed mixed market listings do not assign a sale to an arbitrary item quality or stack", () =>
        {
            var at = DateTimeOffset.UtcNow;
            foreach (var other in new StorageSlot[] { new(9, new ItemKey(10, true), 3), new(9, new ItemKey(11), 3), new(9, new ItemKey(10), 2) })
            {
                var slots = Sample(at).Slots.ToArray();
                slots[9] = other;
                var direct = new RetainerMarketSnapshot(55, at, slots);
                var same = RetainerMarketSnapshot.FromRoster(55, at.AddSeconds(1), 2, direct);
                Check(ReferenceEquals(direct, same));
                var summary = RetainerMarketSnapshot.FromRoster(55, at.AddSeconds(2), 1, same).Present(1);
                Check(summary.RosterListings == 1 && !summary.IsComplete && !summary.Locations.Any());
                Check(RetainerInventorySummary.Create(1, [summary], null).MarketListings == 1);
            }
        });
        test("Sale cache upgrades v2 and preserves roster estimates and zeros against stale detail writers", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var store = new CharacterDataPartition(root).OpenRetainerMarket(1);
            var old = Sample(at);
            store.Save([old]);
            var json = JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            json["schema"] = 2;
            json["entries"]![0]!.AsObject().Remove("rosterCount");
            File.WriteAllText(store.FilePath, json.ToJsonString());
            Check(store.Load().Single().SameContents(old) && store.RequiresUpgrade);
            var estimate = RetainerMarketSnapshot.FromRoster(55, at.AddSeconds(1), 4, old);
            store.Save([estimate]);
            store.Save([old]);
            Check(store.Load().Single().SameContents(estimate) && store.Load().Single().Present(1).Locations.Single().Quantity == 12);
            var empty = RetainerMarketSnapshot.FromRoster(55, at.AddSeconds(2), 0, estimate);
            store.Save([empty]);
            store.Save([estimate]);
            Check(store.Load().Single().SameContents(empty));
        }));
        test("Missing or invalid roster counts cannot deserialize as a confirmed empty market", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainerMarket(1);
            store.Save([RetainerMarketSnapshot.FromRoster(55, DateTimeOffset.UtcNow, 13, null)]);
            var json = JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            var summary = json["entries"]![0]!["rosterCount"]!.AsObject();
            summary.Remove("listings");
            File.WriteAllText(store.FilePath, json.ToJsonString());
            Reject<System.Text.Json.JsonException>(() => store.Load());
            summary["listings"] = 21;
            File.WriteAllText(store.FilePath, json.ToJsonString());
            Reject<InvalidDataException>(() => store.Load());
        }));
        test("Confirmed market membership removes retired listings and rejects old writers after reopening", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var old = parts.OpenRetainerMarket(1);
            old.Save([Sample(at), Sample(at, token: 56)]);
            var roster = new RetainerCacheMembership(at.AddSeconds(2), [55, 57]);
            parts.OpenRetainerMarket(1).Save(new RetainerMarketCacheState([Sample(at)], roster));
            old.Save([Sample(at.AddSeconds(3), token: 56)]);
            var current = parts.OpenRetainerMarket(1);
            Check(current.Load().Select(x => x.Token).SequenceEqual([55ul]));
            // 未采集过的现名单成员仍可补采，空名单只证明无人，不虚构空出售列表。
            current.Save([Sample(at.AddSeconds(4), token: 57)]);
            Check(current.Load().Count == 2 && current.LoadState()!.Membership!.Tokens.SequenceEqual([55ul, 57ul]));
            current.Save(new RetainerMarketCacheState([], new(at.AddSeconds(5), [])));
            old.Save(new RetainerMarketCacheState([Sample(at, token: 56)], new(at, [55, 56])));
            Check(parts.OpenRetainerMarket(1).Load().Count == 0);
        }));
        test("Market membership freezes identities and rejects malformed roster metadata", () => WithDirectory(root =>
        {
            var ids = new ulong[] { 56, 55 };
            var membership = new RetainerCacheMembership(DateTimeOffset.UtcNow, ids);
            ids[0] = 99;
            Check(membership.Tokens.SequenceEqual([55ul, 56ul]));
            Reject<InvalidDataException>(() => new RetainerCacheMembership(default, []));
            Reject<InvalidDataException>(() => new RetainerCacheMembership(DateTimeOffset.UtcNow, [55, 55]));
            var store = new CharacterDataPartition(root).OpenRetainerMarket(1);
            store.Save(new RetainerMarketCacheState([Sample(DateTimeOffset.UtcNow)], membership));
            var document = JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            document["membership"]!["tokens"] = new JsonArray(56ul);
            File.WriteAllText(store.FilePath, document.ToJsonString());
            Reject<InvalidDataException>(() => store.Load());
        }));
        test("Market schema1 upgrades preserve samples and the new schema protects against old writers", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainerMarket(1);
            var at = DateTimeOffset.UtcNow.AddDays(-1);
            store.Save([Sample(at)]);
            var document = JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            document["schema"] = 1;
            document.AsObject().Remove("membership");
            File.WriteAllText(store.FilePath, document.ToJsonString());
            var restored = store.LoadState()!;
            Check(store.RequiresUpgrade && restored.Entries.Single().CapturedAt == at && restored.Membership is null);
            store.Save(restored);
            Check(!store.RequiresUpgrade && JsonNode.Parse(File.ReadAllText(store.FilePath))!["schema"]!.GetValue<int>() == 3);
        }));
        test("Market snapshot freezes twenty raw slots preserves qualities and rejects partial or ambiguous data", () =>
        {
            var slots = Sample(DateTimeOffset.UtcNow).Slots.ToArray();
            slots[8] = new(8, new ItemKey(10, true), 2);
            var sample = new RetainerMarketSnapshot(55, DateTimeOffset.UtcNow, slots.Reverse());
            slots[4] = new(4, null, 0);
            Check(sample.Slots[4].Quantity == 3 && sample.Slots[8].Item == new ItemKey(10, true));
            Check(sample.Present(2) is { Source: "retainer", Owner: 2, Capacity: 20, Quality: DataQuality.Stale, PositionKind: SlotPositionKind.Storage });
            Reject<InvalidDataException>(() => new RetainerMarketSnapshot(55, DateTimeOffset.UtcNow, slots.Take(19)));
            slots[1] = slots[0];
            Reject<InvalidDataException>(() => new RetainerMarketSnapshot(55, DateTimeOffset.UtcNow, slots));
            Reject<InvalidDataException>(() => Sample(DateTimeOffset.UtcNow, token: 0));
            Reject<InvalidDataException>(() => Sample(default));
        });
        test("Market cache persists separate owners keeps later samples and replaces sold items with verified empty lists", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var first = parts.OpenRetainerMarket(1);
            first.Save([Sample(at)]);
            var stale = parts.OpenRetainerMarket(1);
            stale.Load();
            first.Save([Sample(at.AddSeconds(2), 7), Sample(at, 8, 56)]);
            stale.Save([Sample(at, 1)]);
            var rows = first.Load();
            Check(rows.Count == 2 && rows.Single(x => x.Token == 55).Slots[4].Quantity == 7);
            first.Save([Sample(at.AddSeconds(3), 0)]);
            Check(first.Load().Single(x => x.Token == 55).Slots.All(x => x.Item is null));
            Check(parts.OpenRetainerMarket(2).Load().Count == 0);
        }));
        test("Market cache recovers backup but protects future schemas in either file and foreign scope", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainerMarket(1);
            var at = DateTimeOffset.UtcNow;
            store.Save([Sample(at)]);
            store.Save([Sample(at.AddSeconds(1), 4)]);
            var valid = File.ReadAllText(store.FilePath);
            File.WriteAllText(store.FilePath, "broken");
            Check(store.Load().Single().Slots[4].Quantity == 3);
            File.WriteAllText(store.FilePath, valid);
            var node = JsonNode.Parse(valid)!;
            node["schema"] = 99;
            File.WriteAllText(store.FilePath + ".bak", node.ToJsonString());
            Reject<UnsupportedSchemaVersionException>(() => store.Load());
            Reject<UnsupportedSchemaVersionException>(() => store.Save([Sample(at)]));
            File.WriteAllText(store.FilePath + ".bak", valid);
            node["schema"] = 1;
            node["scope"] = "foreign";
            File.WriteAllText(store.FilePath, node.ToJsonString());
            File.Delete(store.FilePath + ".bak");
            Reject<InventoryCacheScopeMismatchException>(() => store.Load());
        }));
        test("Market cache maintenance rotates generation removes five sources and rejects old writes", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var old = parts.OpenRetainerMarket(1);
            old.Save([Sample(DateTimeOffset.UtcNow)]);
            old.Save([Sample(DateTimeOffset.UtcNow)]);
            parts.ClearInventoryCaches(1);
            Check(!File.Exists(old.FilePath) && !File.Exists(old.FilePath + ".bak"));
            Reject<InvalidOperationException>(() => old.Save([Sample(DateTimeOffset.UtcNow)]));
            Check(parts.OpenRetainerMarket(1).Load().Count == 0);
        }));
        test("Market cache classifies malformed metadata as rebuildable and reports backup recovery separately", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainerMarket(1);
            var at = DateTimeOffset.UtcNow;
            store.Save([Sample(at)]);
            var valid = File.ReadAllText(store.FilePath);
            foreach (var malformed in new[] { "{}", "{\"schema\":1}", valid.Replace("\"entries\":", "\"missingEntries\":") })
            {
                File.WriteAllText(store.FilePath, malformed);
                Reject<InvalidDataException>(() => store.Load());
                Check(store.LastLoadFailure is { RequiresReset: true } && !store.RecoveredOnLoad);
                store.Save([Sample(at)]);
                Check(store.Load().Single().Slots[4].Quantity == 3 && store.LastLoadFailure is null);
                if (File.Exists(store.FilePath + ".bak"))
                    File.Delete(store.FilePath + ".bak");
            }
            File.WriteAllText(store.FilePath, "{");
            File.WriteAllText(store.FilePath + ".bak", valid);
            Check(store.Load().Count == 1 && store.RecoveredOnLoad && store.LastLoadFailure is null);
        }));
        test("Market holdings remain independent from retainer bags and are discoverable by owned source filters", () =>
        {
            var inventory = new InventorySnapshot("test", "test", DataQuality.Fresh, isComplete: true);
            StorageContainer bag = new("retainer", 1, 12999, 175, DataQuality.Stale, false, SlotPositionKind.Unknown, [new(0, new ItemKey(10), 5)]);
            var market = Sample(DateTimeOffset.UtcNow).Present(1);
            var holdings = ItemHoldings.Read(new(10), inventory, [bag, market]);
            Check(holdings.RetainersKnownQuantity == 5 && holdings.RetainerMarketKnownQuantity == 3);
            var rows = new ItemBrowser([new(10, "测试", "材料", true)], inventory, [], new(), [market])
                .Query(new(Source: InventorySourceFilter.Retainers)).Rows;
            Check(rows.Count == 1 && rows[0].Count.Quantity == 3 && rows[0].Holdings.RetainersKnownQuantity is null);
            var tooltip = new ItemTooltipHoldingsIndex([bag, market]).Read(10, inventory);
            Check(tooltip.Single(x => x.Source == "retainer" && !x.ForSale).Nq == 5 && tooltip.Single(x => x.ForSale).Nq == 3);
        });
        test("Venture bag holdings exclude market listings even for the same owner and item", () =>
        {
            var knowledge = new ItemKnowledgeIndex([], [], ventures: [new ItemVentureSource(1, 10, "采矿工", 1, 1, 60, 0, 1, new[] { 5 })]);
            Check(RetainerVentureHoldings.Build([Sample(DateTimeOffset.UtcNow).Present(1)], knowledge).Count == 0);
        });
        test("Inventory optimization excludes sale quantities and twenty market slots from bag capacity", () =>
        {
            var result = InventoryOptimizer.Analyze([new CatalogItem(10, "测试", "材料", true, StackSize: 99)],
                [Sample(DateTimeOffset.UtcNow).Present(1)], [1], [], new());
            Check(result.Rows.Count == 0 && result.Usage.All(x => x.Occupied == 0 && x.Capacity != 20));
        });
    }
    private static void WithDirectory(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-market-" + Guid.NewGuid().ToString("N"));
        try
        {
            run(root);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
}
