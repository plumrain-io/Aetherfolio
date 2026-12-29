using Aetherfolio.Core;

static class InventoryOptimizationTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Inventory optimization assertion failed.");
    }
    private static void Reject<T>(Action body) where T : Exception
    {
        try
        {
            body();
        }
        catch (T)
        {
            return;
        }
        throw new Exception("Invalid optimization input accepted.");
    }
    private static CatalogItem Fact(uint id = 10, int? stack = 99, uint? sell = null, uint? buy = null)
        => new(id, id == 10 ? "原木" : "木材" + id, "材料", true, StackSize: stack, NpcSellPrice: sell, NpcBuyPrice: buy,
            Facts: new(0, 1, 1, 0, true, false, false, false), NativeCategory: new(50, "木材", 0, 0, 0, ""))
        {
            Cabinet = CabinetEntry.NotApplicable
        };
    private static ItemKnowledgeIndex Shops(params ItemVendorOffer[] offers) => new([], offers, achievementRewards: []);
    private static StorageContainer Bag(string source, int owner, uint container, params StorageSlot[] slots)
        => new(source, owner, container, 35, source == "current" ? DataQuality.Fresh : DataQuality.Stale, true, SlotPositionKind.Display, slots);
    private static StorageContainer[] Retainer(int owner, params StorageSlot[] firstPage)
        => Enumerable.Range(0, 5).Select(page => new StorageContainer("retainer", owner, (uint)(10000 + page), 35,
            DataQuality.Stale, true, SlotPositionKind.Display, page == 0 ? firstPage : [])).ToArray();
    private static StorageContainer[] FullRetainer(int owner, long itemQuantity)
        => Enumerable.Range(0, 5).Select(page => new StorageContainer("retainer", owner, (uint)(10000 + page), 35,
            DataQuality.Stale, true, SlotPositionKind.Display, Enumerable.Range(0, 35).Select(slot =>
                new StorageSlot(slot, page == 0 && slot == 0 ? new ItemKey(10) : new ItemKey((uint)(1000 + page * 35 + slot)),
                    page == 0 && slot == 0 ? itemQuantity : 1)))).ToArray();
    private static InventoryOptimizationPage Analyze(IEnumerable<StorageContainer> bags, InventoryOptimizationQuery? query = null,
        IEnumerable<CatalogItem>? facts = null, ItemKnowledgeIndex? knowledge = null, IEnumerable<OptimizationPolicy>? policies = null)
        => InventoryOptimizer.Analyze(facts ?? [Fact()], bags, [1, 2], policies ?? [], query ?? new(), knowledge: knowledge);
    private static ItemVendorOffer Offer(long price, bool conditional = false, VendorKind kind = VendorKind.Gil,
        ItemKey? item = null, bool resolved = true, uint? currency = 1, long count = 1)
        => new(1005633, "NPC", 262422, "商店", kind, [new(item ?? new(10), count)], [new(currency, price, "货币", resolved)], [], conditional);
    public static void Register(Action<string, Action> test)
    {
        test("Rewards, gear, cosmetics and uncertain identities never produce price, reduction or clearing candidates", () =>
        {
            var wood = Fact(sell: 90, buy: 1);
            var shop = Shops(Offer(1));
            var full = Enumerable.Range(0, 4).Select(i => i == 0
                ? Bag("current", 0, 0, new StorageSlot(0, new(10), 60), new StorageSlot(1, new(10), 40), new StorageSlot(2, new(10), 20))
                : Bag("current", 0, (uint)i)).ToArray();
            void Excluded(CatalogItem fact, ItemKnowledgeIndex? knowledge)
            {
                var query = new InventoryOptimizationQuery("10", InventorySourceFilter.Current, Supply: SupplySelection.NoReservation);
                InventoryOptimizationPage Page(InventoryOptimizationQuery q) => Analyze(full, q, [fact], knowledge,
                    [new(new(10), false, q.Scenario == OrganizationScenario.Reduce ? 99 : 0)]);
                var row = Page(query).AllRows.Single();
                Check(row is
                {
                    OrdinaryMaterial: false, NpcSaleValue: null, Npc.BuyPrice: null, Replacement: null,
                    TotalFreed: 1, Evidence: { NextThreshold: null, Excess: null }
                });
                foreach (var rule in Enum.GetValues<InventoryOptimizationRule>())
                    foreach (var scenario in new[] { OrganizationScenario.Reduce, OrganizationScenario.ClearReview })
                        Check(Page(query with
                        {
                            Rule = rule,
                            Scenario = scenario
                        }).AllRows.Count == 0);
                Check(Page(query with
                {
                    Rule = InventoryOptimizationRule.NpcPurchasable
                }).Total == 0);
                Check(Page(query with
                {
                    Rule = InventoryOptimizationRule.NpcSale
                }).Total == 0);
                Check(Page(query).Usage.Single().Occupied == 3);
            }
            Excluded(wood, new([], [Offer(1)], achievementRewards: [new(12, 10)]));
            Excluded(wood, new([], [Offer(1)]));
            Excluded(wood, null);
            Excluded(wood with
            {
                Cabinet = new(0, "gear")
            }, shop);
            Excluded(wood with
            {
                Cabinet = null
            }, shop);
            Excluded(wood with
            {
                Facts = null
            }, shop);
            Excluded(wood with
            {
                Facts = wood.Facts! with
                {
                    Equippable = true
                }
            }, shop);
            Excluded(wood with
            {
                Facts = wood.Facts! with
                {
                    Unique = true
                }
            }, shop);
            Excluded(wood with
            {
                Facts = wood.Facts! with
                {
                    Tradable = false
                }
            }, shop);
            Excluded(wood with
            {
                NativeCategory = null
            }, shop);
            foreach (var category in new uint[] { 55, 61, 63, 85, 94 })
                Excluded(wood with
                {
                    NativeCategory = wood.NativeCategory! with
                    {
                        Id = category
                    }
                }, shop);
        });
        test("Replacement uses verified gil lots, exact quality and only positive additional savings", () =>
        {
            var full = Enumerable.Range(0, 4).Select(i => i == 0
                ? Bag("current", 0, 0, new StorageSlot(0, new(10), 60), new StorageSlot(1, new(10), 40), new StorageSlot(2, new(10), 20))
                : Bag("current", 0, (uint)i)).ToArray();
            var query = new InventoryOptimizationQuery(Source: InventorySourceFilter.Current,
                Scenario: OrganizationScenario.Reduce, Supply: SupplySelection.NoReservation);
            InventoryOptimizationRow Row(long retain, ItemKnowledgeIndex knowledge, bool protect = false) =>
                Analyze([.. full, .. Retainer(1, new StorageSlot(0, new(10), 8))], query,
                    knowledge: knowledge, policies: [new(new(10), protect, retain)]).Rows.Single();
            var rewardShop = Offer(1) with
            {
                NpcId = 1017613,
                ShopId = 262626
            };
            var offers = Shops(Offer(100), Offer(10, count: 5), Offer(1, conditional: true),
                Offer(1, item: new(10, true)), Offer(1, currency: 9), rewardShop);
            var row = Row(99, offers);
            Check(row.KnownAcrossStores == 128 && row.Evidence?.KnownTotal == 120 && row.TotalFreed == 1);
            Check(row.Replacement is { Amount: 21, Batches: 5, Cost: 50 } && row.ReacquireCostPerSlot == 50m);
            Check(Row(100, offers).Replacement == null && Row(99, offers, true).Replacement == null);
            Check(Row(99, Shops(Offer(1, conditional: true), Offer(1, currency: 9), Offer(1, item: new(10, true)))).Replacement == null);
            Check(Row(99, new([], [Offer(1)], false, achievementRewards: [])).Replacement == null
                && Row(99, Shops(Offer(long.MaxValue))).Replacement == null);
            Check(Row(99, Shops(rewardShop, Offer(1) with
            {
                NpcId = 1017613
            }, Offer(1) with
            {
                ShopId = 262626
            }))
                is { Replacement: null, Npc.BuyPrice: null });
            Check(Row(99, Shops(Offer(12) with
            {
                Conditions = [new(VendorConditionKind.State, 100, "")]
            }))
                is { Replacement: null, Npc.BuyPrice: null, Npc.ConditionalBuyPrice: 12 });
        });
        test("Usage distinguishes a diamond from a loop and bounds depth and fanout", () =>
        {
            var index = new ItemKnowledgeIndex([
                new(1, 20, 1, "CRP", 5, [new(10, 1)]),
                new(2, 30, 1, "CRP", 15, [new(10, 1)]),
                new(3, 40, 1, "CRP", 95, [new(20, 1), new(30, 1)]),
                new(4, 50, 1, "CRP", 45, [new(10, 1), new(40, 1)])], []);
            var result = index.Usage(10);
            Check(result is { DirectCount: 3, IndirectCount: 1, HighestLevel: 95, HasCycle: false, MultiplePaths: true });
            Check(result.Examples[0].Items.SequenceEqual(new uint[] { 10, 20, 40 }) && ReferenceEquals(result, index.Usage(10)));
            var chain = Enumerable.Range(1, 36).Select(i => new ItemRecipeInfo((uint)i, (uint)i + 1, 1, "", i, [new((uint)i, 1)]));
            Check(new ItemKnowledgeIndex(chain, []).Usage(1) is { Truncated: true, HighestLevel: 32 });
            var wide = Enumerable.Range(1, 4100).Select(i => new ItemRecipeInfo((uint)i, (uint)i + 1, 1, "", i, [new(1, 1)]));
            Check(new ItemKnowledgeIndex(wide, []).Usage(1) is { Truncated: true, DirectCount: 4096 });
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Reject<OperationCanceledException>(() => index.Usage(10, cancelled.Token));
        });
        test("Numeric columns keep unknown last across local pages in both directions", () =>
        {
            decimal?[] values = [null, 10, 2, 2.002m, 2.001m];
            var table = new LocalTableStateModel();
            var projection = new LocalTableProjection<decimal?>();
            LocalTablePage<decimal?> Page(int page) => projection.GetPage(values, table,
                () => [new("cost", x => x?.ToString(), Nullable.Compare, x => !x.HasValue)], page, 2);
            table.AcceptSortSpecs([new("cost", 0, false)], true);
            Check(Page(0).Rows.SequenceEqual(new decimal?[] { 2, 2.001m }) && Page(2).Rows.Single() == null);
            table.AcceptSortSpecs([new("cost", 0, true)], true);
            Check(Page(0).Rows.SequenceEqual(new decimal?[] { 10, 2.002m }) && Page(2).Rows.Single() == null);
        });
        test("Reduction never adds lossless gains or silently chooses craft overlap", () =>
        {
            InventoryQuantityEvidence E(SupplyBasis basis, long? demand = 30, bool protect = false)
                => InventoryQuantityEvidence.Calculate(120, 40, true, demand, 100, 20, 99, protect, basis, OrganizationScenario.Reduce);
            Check(E(SupplyBasis.Unspecified) is
            {
                Excess: 20, IncludedFloor: 100, AfterCraftFloor: 130,
                Floor: null, Review: QuantityReview.BasisRequired, AdditionalFreed: null
            });
            Check(E(SupplyBasis.Included) is { MinimumStacks: 2, NextThreshold: 21, AdditionalFreed: 0, Review: QuantityReview.NoGain });
            Check(E(SupplyBasis.AfterCraft) is { Floor: 130, Shortfall: 10, Allocated: 30, Missing: 0 });
            Check(E(SupplyBasis.Included, 0).BagLimit(20, SupplyBasis.Unspecified) == 20);
            Check(E(SupplyBasis.Included, null).Review == QuantityReview.DemandUnknown);
            Check(E(SupplyBasis.Included, 0, true).AdditionalFreed == null);
            var full = Enumerable.Range(0, 4).Select(i => i == 0
                ? Bag("current", 0, 0, new StorageSlot(0, new(10), 80), new StorageSlot(1, new(10), 40))
                : Bag("current", 0, (uint)i)).ToArray();
            var query = new InventoryOptimizationQuery(Source: InventorySourceFilter.Current,
                Scenario: OrganizationScenario.ClearReview, Supply: SupplySelection.NoReservation);
            InventoryOptimizationRow Row(long retain) => InventoryOptimizer.Analyze([Fact()], full, [],
                [new(new(10), false, retain)], query, knowledge: Shops()).Rows.Single();
            Check(Row(0).Evidence is { AdditionalFreed: 2, Excess: null });
            Check(Row(100).Evidence is { AdditionalFreed: null, Review: QuantityReview.Reserved });
        });
        test("Capacity facts retain explicit empty partial and unavailable cells independently from optimization filters", () =>
        {
            StorageContainer[] storage = [
                new("current", 0, 0, 35, DataQuality.Fresh, false, SlotPositionKind.Storage,
                    [new(0, new ItemKey(10), 2), new(1, null, 0), new(2, null, 1, true)]),
                new("current", 0, 1, 35, DataQuality.Unavailable, true, SlotPositionKind.Storage, []),
                new("retainer", 1, 12999, 175, DataQuality.Stale, true, SlotPositionKind.Unknown, [new(0, new ItemKey(10), 8)])
            ];
            var capacity = InventoryCapacity.Calculate(storage, [1, 2]);
            var current = capacity.Single(x => x.Storage.Source == "current");
            Check(current is { Capacity: 140, Occupied: 2, Empty: 1, Unknown: 137 });
            Check(capacity.All(x => x.Capacity == x.Occupied + x.Empty + x.Unknown));
            Check(!capacity.Any(x => x.Storage.Extra));
            foreach (var query in new[] { new InventoryOptimizationQuery(), new(Text: "nothing"),
                new(Rule: InventoryOptimizationRule.SmallStacks, Page: 9), new(NativeCategoryId: 99) })
                Check(Analyze(storage, query).Usage.SequenceEqual(capacity));
        });
        test("Complete empty and full bags preserve occupied empty unknown invariants and reject malformed input", () =>
        {
            foreach (var occupied in new[] { 0, 19, 35 })
            {
                var containers = Enumerable.Range(0, 4).Select(page => Bag("current", 0, (uint)page,
                    Enumerable.Range(0, occupied).Select(slot => new StorageSlot(slot, new ItemKey((uint)(slot + 10)), 1)).ToArray())).ToArray();
                var usage = InventoryCapacity.Calculate(containers, []).Single(x => x.Storage.Source == "current");
                Check(usage.Capacity == 140 && usage.Occupied == occupied * 4 && usage.Empty == 140 - occupied * 4 && usage.Unknown == 0);
            }
            var unknown = InventoryCapacity.Calculate([], [1]).Single(x => x.Storage.Source == "retainer");
            Check(unknown.Occupied == 0 && unknown.Empty == 0 && unknown.Unknown == unknown.Capacity);
            Reject<InvalidDataException>(() => InventoryCapacity.Calculate([Bag("current", 0, 0), Bag("current", 0, 0)], []));
            Reject<InvalidDataException>(() => new StorageContainer("current", 0, 0, 35, DataQuality.Fresh, true,
                SlotPositionKind.Storage, [new(1, null, 0), new(1, new ItemKey(10), 1)]));
        });
        test("Raw and sorted retainer snapshots share capacity preview quantity holdings and tooltip facts", () =>
        {
            var sample = RetainerInventoryTests.Sample(quantity: 6);
            var raw = new RetainerSnapshot(sample.Token, sample.CapturedAt, sample.Containers);
            foreach (var snapshot in new[] { sample, raw })
            {
                var storage = snapshot.Present(1);
                var capacity = InventoryCapacity.Calculate(storage, [1]).Single(x => x.Storage.Source == "retainer");
                var cells = storage.Where(c => c.Container != 12001).SelectMany(c => c.Layout()).ToArray();
                var preview = cells.Where(x => x?.Item == new ItemKey(10, true)).Sum(x => x!.Quantity);
                var holdings = ItemHoldings.Read(new(10, true), new("current", "", DataQuality.Unknown), storage);
                var tooltip = new ItemTooltipHoldingsIndex(storage).Read(10, new("current", "", DataQuality.Unknown));
                var analysis = Analyze(storage, new(Source: InventorySourceFilter.Retainers,
                    Rule: InventoryOptimizationRule.SmallStacks, SmallStackThreshold: 10));
                Check(cells.Length == 175 && capacity.Occupied == 1 && capacity.Empty == 174 && capacity.Unknown == 0);
                Check(preview == 6 && holdings.RetainersKnownQuantity == preview && tooltip.Single().Hq == preview
                    && analysis.Rows.Single().Quantity == preview
                    && analysis.Usage.Single(x => x.Storage == capacity.Storage) == capacity);
            }
        });
        test("Fresh full destination can absorb a partial stack without an empty slot and unrelated stored layouts do not taint it", () =>
        {
            var current = Enumerable.Range(0, 4).Select(page => Bag("current", 0, (uint)page,
                Enumerable.Range(0, 35).Select(slot => new StorageSlot(slot,
                    new ItemKey(page == 0 && slot == 0 ? 10u : (uint)(1000 + page * 35 + slot)),
                    page == 0 && slot == 0 ? 50 : 1)).ToArray()));
            var saddles = Enumerable.Range(0, 2).Select(page => new StorageContainer("saddlebag", 0,
                (uint)(4000 + page), 35, DataQuality.Fresh, true, SlotPositionKind.Display,
                page == 0 ? [new(0, new ItemKey(10), 40)] : []));
            var result = Analyze(current.Concat(saddles).Concat(Retainer(1)), new(Rule: InventoryOptimizationRule.Distributed));
            Check(result.Rows.Single().Consolidation is
            {
                Status: InventoryConsolidationStatus.Ready,
                Target.Source: "current", AvailableEmptySlots: 0, AdditionalEmptySlots: 0, HasHistoricalLocations: false
            });
        });
        test("Optimization capacities positions and tied consolidation targets follow roster order rather than aliases", () =>
        {
            StorageContainer[] storage =
            [
                .. Retainer(1, new StorageSlot(0, new ItemKey(10), 4)),
                .. Retainer(2, new StorageSlot(0, new ItemKey(10), 4)),
                .. Retainer(3, new StorageSlot(0, new ItemKey(10), 4))
            ];
            var result = InventoryOptimizer.Analyze([Fact()], storage, [3, 1, 2, 4], [],
                new(Source: InventorySourceFilter.Retainers, Rule: InventoryOptimizationRule.Distributed));
            Check(result.Usage.Select(x => x.Storage.Owner).SequenceEqual([3, 1, 2, 4]));
            var row = result.Rows.Single();
            Check(row.Locations.Select(x => x.Owner).SequenceEqual([3, 1, 2]));
            Check(row.Consolidation?.Target?.Owner == 3);
            Check(result.Usage.Last().Quality == DataQuality.Unknown && result.Usage.Last().Unknown == 175);
        });
        test("Shared storage ordering keeps unknown owners without changing the published roster snapshot", () =>
        {
            var first = new InventoryOwnerOrder([3, 1, 3, 0, -1]);
            (string Source, int Owner)[] input =
            [
                ("saddlebag", 0), ("retainer", 2), ("retainer", 1),
                ("current", 0), ("retainer", 3), ("retainer", 4)
            ];
            Check(first.Order(input, x => x.Source, x => x.Owner).SequenceEqual([
                ("current", 0), ("retainer", 3), ("retainer", 1),
                ("retainer", 2), ("retainer", 4), ("saddlebag", 0)
            ]));
            var next = new InventoryOwnerOrder([1, 3]);
            Check(first.RetainerRank(3) == 0 && next.RetainerRank(1) == 0);
        });
        test("Selected custom tags exclude every matching quality from all rules across every location", () =>
        {
            var king = new TagDefinition(Guid.NewGuid(), "鱼王");
            var retired = new TagDefinition(Guid.NewGuid(), "绝版HQ");
            var personal = new PersonalData { TagDefinitions = [king, retired] };
            personal.GetOrCreate(new(10)).Tags = ["鱼王"];
            personal.GetOrCreate(new(20, true)).Tags = ["绝版HQ"];
            StorageContainer[] storage =
            [
                Bag("current", 0, 0, new(0, new ItemKey(10), 2), new(1, new ItemKey(10), 2),
                    new(2, new ItemKey(10, true), 2), new(3, new ItemKey(10, true), 2),
                    new(4, new ItemKey(20, true), 2)),
                .. Retainer(1, new(0, new ItemKey(10), 2), new(1, new ItemKey(10), 2))
            ];
            var policies = OptimizationPolicy.FromPersonal(personal, new HashSet<Guid> { king.Id, retired.Id });
            foreach (var rule in Enum.GetValues<InventoryOptimizationRule>())
            {
                var result = InventoryOptimizer.Analyze([Fact(10, sell: 3), Fact(20, sell: 3)], storage, [1], policies, new(Rule: rule));
                Check(result.Rows.All(row => row.Key != new ItemKey(10) && row.Key != new ItemKey(20, true)));
            }
            var all = InventoryOptimizer.Analyze([Fact(10)], storage, [1], policies, new());
            Check(all.Rows.Single().Key == new ItemKey(10, true)
                && all.WithinStorageFreed == 1 && all.AcrossStorageFreed == 0
                && all.Usage.Single(usage => usage.Storage.Source == "current").Occupied == 5);
            // 分析输入已冻结；后续修改标签不能改变这份策略。
            personal.GetOrCreate(new(10)).Tags.Clear();
            Check(policies.Single(policy => policy.Item == new ItemKey(10)).Excluded);
        });
        test("Excluded tag IDs follow renamed definitions and unknown tagged items never enter estimates", () =>
        {
            var id = Guid.NewGuid();
            var personal = new PersonalData { TagDefinitions = [new(id, "Renamed")] };
            personal.GetOrCreate(new(999)).Tags = ["renamed"];
            var policies = OptimizationPolicy.FromPersonal(personal, new HashSet<Guid> { id, Guid.NewGuid() });
            var result = InventoryOptimizer.Analyze([], [Bag("current", 0, 0, new StorageSlot(0, new ItemKey(999), 2))],
                [], policies, new());
            Check(result.Total == 0 && result.UnknownStackItems == 0 && result.Usage[0].Occupied == 1);
            Check(!OptimizationPolicy.FromPersonal(personal, null).Single().Excluded);
        });
        test("Optimizer counts within storage and additional cross storage space without double counting", () =>
        {
            var page = Analyze([Bag("current", 0, 0, new(0, new ItemKey(10), 20), new(1, new ItemKey(10), 30)),
                Bag("retainer", 1, 10000, new(0, new ItemKey(10), 10), new(1, new ItemKey(10), 15)),
                Bag("retainer", 2, 10000, new StorageSlot(0, new ItemKey(10), 24))]);
            var row = page.Rows.Single();
            Check(row.Quantity == 99 && row.StackCount == 5 && row.WithinStorageFreed == 2 && row.AcrossStorageFreed == 2 && row.TotalFreed == 4);
            Check(page.WithinStorageFreed == 2 && page.AcrossStorageFreed == 2 && row.Locations.Count == 5);
        });
        test("Optimizer respects full stack boundaries and recomputes after source filtering", () =>
        {
            var bags = new[] { Bag("current", 0, 0, new(0, new ItemKey(10), 50), new(1, new ItemKey(10), 50)),
                Bag("retainer", 1, 10000, new StorageSlot(0, new ItemKey(10), 98)) };
            Check(Analyze(bags).Rows.Single().AcrossStorageFreed == 1);
            var filtered = Analyze(bags, new(Source: InventorySourceFilter.Current));
            Check(filtered.Total == 0 && filtered.Usage.Count == 1 && filtered.AcrossStorageFreed == 0);
            var exact = Analyze([Bag("current", 0, 0, new(0, new ItemKey(10), 99), new(1, new ItemKey(10), 1))]);
            Check(exact.Rows.Single().WithinStorageFreed == 0 && exact.Rows.Single().SmallStackCount == 1);
        });
        test("Optimizer keeps HQ independent and does not merge nonstackable items", () =>
        {
            var page = Analyze([Bag("current", 0, 0, new(0, new ItemKey(10), 2), new(1, new ItemKey(10, true), 3))]);
            Check(page.Total == 2 && page.Rows.All(x => x.WithinStorageFreed == 0 && x.AcrossStorageFreed == 0));
            Check(Analyze([Bag("current", 0, 0, new(0, new ItemKey(10), 1), new(1, new ItemKey(10), 1))], facts: [Fact(stack: 1)]).Total == 0);
        });
        test("Optimizer counts excluded items as occupied without analyzing their identities", () =>
        {
            var page = Analyze([Bag("current", 0, 0, new(0, new ItemKey(10), 1, true), new(1, null, 1, true), new(2, new ItemKey(10), 2))]);
            var usage = page.Usage.Single(x => x.Storage.Source == "current");
            Check(usage.Occupied == 3 && usage.Empty == 32 && usage.Unknown == 105 && page.Rows.Single().Quantity == 2);
        });
        test("Optimizer distinguishes partial unknown cells from explicit empty cells and missing retainers", () =>
        {
            var page = Analyze([new("current", 0, 0, 35, DataQuality.Fresh, false, SlotPositionKind.Storage,
                [new(0, new ItemKey(10), 1), new(1, null, 0)])]);
            var current = page.Usage.Single(x => x.Storage.Source == "current");
            Check(current.Occupied == 1 && current.Empty == 1 && current.Unknown == 138);
            Check(page.Usage.Where(x => x.Storage.Source == "retainer").All(x => x.Capacity == 175 && x.Unknown == 175 && x.Empty == 0 && x.Quality == DataQuality.Unknown));
        });
        test("Optimizer quantity summaries support NPC totals without claiming slots or free capacity", () =>
        {
            var page = Analyze([new("retainer", 1, 12999, 175, DataQuality.Stale, true, SlotPositionKind.Unknown,
                [new(0, new ItemKey(10), 8), new(1, new ItemKey(10), 7)])], facts: [Fact(sell: 3)], knowledge: Shops());
            var row = page.Rows.Single();
            var usage = page.Usage.Single(x => x.Storage == new InventoryStorageKey("retainer", 1));
            Check(row.Quantity == 15 && row.NpcSaleValue == 45 && row.StackCount is null && row.TotalFreed == 0 && page.UnknownStackItems == 1);
            Check(usage.Unknown == 175 && usage.Empty == 0 && usage.Occupied == 0);
        });
        test("Optimizer treats the two saddlebag groups independently and excludes crystal capacity", () =>
        {
            var page = Analyze([Bag("saddlebag", 0, 4000, new StorageSlot(0, new ItemKey(10), 2)), Bag("saddlebag", 0, 4001),
                Bag("saddlebag", 0, 4100, new StorageSlot(1, new ItemKey(10), 3)), Bag("saddlebag", 0, 4101),
                new("current", 0, 2001, 18, DataQuality.Fresh, true, SlotPositionKind.Storage, [new(0, new ItemKey(10), 9999)])], new(Source: InventorySourceFilter.Saddlebags));
            Check(page.Usage.Count == 2 && page.Usage.All(x => x.Capacity == 70 && x.Occupied == 1 && x.Empty == 69 && x.Unknown == 0));
            Check(page.Rows.Single().Quantity == 5 && page.Rows.Single().WithinStorageFreed == 0 && page.Rows.Single().AcrossStorageFreed == 1);
        });
        test("Optimizer accepts seven raw retainer pages and five mapped pages with identical capacity", () =>
        {
            var raw = Enumerable.Range(0, 7).Select(i => new StorageContainer("retainer", 1, (uint)(10000 + i), 25,
                DataQuality.Stale, true, SlotPositionKind.Storage, i == 6 ? [new(24, new ItemKey(10), 2)] : []));
            var mapped = Enumerable.Range(0, 5).Select(i => Bag("retainer", 1, (uint)(10000 + i), i == 4 ? [new(34, new ItemKey(10), 2)] : []));
            foreach (var bags in new[] { raw, mapped })
            {
                var usage = Analyze(bags).Usage.Single(x => x.Storage == new InventoryStorageKey("retainer", 1));
                Check(usage.Occupied == 1 && usage.Empty == 174 && usage.Unknown == 0 && usage.Quality == DataQuality.Stale);
            }
        });
        test("Optimizer does not estimate merges from unknown stack limits or overfull stacks", () =>
        {
            foreach (var limit in new int?[] { null, 0, 10 })
            {
                var page = Analyze([Bag("current", 0, 0, new(0, new ItemKey(10), 11), new(1, new ItemKey(10), 1)),
                    Bag("retainer", 1, 10000, new StorageSlot(0, new(10), 1))], facts: [Fact(stack: limit, sell: 2)]);
                Check(page.Rows.Single().TotalFreed == 0 && page.Rows.Single().SmallStackCount == 0 && page.UnknownStackItems == 1);
            }
            Check(Analyze([Bag("current", 0, 0, new StorageSlot(0, new ItemKey(999), 1))]).UnknownStackItems == 1);
        });
        test("Optimizer rejects duplicate mixed malformed and contradictory layouts", () =>
        {
            var bag = Bag("retainer", 1, 10000);
            Reject<InvalidDataException>(() => Analyze([bag, bag]));
            Reject<InvalidDataException>(() => Analyze([bag, new("retainer", 1, 12999, 175, DataQuality.Stale, true, SlotPositionKind.Unknown, [])]));
            Reject<InvalidDataException>(() => Analyze([bag, new("retainer", 1, 10001, 25, DataQuality.Stale, true, SlotPositionKind.Storage, [])]));
            foreach (var broken in new[] {
                new StorageContainer("current", 0, 0, 25, DataQuality.Fresh, true, SlotPositionKind.Display, []),
                new StorageContainer("current", 0, 0, 35, (DataQuality)999, true, SlotPositionKind.Display, []),
                new StorageContainer("current", 0, 0, 35, DataQuality.Fresh, true, SlotPositionKind.Unknown, []),
                Bag("current", 0, 0, new StorageSlot(0, null, 5)), Bag("retainer", 1, 10005) })
                Reject<InvalidDataException>(() => Analyze([broken]));
        });
        test("Optimizer unavailable storage does not prove inventory empty", () =>
        {
            var page = Analyze([new("current", 0, 0, 35, DataQuality.Unavailable, true, SlotPositionKind.Storage, [new(0, new ItemKey(10), 1)])]);
            Check(page.Total == 0 && page.Usage.Single(x => x.Storage.Source == "current").Unknown == 140);
        });
        test("Optimizer distinguishes static NPC list price from actual unconditional and conditional gil offers", () =>
        {
            var bags = new[] { Bag("current", 0, 0, new StorageSlot(0, new ItemKey(10), 10)) };
            var query = new InventoryOptimizationQuery(Rule: InventoryOptimizationRule.NpcPurchasable);
            Check(Analyze(bags, query, [Fact(buy: 1)]).Total == 0);
            var knowledge = Shops(Offer(300), Offer(200), Offer(5, conditional: true), Offer(1, kind: VendorKind.Exchange));
            var row = Analyze(bags, query, [Fact(buy: 99, sell: 4)], knowledge).Rows.Single();
            Check(row.Npc.BaseBuyPrice == 99 && row.Npc.BuyPrice == 200 && row.Npc.ConditionalBuyPrice == 5 && row.NpcSaleValue == 40);
            Check(Analyze(bags, query with
            {
                MaximumNpcBuyPrice = 199
            }, knowledge: knowledge).Total == 0);
            Check(Analyze(bags, query, knowledge: Shops(Offer(10, conditional: true))).Total == 0);
            Check(Analyze(bags, query, knowledge: new([], [Offer(10)], vendorDataAvailable: false, achievementRewards: [])).Total == 0);
        });
        test("Optimizer excludes exchange unresolved bundled HQ and non-gil costs from repurchase candidates", () =>
        {
            var invalid = new[] { Offer(1, kind: VendorKind.Exchange), Offer(1, resolved: false), Offer(1, currency: null),
                Offer(1, currency: 20), Offer(1, count: 2), Offer(1, item: new(10, true)), Offer(0),
                Offer(1) with { Receives = [new(new(10), 1), new(new(20), 1)] },
                Offer(1) with { Costs = [new(1, 1, "金币"), new(20, 1, "代币")] } };
            foreach (var offer in invalid)
                Check(Analyze([Bag("current", 0, 0, new StorageSlot(0, new ItemKey(10), 5))], new(Rule: InventoryOptimizationRule.NpcPurchasable), knowledge: Shops(offer)).Total == 0);
        });
        test("Optimizer calculates NQ sale value only and preserves protected and retain policy", () =>
        {
            var page = Analyze([Bag("current", 0, 0, new(0, new ItemKey(10), 2), new(1, new ItemKey(10, true), 3))],
                facts: [Fact(sell: 7)], knowledge: Shops(), policies: [new(new(10), true, 50)]);
            var nq = page.Rows.Single(x => !x.Key.IsHQ);
            var hq = page.Rows.Single(x => x.Key.IsHQ);
            Check(nq.NpcSaleValue == 14 && nq.Protected && nq.RetainQuantity == 50);
            Check(hq.NpcSaleValue is null && hq.Npc.BuyPrice is null && hq.Npc.BaseSellPrice == 7 && !hq.Protected);
            Check(Analyze([Bag("current", 0, 0, new StorageSlot(0, new ItemKey(10), 5))], new(Rule: InventoryOptimizationRule.NpcSale), [Fact(sell: 0)]).Total == 0);
        });
        test("Optimizer surfaces distributed items even when centralizing them does not free a slot", () =>
        {
            var bags = new[]
            {
                Bag("current", 0, 0, new StorageSlot(0, new ItemKey(10), 99)),
                Bag("retainer", 1, 10000, new StorageSlot(0, new ItemKey(10), 99)),
                Bag("saddlebag", 0, 4000, new StorageSlot(0, new ItemKey(10), 1)),
            };
            var row = Analyze(bags, new(Rule: InventoryOptimizationRule.Distributed)).Rows.Single();
            Check(row.IsDistributed && row.StorageCount == 3 && row.TotalFreed == 0);
            Check(Analyze(bags).Rows.Single().StorageCount == 3);
            Check(Analyze(bags, new(Rule: InventoryOptimizationRule.Distributed, Source: InventorySourceFilter.Current)).Total == 0);
        });
        test("Optimizer does not claim consolidation for nonstackable or unknown-stack items", () =>
        {
            var bags = Retainer(1, new StorageSlot(0, new ItemKey(10), 1))
                .Concat(Retainer(2, new StorageSlot(0, new ItemKey(10), 1))).ToArray();
            var query = new InventoryOptimizationQuery(Rule: InventoryOptimizationRule.Distributed, Source: InventorySourceFilter.Retainers);
            var nonstackable = Analyze(bags, query, [Fact(stack: 1)]).Rows.Single().Consolidation!;
            var unknown = Analyze(bags, query, [Fact(stack: null)]).Rows.Single().Consolidation!;
            Check(nonstackable.Status == InventoryConsolidationStatus.NotStackable && nonstackable.PotentialFreedSlots == 0);
            Check(unknown.Status == InventoryConsolidationStatus.UnknownStackData && unknown.Target is null);
        });
        test("Optimizer proposes a known consolidation destination and reports stale or unknown inventory", () =>
        {
            var bags = Retainer(1, new StorageSlot(0, new ItemKey(10), 30))
                .Concat(Retainer(2, new StorageSlot(0, new ItemKey(10), 10))).ToArray();
            var row = Analyze(bags, new(Rule: InventoryOptimizationRule.Distributed, Source: InventorySourceFilter.Retainers)).Rows.Single();
            var suggestion = row.Consolidation!;
            Check(suggestion.Status == InventoryConsolidationStatus.VerifyInventory
                && suggestion.Target == new InventoryStorageKey("retainer", 1)
                && suggestion.PotentialFreedSlots == 1 && suggestion.AdditionalEmptySlots == 0
                && suggestion.AvailableEmptySlots == 174 && suggestion.TargetQuality == DataQuality.Stale
                && !suggestion.HasUnknownLocations && suggestion.HasHistoricalLocations);

            var incomplete = Analyze([Bag("retainer", 1, 10000, new StorageSlot(0, new ItemKey(10), 30)),
                    Bag("retainer", 2, 10000, new StorageSlot(0, new ItemKey(10), 10))],
                new(Rule: InventoryOptimizationRule.Distributed, Source: InventorySourceFilter.Retainers)).Rows.Single().Consolidation!;
            Check(incomplete.Status == InventoryConsolidationStatus.NoKnownDestination && incomplete.HasUnknownLocations);
        });
        test("Optimizer chooses an empty known destination when current holders cannot fit the consolidated stacks", () =>
        {
            var bags = FullRetainer(1, 99).Concat(FullRetainer(2, 99)).Concat(Retainer(3)).ToArray();
            var row = Analyze(bags, new(Rule: InventoryOptimizationRule.Distributed, Source: InventorySourceFilter.Retainers)).Rows.Single();
            var suggestion = row.Consolidation!;
            Check(suggestion.Status == InventoryConsolidationStatus.VerifyInventory
                && suggestion.Target == new InventoryStorageKey("retainer", 3)
                && suggestion.AdditionalEmptySlots == 2 && suggestion.AvailableEmptySlots == 175
                && suggestion.PotentialFreedSlots == 0);

            var noRoom = Analyze(FullRetainer(1, 99).Concat(FullRetainer(2, 99)),
                new(Rule: InventoryOptimizationRule.Distributed, Source: InventorySourceFilter.Retainers)).Rows.Single().Consolidation!;
            Check(noRoom.Status == InventoryConsolidationStatus.SpaceShortage
                && noRoom.Target == new InventoryStorageKey("retainer", 1)
                && noRoom.AdditionalEmptySlots == 1 && noRoom.AvailableEmptySlots == 0);
        });
        test("Optimizer prefers a fresh feasible destination over a stale holder", () =>
        {
            var bags = Enumerable.Range(0, 4).Select(page => Bag("current", 0, (uint)page))
                .Concat(Retainer(1, new StorageSlot(0, new ItemKey(10), 50)))
                .Concat([new StorageContainer("saddlebag", 0, 4000, 35, DataQuality.Stale, true,
                    SlotPositionKind.Display, [new StorageSlot(0, new ItemKey(10), 50)])]).ToArray();
            var row = Analyze(bags, new(Rule: InventoryOptimizationRule.Distributed)).Rows.Single();
            Check(row.Consolidation is
            {
                Status: InventoryConsolidationStatus.VerifyInventory,
                Target: { Source: "current" }, TargetQuality: DataQuality.Fresh, HasHistoricalLocations: true
            });
        });
        test("Optimizer identifies stock whose only indexed recipe use is actionable and estimates only that material", () =>
        {
            var recipes = new[]
            {
                new ItemRecipeInfo(100, 20, 2, "鍛铁匠", 20, [new(10, 3)]),
                new ItemRecipeInfo(101, 21, 1, "铸甲匠", 20, [new(11, 1)]),
                new ItemRecipeInfo(102, 22, 1, "刻木匠", 30, [new(11, 1)]),
                new ItemRecipeInfo(103, 23, 1, "炼金术士", 40, [new(12, 4)]),
            };
            var knowledge = new ItemKnowledgeIndex(recipes, []);
            var facts = new[] { Fact(10) with { Name = "铁矿" }, Fact(11) with { Name = "铜矿" },
                Fact(12) with { Name = "草药" }, Fact(20) with { Name = "铁锭" }, Fact(21), Fact(22), Fact(23) };
            StorageContainer[] bags = [Bag("current", 0, 0, new StorageSlot(0, new ItemKey(10), 8),
                new StorageSlot(1, new ItemKey(11), 5), new StorageSlot(2, new ItemKey(12), 3))];
            var result = Analyze(bags, new(Rule: InventoryOptimizationRule.RecipeSpecificMaterial), facts, knowledge);
            var row = result.Rows.Single();
            Check(row.Key.ItemId == 10 && row.RecipeUse is
            {
                RecipeId: 100, OutputId: 20, OutputName: "铁锭",
                IngredientQuantity: 3, Yield: 2, PotentialOutputQuantity: 4, Job: "鍛铁匠", Level: 20
            });
        });
        test("Optimizer filters inventory findings by the native item category", () =>
        {
            var first = Fact(10) with
            {
                NativeCategory = new(7, "木材", 2, 1, 3, "材料")
            };
            var second = Fact(20) with
            {
                NativeCategory = new(8, "矿石", 2, 2, 3, "材料")
            };
            StorageContainer[] bags = [Bag("current", 0, 0, new StorageSlot(0, new ItemKey(10), 2), new StorageSlot(1, new ItemKey(20), 2))];
            var result = Analyze(bags, new(NativeCategoryId: 7), [first, second]);
            Check(result.Total == 1 && result.Rows.Single().Key.ItemId == 10);
        });
        test("Optimizer uses default regex exact numeric IDs and deterministic clamped pagination", () =>
        {
            var facts = Enumerable.Range(1, 45).Select(i => Fact((uint)i)).ToArray();
            var bags = new[] { Bag("current", 0, 0, Enumerable.Range(1, 35).Select(i => new StorageSlot(i - 1, new ItemKey((uint)i), 1)).ToArray()),
                Bag("current", 0, 1, Enumerable.Range(36, 10).Select(i => new StorageSlot(i - 36, new ItemKey((uint)i), 1)).ToArray()) };
            var page = Analyze(bags, new(Page: 99), facts);
            Check(page.Total == 45 && page.PageCount == 3 && page.Page == 2 && page.Rows.Count == 5 && page.Rows[0].Key.ItemId == 41);
            Check(page.AllRows.Count == 45 && page.AllRows.Single(x => x.Key.ItemId == 20).Quantity == 1);
            var projection = new LocalTableProjection<InventoryOptimizationRow>();
            var table = new LocalTableStateModel();
            table.SetFilter("name", "45");
            var local = projection.GetPage(page.AllRows, table,
                () => [new("name", x => x.Item.Name, (a, b) => a.Key.ItemId.CompareTo(b.Key.ItemId))], 2, 20);
            Check(local.Total == 1 && local.Page == 0 && local.Rows.Single().Key.ItemId == 45);
            Check(Analyze(bags, new(Text: "10"), facts).Rows.Single().Key.ItemId == 10);
            Check(Analyze(bags, new(Text: "^(原木|木材20)$"), facts).Total == 2);
            Reject<ItemQueryException>(() => Analyze([], new(Text: "[")));
        });
        test("Optimizer honors cancellation validates options and catches monetary overflow", () =>
        {
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Reject<OperationCanceledException>(() => InventoryOptimizer.Analyze([], [], [], [], new(), cancelled.Token));
            Reject<ArgumentOutOfRangeException>(() => Analyze([], new(SmallStackThreshold: 0)));
            Reject<ArgumentOutOfRangeException>(() => Analyze([], new(MaximumNpcBuyPrice: -1)));
            Reject<OverflowException>(() => Analyze([Bag("current", 0, 0, new StorageSlot(0, new ItemKey(10), long.MaxValue))], facts: [Fact(sell: 2)], knowledge: Shops()));
        });
    }
}
