using Aetherfolio.Core;

static class StorageAndTagTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Storage/tag assertion failed.");
    }
    private static void Reject(Action body)
    {
        try
        {
            body();
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new Exception("Malformed data was accepted.");
    }
    private static void WithStore(Action<PersonalDataStore> body)
    {
        var directory = Path.Combine(Path.GetTempPath(), "aetherfolio-tags-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            body(new(Path.Combine(directory, "personal.json")));
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static InventorySnapshot Current() => new("current", "current", DataQuality.Fresh, new Dictionary<ItemKey, long> { [new(10)] = 4 }, true);
    private static StorageContainer Container(string source, int owner, uint type, DataQuality quality, params StorageSlot[] slots)
        => new(source, owner, type, 35, quality, quality == DataQuality.Fresh, source == "current" ? SlotPositionKind.Storage : SlotPositionKind.Display, slots);
    private static ItemBrowser Browser(params StorageContainer[] storage)
        => new([new(10, "原木", "木材", false), new(20, "树脂", "材料", false)], Current(), [new(new(10), 1)], new(), storage);

    public static void Register(Action<string, Action> test)
    {
        test("Armory permutations preserve holes, occupied counts and marks on identical rings", () =>
        {
            var raw = new StorageContainer("armory", 0, 3300, 50, DataQuality.Fresh, true, SlotPositionKind.Storage,
                Enumerable.Range(0, 50).Select(i => i is 0 or 48 ? new StorageSlot(i, new(42), 1) : new StorageSlot(i, null, 0)));
            var order = Enumerable.Range(0, 50).Reverse().Select(i => new InventorySlotAddress(0, i)).ToArray();
            var display = ArmoryInventory.Present(raw, order);
            Check(display.PositionKind == SlotPositionKind.Display && display.Capacity == 50 && display.OccupiedSlots == 2);
            Check(display.Layout()[0]!.Item is null && display.Locations.Select(s => s.Slot).SequenceEqual([1, 49]));
            var now = DateTimeOffset.UtcNow;
            var evidence = new EquipmentEvidence([new(3300, 0, new(42), InstanceMark.Dyed),
                new(3300, 48, new(42), InstanceMark.Melded)], null, now);
            Check(evidence.Read(display.Locations.First(), now) == InstanceMark.Melded
                && evidence.Read(display.Locations.Last(), now) == InstanceMark.Dyed
                && evidence.Read(raw.Locations.First(), now) == InstanceMark.Dyed);
            Check(evidence.Read(raw.Locations.First() with { PositionKind = SlotPositionKind.Display }, now) is null);
            Check(InventoryCapacity.SamePlanningFacts([raw], [display]) && !ArmoryInventory.IsCompleteFresh([display]));
            Check(ReferenceEquals(raw, ArmoryInventory.Present(raw, null))
                && ReferenceEquals(raw, ArmoryInventory.Present(raw, order[..35])));
            foreach (var invalid in new InventorySlotAddress[] { new(1, 49), new(0, 48), new(0, -1), new(0, 50) })
            {
                order[0] = invalid;
                Check(ReferenceEquals(raw, ArmoryInventory.Present(raw, order)));
            }
        });
        test("Tag writes enforce character limits and reject overflow without changing references", () => WithStore(store =>
        {
            var data = new PersonalData();
            var name = new string('签', UserInputLimits.TagName);
            var tag = TagRegistry.Create(data, name);
            TagRegistry.Assign(data, new(10), [tag.Id]);
            Reject(() => TagRegistry.Create(data, name + "溢"));
            Reject(() => TagRegistry.Rename(data, tag.Id, name + "溢"));
            Check(data.TagDefinitions.Single().Name == name && data.Items.Single().Tags.Single() == name);
            store.Save(data);
            Check(store.Load().Data.TagDefinitions.Single().Name == name);
            var saved = SavedItemFilterRegistry.Create(data, new string('筛', UserInputLimits.SavedFilterName), new());
            Reject(() => SavedItemFilterRegistry.Rename(data, saved.Id, saved.Name + "溢"));
        }));
        test("Long legacy tags survive loading unrelated saves and migration until explicitly renamed", () => WithStore(store =>
        {
            var name = new string('旧', 48);
            var data = new PersonalData();
            data.GetOrCreate(new(10)).Tags = [name];
            TagRegistry.ImportLegacy(data);
            store.Save(data);
            data = store.Load().Data;
            data.Items.Single().IsProtected = true;
            store.Save(data);
            Check(store.Load().Data.TagDefinitions.Single().Name == name);
            TagRegistry.Rename(data, data.TagDefinitions.Single().Id, "保留旧物");
            Check(data.Items.Single().Tags.Single() == "保留旧物");
        }));
        test("Resource access defaults to active character and always rejects another account", () =>
        {
            var scope = new ResourceAccessScope(123, "verified-account-A");
            Check(scope.CanInspect(123) && !scope.CanInspect(456, "verified-account-A"));
            Check(scope.CanInspect(456, "verified-account-A", true));
            Check(!scope.CanInspect(456, "verified-account-B", true) && !scope.CanInspect(456, null, true));
            Check(!new ResourceAccessScope(123).CanInspect(456, "verified-account-A", true) && !new ResourceAccessScope(0).CanInspect(0));
        });
        test("Character partitions never load unassigned legacy or other character policies", () => WithStore(store =>
        {
            var root = Path.GetDirectoryName(store.FilePath)!;
            var partitions = new CharacterDataPartition(root);
            var legacy = Path.Combine(root, "personal-data.json");
            File.WriteAllText(legacy, "legacy-do-not-import");
            Check(partitions.HasUnassignedLegacy);
            var first = partitions.OpenCurrent(123);
            var second = partitions.OpenCurrent(456);
            Check(first.FilePath != second.FilePath && first.Load().Data.Items.Count == 0 && second.Load().Data.Items.Count == 0);
            var data = new PersonalData();
            data.GetOrCreate(new(10)).Note = "first-character";
            first.Save(data);
            Check(new CharacterDataPartition(root).OpenCurrent(123).Load().Data.Items.Single().Note == "first-character");
            Check(second.Load().Data.Items.Count == 0 && File.ReadAllText(legacy) == "legacy-do-not-import");
            Check(Path.GetFileName(Path.GetDirectoryName(first.FilePath))!.Length == 64);
        }));
        test("Unavailable identity and damaged partition key fail closed", () => WithStore(store =>
        {
            var root = Path.GetDirectoryName(store.FilePath)!;
            var partitions = new CharacterDataPartition(root);
            var refused = false;
            try
            {
                partitions.OpenCurrent(0);
            }
            catch (InvalidOperationException)
            {
                refused = true;
            }
            Check(refused);
            File.WriteAllText(Path.Combine(root, "character-partition.key"), "invalid");
            Reject(() => partitions.OpenCurrent(123));
        }));
        test("v2 tags migrate into one shared registry preserving policy and case references", () => WithStore(store =>
        {
            File.WriteAllText(store.FilePath, """{"schemaVersion":2,"locale":"zh-CN","items":[{"item":{"itemId":10},"tags":["Craft","craft","  木工  "],"note":"保留","retainQuantity":8},{"item":{"itemId":20},"tags":["CRAFT"]}]}""");
            var loaded = store.Load();
            Check(loaded.WasMigrated && loaded.Data.TagDefinitions.Count == 2 && loaded.Data.Items[0].RetainQuantity == 8);
            Check(loaded.Data.Items[1].Tags.Single() == "Craft");
            store.Save(loaded.Data);
            var ids = store.Load().Data.TagDefinitions.Select(x => x.Id);
            Check(ids.SequenceEqual(loaded.Data.TagDefinitions.Select(x => x.Id)));
        }));
        test("v3 missing duplicate or dangling registry cannot silently become empty", () => WithStore(store =>
        {
            foreach (var json in new[] {
                """{"schemaVersion":3,"locale":"zh-CN","items":[]}""",
                """{"schemaVersion":3,"locale":"zh-CN","items":[],"tagDefinitions":[],"TagDefinitions":[]}""",
                """{"schemaVersion":3,"locale":"zh-CN","items":[{"item":{"itemId":10},"tags":["missing"]}],"tagDefinitions":[]}""" })
            {
                File.WriteAllText(store.FilePath, json);
                Reject(() => store.Load());
            }
        }));
        test("v3 migrates into current schema with an empty saved-filter registry", () => WithStore(store =>
        {
            File.WriteAllText(store.FilePath, """{"schemaVersion":3,"locale":"zh-CN","items":[],"tagDefinitions":[]}""");
            var loaded = store.Load();
            Check(loaded.WasMigrated && loaded.Data.SchemaVersion == PersonalDataStore.CurrentSchemaVersion && loaded.Data.SavedFilters.Count == 0);
            store.Save(loaded.Data);
            var roundTrip = store.Load().Data;
            Check(roundTrip.SchemaVersion == PersonalDataStore.CurrentSchemaVersion && roundTrip.SavedFilters.Count == 0);
            foreach (var invalid in new[]
            {
                """{"schemaVersion":4,"locale":"zh-CN","items":[],"tagDefinitions":[]}""",
                """{"schemaVersion":4,"locale":"zh-CN","items":[],"tagDefinitions":[],"savedFilters":[],"SavedFilters":[]}"""
            })
            {
                File.WriteAllText(store.FilePath, invalid);
                File.Delete(store.BackupPath);
                Reject(() => store.Load());
            }
        }));
        test("Shared tag rename/delete update item policies and saved filter references atomically", () => WithStore(store =>
        {
            var data = new PersonalData();
            var tag = TagRegistry.Create(data, "材料");
            TagRegistry.Assign(data, new(10), [tag.Id]);
            TagRegistry.Assign(data, new(10, true), [tag.Id]);
            var saved = SavedItemFilterRegistry.Create(data, "木料", new ItemBrowseFilter(Text: "白桦", Scope: ItemBrowseScope.Personal,
                Tag: "材料", Source: InventorySourceFilter.Retainers, Container: 10000));
            data.Items[0].IsProtected = true;
            data.Items[0].Note = "keep";
            var renamed = PersonalDataEditor.SaveChanges(data, copy => TagRegistry.Rename(copy, tag.Id, "木工"), store.Save);
            Check(TagRegistry.ReferenceCount(renamed, tag.Id) == 2 && renamed.Items.All(x => x.Tags.Single() == "木工"));
            Check(renamed.SavedFilters.Single().Filter.Tag == "木工" && renamed.SavedFilters.Single().Id == saved.Id);
            Check(data.TagDefinitions.Single().Name == "材料");
            var deleted = PersonalDataEditor.SaveChanges(renamed, copy => TagRegistry.Delete(copy, tag.Id), store.Save);
            Check(deleted.TagDefinitions.Count == 0 && deleted.Items.All(x => x.Tags.Count == 0) && deleted.Items[0].IsProtected && deleted.Items[0].Note == "keep");
            Check(deleted.SavedFilters.Single().Filter.Tag == "" && deleted.SavedFilters.Single().Filter.Text == "白桦");
            Check(store.Load().Data.SavedFilters.Single().Filter.Tag == "");
        }));
        test("Saved filters persist query conditions without transient retainer ordinals", () => WithStore(store =>
        {
            var data = new PersonalData();
            var tag = TagRegistry.Create(data, "收藏");
            var captured = ItemBrowseFilter.FromQuery(new ItemBrowseQuery(Text: "原木", Scope: ItemBrowseScope.Personal,
                Tag: "收藏", Owner: 3, Source: InventorySourceFilter.Retainers, Container: 10000,
                MinQuantity: 2, MaxQuantity: 20, UseRegex: true, Options: new(MinLevel: 10), CategoryGroup: 6, Category: "木材"));
            Check(!typeof(ItemBrowseFilter).GetProperties().Any(x => x.Name == "Owner"));
            Check(captured.ToQuery().Owner == 0 && captured.Source == InventorySourceFilter.Retainers && captured.Container == 10000);
            SavedItemFilterRegistry.Create(data, "当前条件", captured);
            store.Save(data);
            var loaded = store.Load().Data;
            Check(loaded.SavedFilters.Single().Filter == captured && loaded.TagDefinitions.Single().Id == tag.Id);
            Check(loaded.SavedFilters.Single().Filter.ToQuery() is { CategoryGroup: 6, Category: "木材", Text: "原木", UseRegex: true });
            var duplicate = new PersonalData();
            SavedItemFilterRegistry.Create(duplicate, "A", new());
            Reject(() => SavedItemFilterRegistry.Create(duplicate, "a", new()));
        }));
        test("Equivalent saved conditions normalize empty options and tag case without altering saved definitions", () => WithStore(store =>
        {
            var data = new PersonalData();
            TagRegistry.Create(data, "Craft");
            var original = SavedItemFilterRegistry.Create(data, "原方案", new(Tag: "Craft", UseRegex: true));
            var captured = original.Filter with
            {
                Options = new(),
                Tag = "craft"
            };
            Check(SavedItemFilterRegistry.Equivalent(original.Filter, captured));
            // 明确另存允许条件重复，名称仍必须不同；复用只应用原记录，不必创建新定义。
            var separate = SavedItemFilterRegistry.Create(data, "另存", captured);
            store.Save(data);
            var loaded = store.Load().Data;
            Check(loaded.SavedFilters.Count == 2 && loaded.SavedFilters[0] == original && separate.Id != original.Id);
            Check(SavedItemFilterRegistry.Equivalent(loaded.SavedFilters[0].Filter, loaded.SavedFilters[1].Filter));
        }));
        test("Equivalent saved conditions keep every stored restriction and ordering distinct", () =>
        {
            var original = new ItemBrowseFilter();
            ItemBrowseFilter[] different = [
                original with { Text = "木材" }, original with { Scope = ItemBrowseScope.Catalog },
                original with { Category = "木材" }, original with { CategoryGroup = 6 }, original with { Tag = "Craft" },
                original with { Quality = ItemQualityFilter.Hq }, original with { Policy = ItemPolicyFilter.Protected },
                original with { Source = InventorySourceFilter.All }, original with { Container = 10000 },
                original with { MinQuantity = 0 }, original with { MaxQuantity = 10 },
                original with { Status = DataQuality.Stale }, original with { Sort = ItemBrowseSort.Name },
                original with { ReverseSort = true }, original with { UseRegex = true },
                original with { Options = new(Equippable: true, MinLevel: 1, MaxLevel: 100, MinMateriaSlots: 0) },
                original with { Options = new(MinItemLevel: 0, MaxItemLevel: 100) },
                original with { Options = new(Tradable: false, Craftable: true, Dyeable: true, Desynthesizable: false) },
                original with { Options = new(AdvancedMelding: false, MaxMateriaSlots: 5) } ];
            Check(different.All(x => !SavedItemFilterRegistry.Equivalent(original, x)));
            Check(!SavedItemFilterRegistry.Equivalent(new(Text: "木材", UseRegex: true), new(Text: " 木材", UseRegex: true)));
            Check(!SavedItemFilterRegistry.Equivalent(new(Text: "a|b", UseRegex: true), new(Text: "[ab]", UseRegex: true)));
            var query = new ItemBrowseQuery(Text: "木材", Owner: 1, Page: 9, PageSize: 10, UseRegex: true);
            Check(SavedItemFilterRegistry.Equivalent(ItemBrowseFilter.FromQuery(query),
                ItemBrowseFilter.FromQuery(query with
                {
                    Owner = 8,
                    Page = 0,
                    PageSize = 30
                })));
        });
        test("Tag table distinguishes known current inventory from stale or incomplete counts", () =>
        {
            var data = new PersonalData();
            var tag = TagRegistry.Create(data, "常用");
            TagRegistry.Assign(data, new(10), [tag.Id]);
            TagRegistry.Assign(data, new(10, true), [tag.Id]);
            SavedItemFilterRegistry.Create(data, "只看常用", new ItemBrowseFilter(Tag: "常用"));
            var known = new InventorySnapshot("current", "current", DataQuality.Fresh,
                new Dictionary<ItemKey, long> { [new(10)] = 3, [new(10, true)] = 0 }, true);
            var usage = TagRegistry.Usage(data, known)[tag.Id];
            Check(usage.ReferencedItems == 2 && usage.SavedFilters == 1 && usage.HeldItems == 1);
            Check(TagRegistry.Usage(data, new("current", "current", DataQuality.Fresh))[tag.Id].HeldItems is null);
            Check(TagRegistry.Usage(data, new("current", "current", DataQuality.Stale))[tag.Id].HeldItems is null);
        });
        test("Registry rejects duplicate names and failed save preserves registry and references", () =>
        {
            var data = new PersonalData();
            var tag = TagRegistry.Create(data, "Craft");
            TagRegistry.Assign(data, new(10), [tag.Id]);
            Reject(() => TagRegistry.Create(data, "craft"));
            try
            {
                _ = PersonalDataEditor.SaveChanges(data, copy => TagRegistry.Rename(copy, tag.Id, "changed"), _ => throw new IOException());
            }
            catch (IOException) { }
            Check(data.TagDefinitions.Single().Name == "Craft" && data.Items.Single().Tags.Single() == "Craft");
        });
        test("Unused public tags remain available for cross-page filtering", () =>
        {
            var data = new PersonalData();
            TagRegistry.Create(data, "任务");
            var browser = new ItemBrowser([], Current(), [], data);
            Check(browser.Tags.Single() == "任务");
        });
        test("Multi-source filtering isolates owner container quantity status and exact positions", () =>
        {
            var browser = Browser(Container("current", 0, 0, DataQuality.Fresh, new StorageSlot(4, new ItemKey(10), 4)),
                Container("retainer", 1, 10000, DataQuality.Stale, new StorageSlot(18, new ItemKey(10), 7)),
                Container("retainer", 2, 10001, DataQuality.Stale, new StorageSlot(31, new ItemKey(10), 11)));
            Check(browser.Query(new()).Rows.Single().Count.Quantity == 4);
            var all = browser.Query(new(Source: InventorySourceFilter.All)).Rows.Single();
            Check(all.Count.Quantity == 22 && all.Count.Quality == DataQuality.Stale && all.ExcessQuantity is null && all.Locations.Count == 3);
            var row = browser.Query(new(Source: InventorySourceFilter.Retainers, Owner: 2, Container: 10001, MinQuantity: 10, MaxQuantity: 12, Status: DataQuality.Stale)).Rows.Single();
            Check(row.Count.Quantity == 11 && row.Locations.Single().Slot == 31);
            Check(browser.Query(new(Source: InventorySourceFilter.Retainers, Status: DataQuality.Fresh)).Total == 0);
        });
        test("Cache absence cannot prove zero and duplicate sources cannot double count", () =>
        {
            var container = Container("retainer", 1, 10000, DataQuality.Stale, new StorageSlot(1, new ItemKey(10), 7));
            var page = Browser(container).Query(new(Scope: ItemBrowseScope.Catalog, Source: InventorySourceFilter.Retainers));
            Check(page.Rows.Single(x => x.Key.ItemId == 20).Count.Quantity is null);
            Reject(() => Browser(container, container));
            Check(Browser(Container("current", 0, 0, DataQuality.Fresh, new StorageSlot(1, new ItemKey(10), 4)))
                .Query(new(Scope: ItemBrowseScope.Catalog, Source: InventorySourceFilter.All)).Rows.Single(x => x.Key.ItemId == 20).Count.Quantity is null);
        });
        test("Slot filter match set covers all pages and layout never compacts", () =>
        {
            var storage = Container("current", 0, 0, DataQuality.Fresh, new(3, new ItemKey(10), 4), new(24, new ItemKey(20), 2));
            var browser = Browser(storage);
            var page = browser.Query(new(Scope: ItemBrowseScope.Catalog, PageSize: 1));
            Check(page.Rows.Count == 1 && page.MatchingItems.Count == 2);
            var filtered = browser.Query(new(Text: "树脂", Scope: ItemBrowseScope.Catalog));
            var layout = storage.Layout();
            Check(filtered.MatchingItems.SetEquals([new ItemKey(20)]) && layout[3]?.Item == new ItemKey(10) && layout[24]?.Item == new ItemKey(20) && layout[23]?.Item is null);
        });
        test("Quantity limits exclude unknown values and reverse order preserves all matches", () =>
        {
            var browser = Browser(Container("retainer", 1, 10000, DataQuality.Stale, new(1, new ItemKey(10), 7), new(2, new ItemKey(20), 3)));
            var query = new ItemBrowseQuery(Source: InventorySourceFilter.Retainers, MinQuantity: 3, MaxQuantity: 7);
            var forward = browser.Query(query);
            var reverse = browser.Query(query with
            {
                ReverseSort = true
            });
            Check(forward.Rows.Select(x => x.Key).Reverse().SequenceEqual(reverse.Rows.Select(x => x.Key)) && forward.Total == 2);
        });
        test("Refresh gate merges bursts on trailing edge and follows late cache publication", () =>
        {
            var gate = new InventoryRefreshGate();
            var now = DateTimeOffset.UnixEpoch;
            Check(gate.Take(now));
            gate.Signal(now.AddMilliseconds(100));
            gate.Signal(now.AddMilliseconds(500));
            Check(!gate.Take(now.AddMilliseconds(900)) && gate.Pending);
            Check(gate.Take(now.AddMilliseconds(1200)) && !gate.Pending);
            Check(!gate.Take(now.AddMilliseconds(1900)) && gate.Take(now.AddMilliseconds(2200)));
        });
        test("Display permutation preserves empty cells HQ collectibles and totals across pages", () =>
        {
            var bags = Enumerable.Range(0, 4).Select(page => new StorageContainer("current", 0, (uint)page, 35,
                DataQuality.Fresh, true, SlotPositionKind.Storage, Enumerable.Range(0, 35).Select(slot =>
                    new StorageSlot(slot, slot == 2 ? new ItemKey((uint)(10 + page), page == 1) : null, slot == 2 ? page + 1 : 0, page == 2)))).ToArray();
            var order = Enumerable.Range(0, 140).Reverse().Select(i => new InventorySlotAddress(i / 35, i % 35)).ToArray();
            var display = InventoryDisplayOrder.Map(bags, order);
            Check(display.All(x => x.PositionKind == SlotPositionKind.Display && x.IsComplete));
            Check(display[2].Slots[32] is { Index: 32, Item: { ItemId: 11, IsHQ: true }, Quantity: 2, Excluded: false });
            Check(display[1].Slots[32]!.Excluded && display[0].Layout()[0]?.Item is null);
            Check(display.SelectMany(x => x.Locations).Sum(x => x.Quantity) == bags.SelectMany(x => x.Locations).Sum(x => x.Quantity));
            Check(bags[1].Slots[2].Index == 2);
        });
        test("Display permutation rejects partial duplicate and out-of-range native mappings", () =>
        {
            var bags = Enumerable.Range(0, 4).Select(page => new StorageContainer("current", 0, (uint)page, 35,
                DataQuality.Fresh, true, SlotPositionKind.Storage, Enumerable.Range(0, 35).Select(slot => new StorageSlot(slot, null, 0)))).ToArray();
            var order = Enumerable.Range(0, 140).Select(i => new InventorySlotAddress(i / 35, i % 35)).ToArray();
            Reject(() => InventoryDisplayOrder.Map(bags, order[..139]));
            var duplicate = order.ToArray();
            duplicate[139] = duplicate[0];
            Reject(() => InventoryDisplayOrder.Map(bags, duplicate));
            var invalid = order.ToArray();
            invalid[0] = new(4, 0);
            Reject(() => InventoryDisplayOrder.Map(bags, invalid));
            invalid[0] = new(0, 35);
            Reject(() => InventoryDisplayOrder.Map(bags, invalid));
            Reject(() => InventoryDisplayOrder.Map(bags[..3], order));
            var original = bags[0];
            foreach (var quality in new[] { DataQuality.Unknown, DataQuality.Unavailable })
            {
                bags[0] = new("current", 0, 0, 35, quality, true, SlotPositionKind.Storage, original.Slots);
                Reject(() => InventoryDisplayOrder.Map(bags, order));
            }
            bags[0] = new("current", 0, 0, 35, DataQuality.Stale, true, SlotPositionKind.Storage, original.Slots);
            Check(InventoryDisplayOrder.Map(bags, order).All(x => x.Quality == DataQuality.Stale));
            bags[0] = new("current", 0, 0, 35, DataQuality.Fresh, false, SlotPositionKind.Storage, []);
            Reject(() => InventoryDisplayOrder.Map(bags, order));
        });
        test("A sort-only display change relocates item without changing identity or quantity", () =>
        {
            var bags = Enumerable.Range(0, 4).Select(page => new StorageContainer("current", 0, (uint)page, 35,
                DataQuality.Fresh, true, SlotPositionKind.Storage, Enumerable.Range(0, 35).Select(slot =>
                    new StorageSlot(slot, page == 0 && slot == 0 ? new ItemKey(10) : null, page == 0 && slot == 0 ? 7 : 0)))).ToArray();
            var order = Enumerable.Range(0, 140).Select(i => new InventorySlotAddress(i / 35, i % 35)).ToArray();
            (order[0], order[139]) = (order[139], order[0]);
            var location = InventoryDisplayOrder.Map(bags, order).SelectMany(x => x.Locations).Single();
            Check(location.Container == 3 && location.Slot == 34 && location.Item == new ItemKey(10) && location.Quantity == 7);
        });
        test("Ordinary bursts have maximum delay and quiet fallback catches sort-only updates", () =>
        {
            var gate = new InventoryRefreshGate();
            var now = DateTimeOffset.UnixEpoch;
            gate.Take(now);
            for (var i = 1; i <= 6; i++)
            {
                gate.Signal(now.AddMilliseconds(i * 500));
                Check(!gate.Take(now.AddMilliseconds(i * 500)));
            }
            gate.Signal(now.AddMilliseconds(3500));
            Check(gate.Take(now.AddMilliseconds(3500)));
            Check(gate.Take(now.AddSeconds(6)) && !gate.Take(now.AddSeconds(6.1)) && gate.Take(now.AddSeconds(8)));
        });
        test("Explicit refresh and session reset do not inherit pending deadlines", () =>
        {
            var gate = new InventoryRefreshGate();
            var now = DateTimeOffset.UnixEpoch;
            gate.Take(now);
            gate.Signal(now);
            Check(gate.Take(now, true) && !gate.Pending);
            gate.Signal(now);
            gate.Reset();
            Check(!gate.Pending && gate.Take(now));
        });
        test("Production reads every thirty seconds despite continuous events and retains the final read", () =>
        {
            var gate = new InventoryRefreshGate();
            var now = DateTimeOffset.UnixEpoch;
            gate.Take(now);
            gate.Signal(now);
            gate.Take(now.AddSeconds(1));
            gate.SetActivity(now.AddSeconds(1), true);
            for (var i = 2; i <= 600; i++)
            {
                if (i % 3 == 0)
                    gate.Signal(now.AddSeconds(i));
                Check(gate.Take(now.AddSeconds(i)) == ((i - 1) % 30 == 0) && gate.Deferred);
            }
            Check(gate.Pending);
            gate.SetActivity(now.AddSeconds(601), false);
            Check(!gate.Take(now.AddSeconds(602.9)));
            Check(gate.Take(now.AddSeconds(603)) && !gate.Pending && !gate.Deferred);
            Check(!gate.Take(now.AddSeconds(603.5)) && gate.Take(now.AddSeconds(604)));
        });
        test("Craft completion schedules a fresh inventory read without an inventory event", () =>
        {
            var gate = new InventoryRefreshGate();
            var now = DateTimeOffset.UnixEpoch;
            gate.Take(now);
            gate.SetActivity(now.AddSeconds(1), true);
            Check(gate.Take(now.AddMinutes(1)) && gate.Deferred);
            gate.SetActivity(now.AddMinutes(1), false);
            Check(!gate.Take(now.AddMinutes(1).AddMilliseconds(1999)) && gate.Pending);
            Check(gate.Take(now.AddMinutes(1).AddSeconds(2)) && !gate.Pending && !gate.Deferred);
        });
        test("Inventory refresh keeps the exact active blockers and resumes after the final one clears", () =>
        {
            var gate = new InventoryRefreshGate();
            var now = DateTimeOffset.UnixEpoch;
            gate.Signal(now);
            gate.SetActivity(now, InventoryActivityBlock.Crafting | InventoryActivityBlock.PreparingToCraft);
            Check(gate.Activity == (InventoryActivityBlock.Crafting | InventoryActivityBlock.PreparingToCraft));
            Check(gate.Take(now.AddMinutes(1)) && gate.Deferred);

            gate.SetActivity(now.AddMinutes(1), InventoryActivityBlock.ExecutingCraftingAction);
            Check(gate.Activity == InventoryActivityBlock.ExecutingCraftingAction);
            Check(gate.Take(now.AddMinutes(2)) && gate.Deferred);

            var stopped = now.AddMinutes(2);
            gate.SetActivity(stopped, InventoryActivityBlock.None);
            Check(gate.Activity == InventoryActivityBlock.None && gate.ResumeAfter == stopped.AddSeconds(2));
            Check(!gate.Take(stopped.AddMilliseconds(1999)) && gate.Pending && gate.Deferred);
            Check(gate.Take(stopped.AddSeconds(2)) && !gate.Pending && !gate.Deferred);
        });
        test("Manual refresh passes once without ending production suppression or its final read", () =>
        {
            var gate = new InventoryRefreshGate();
            var now = DateTimeOffset.UnixEpoch;
            gate.SetActivity(now, true);
            gate.Signal(now);
            Check(gate.Take(now, true) && gate.Deferred && !gate.Pending);
            Check(gate.Take(now.AddMinutes(10)));
            gate.SetActivity(now.AddMinutes(10), false);
            Check(!gate.Take(now.AddMinutes(10).AddSeconds(1)));
            Check(gate.Take(now.AddMinutes(10).AddSeconds(2)) && !gate.Deferred);
        });
        test("Brief action gaps restart the settling period and reset drops old activity", () =>
        {
            var gate = new InventoryRefreshGate();
            var now = DateTimeOffset.UnixEpoch;
            gate.SetActivity(now, true);
            gate.SetActivity(now.AddSeconds(1), false);
            gate.SetActivity(now.AddSeconds(2), true);
            Check(gate.Take(now.AddSeconds(30)));
            gate.SetActivity(now.AddSeconds(31), false);
            Check(gate.Take(now.AddSeconds(31), true) && !gate.Take(now.AddSeconds(32)));
            Check(gate.Take(now.AddSeconds(33)));
            gate.SetActivity(now.AddSeconds(34), true);
            gate.Signal(now.AddSeconds(34));
            gate.Reset();
            Check(!gate.Deferred && !gate.Pending && gate.Take(now.AddSeconds(34)));
        });
    }
}
