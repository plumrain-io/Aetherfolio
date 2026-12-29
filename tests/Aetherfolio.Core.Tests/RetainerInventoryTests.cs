using System.Text.Json;
using System.Text.Json.Nodes;

using Aetherfolio.Core;

static class RetainerInventoryTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Retainer assertion failed.");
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
        throw new Exception("Expected rejection.");
    }
    internal static RetainerSnapshot Sample(ulong token = 55, DateTimeOffset? at = null, long quantity = 6, bool ordered = true, string? name = null)
    {
        var containers = Enumerable.Range(0, 8).Select(page => new StorageContainer("retainer", 0,
            page == 7 ? 12001u : (uint)(10000 + page), page == 7 ? 18 : 25, DataQuality.Stale, true, SlotPositionKind.Storage,
            Enumerable.Range(0, page == 7 ? 18 : 25).Select(slot => page == 6 && slot == 24
                ? new StorageSlot(slot, new ItemKey(10, true), quantity) : new StorageSlot(slot, null, 0)))).ToArray();
        return new(token, at ?? DateTimeOffset.UtcNow, containers, ordered
            ? Enumerable.Range(0, 175).Reverse().Select(i => new InventorySlotAddress(i / 25, i % 25)) : null, name);
    }
    public static void Register(Action<string, Action> test)
    {
        test("Confirmed inventory membership removes retired owners without losing remaining positions or allowing late resurrection", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var old = parts.OpenRetainers(1);
            old.Save([Sample(55, at), Sample(56, at)]);
            var current = parts.OpenRetainers(1);
            current.Save(new RetainerInventoryCacheState([], new(at.AddSeconds(2), [55, 57])));
            old.Save(new RetainerInventoryCacheState([Sample(56, at.AddSeconds(3))], new(at, [55, 56])));
            var read = current.Load();
            Check(read.Count == 1 && read[0].SameContents(Sample(55, at)) && read[0].PositionCapturedAt == at);
            current.Save([Sample(57, at.AddSeconds(4))]);
            Check(current.Load().Select(x => x.Token).SequenceEqual([55ul, 57ul]));
            current.Save(new RetainerInventoryCacheState([], new(at.AddSeconds(5), [])));
            old.Save([Sample(55, at.AddSeconds(6))]);
            Check(parts.OpenRetainers(1).Load().Count == 0);
        }));
        test("Inventory schema2 upgrades preserve quantity-only history and membership stays unknown until confirmed", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenRetainers(1);
            var at = DateTimeOffset.UtcNow.AddDays(-1);
            var sample = Sample(at: at).AsQuantityOnly(Sample(at: at).PositionHistory());
            store.Save([sample]);
            var document = JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            document["schema"] = 2;
            document.AsObject().Remove("membership");
            File.WriteAllText(store.FilePath, document.ToJsonString());
            var restored = store.LoadState()!;
            Check(store.RequiresUpgrade && restored.Membership is null);
            store.Save(restored);
            var read = parts.OpenRetainers(1).Load().Single();
            Check(read.SameContents(sample) && read.CapturedAt == at && read.HistoricalPositions?.CapturedAt == at);
        }));
        test("Retainer schema1 upgrade preserves all ten owners quantities positions names and original times", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainers(1);
            var at = DateTimeOffset.UtcNow.AddDays(-2);
            var samples = Enumerable.Range(0, 10).Select(i =>
            {
                var raw = Sample((ulong)(55 + i), at.AddSeconds(i), i + 1, i % 2 == 0, "测试" + i);
                return i % 3 != 0 ? raw : new RetainerSnapshot(raw.Token, raw.CapturedAt,
                [
                    new("retainer", 0, 12999, 175, DataQuality.Stale, true, SlotPositionKind.Unknown,
                        raw.Containers.Take(7).SelectMany(x => x.Slots).Select((x, slot) => x with { Index = slot })),
                    new("retainer", 0, 12001, 18, DataQuality.Stale, true, SlotPositionKind.Unknown, raw.Containers[^1].Slots)
                ], name: raw.Name);
            }).ToArray();
            store.Save(samples);
            var oldJson = AsSchema1(File.ReadAllText(store.FilePath));
            File.WriteAllText(store.FilePath, oldJson);
            var loaded = store.Load();
            Check(store.RequiresUpgrade && loaded.Count == 10 && File.ReadAllText(store.FilePath) == oldJson);
            foreach (var pair in samples.Zip(loaded))
                Check(pair.First.SameContents(pair.Second) && pair.First.CapturedAt == pair.Second.CapturedAt
                    && pair.Second.PositionCapturedAt == (pair.First.HasPositions ? pair.First.CapturedAt : null)
                    && pair.Second.HistoricalPositions is null);
            store.Save(loaded);
            Check(!store.RequiresUpgrade && JsonNode.Parse(File.ReadAllText(store.FilePath))!["schema"]!.GetValue<int>() == 3
                && File.ReadAllText(store.FilePath + ".bak") == oldJson);
            var reloaded = store.Load();
            Check(!store.RequiresUpgrade && reloaded.Count == 10
                && reloaded.Zip(loaded).All(x => x.First.SameContents(x.Second) && x.First.CapturedAt == x.Second.CapturedAt));
        }));
        test("Retainer schema1 backup recovery upgrades atomically without rotating corrupt primary into the backup", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainers(1);
            store.Save([Sample()]);
            var oldJson = AsSchema1(File.ReadAllText(store.FilePath));
            File.WriteAllText(store.FilePath + ".bak", oldJson);
            File.WriteAllText(store.FilePath, "{");
            var loaded = store.Load();
            Check(store.RequiresUpgrade && loaded.Count == 1);
            store.Save(loaded);
            Check(!store.RequiresUpgrade && File.ReadAllText(store.FilePath + ".bak") == oldJson);
            File.WriteAllText(store.FilePath, "{");
            Check(store.Load().Single().SameContents(loaded.Single()) && store.RequiresUpgrade);
        }));
        test("Retainer schema1 upgrade still rejects foreign scope duplicate identities invalid slots and duplicate fields", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainers(1);
            store.Save([Sample()]);
            var oldJson = AsSchema1(File.ReadAllText(store.FilePath));
            var foreign = JsonNode.Parse(oldJson)!;
            foreign["scope"] = "foreign";
            var duplicate = JsonNode.Parse(oldJson)!;
            duplicate["entries"]!.AsArray().Add(duplicate["entries"]![0]!.DeepClone());
            var invalidSlots = JsonNode.Parse(oldJson)!;
            invalidSlots["entries"]![0]!["containers"]![0]!["slots"]!.AsArray().RemoveAt(0);
            File.WriteAllText(store.FilePath, foreign.ToJsonString());
            Reject<InventoryCacheScopeMismatchException>(() => store.Load());
            Check(!store.RequiresUpgrade && store.LastLoadFailure is { Code: RetainerCacheFailureCode.ScopeMismatch, RequiresReset: false });
            foreach (var invalid in new[] { duplicate.ToJsonString(), invalidSlots.ToJsonString(),
                oldJson.Replace("\"schema\":1", "\"schema\":1,\"Schema\":1") })
            {
                File.WriteAllText(store.FilePath, invalid);
                Reject<InvalidDataException>(() => store.Load());
                Check(!store.RequiresUpgrade && File.ReadAllText(store.FilePath) == invalid);
            }
        }));
        test("Retainer quantity summary persists HQ and crystals without inventing physical pages or slots", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var raw = Sample(at: at);
            var summary = new RetainerSnapshot(55, at,
            [
                new("retainer", 0, 12999, 175, DataQuality.Stale, true, SlotPositionKind.Unknown,
                    raw.Containers.Take(7).SelectMany(x => x.Slots).Select((x, i) => x with { Index = i })),
                new("retainer", 0, 12001, 18, DataQuality.Stale, true, SlotPositionKind.Unknown, raw.Containers[^1].Slots)
            ]);
            Check(!summary.HasPositions && summary.Order is null && summary.SameQuantities(raw) && !summary.SameContents(raw));
            var parts = new CharacterDataPartition(root);
            parts.OpenRetainers(1).Save([summary]);
            var loaded = parts.OpenRetainers(1).Load().Single();
            Check(!loaded.HasPositions && loaded.Containers.Count == 2 && loaded.SameContents(summary)
                && loaded.Present(1).Single(x => x.Container == 12999).PositionKind == SlotPositionKind.Unknown);
            Reject<InvalidDataException>(() => new RetainerSnapshot(55, at, summary.Containers, raw.Order));
        }));
        test("Retainer direct quantity-only snapshot aggregates NQ and HQ without retaining unverified positions", () =>
        {
            var at = DateTimeOffset.UtcNow;
            var raw = Sample(at: at, name: "雇员");
            var containers = raw.Containers.Select(container => container.Container switch
            {
                10000 => new StorageContainer("retainer", 0, container.Container, container.Capacity,
                    container.Quality, true, container.PositionKind,
                    container.Slots.Select(slot => slot.Index switch
                    {
                        0 => new StorageSlot(slot.Index, new ItemKey(20), 3),
                        1 => new StorageSlot(slot.Index, new ItemKey(20, true), 5),
                        _ => slot
                    })),
                10001 => new StorageContainer("retainer", 0, container.Container, container.Capacity,
                    container.Quality, true, container.PositionKind,
                    container.Slots.Select(slot => slot.Index == 0
                        ? new StorageSlot(0, new ItemKey(20), 2) : slot)),
                _ => container
            });
            var direct = new RetainerSnapshot(raw.Token, raw.CapturedAt, containers, raw.Order, raw.Name);
            var summary = direct.AsQuantityOnly();
            var bag = summary.Containers.Single(x => x.Container == 12999);
            Check(!summary.HasPositions && summary.Order is null && summary.Name == "雇员"
                && summary.HistoricalPositions is null && summary.SameQuantities(direct));
            Check(bag.Locations.Single(x => x.Item == new ItemKey(20)).Quantity == 5
                && bag.Locations.Single(x => x.Item == new ItemKey(20, true)).Quantity == 5
                && summary.Containers.Single(x => x.Container == 12001).Slots.SequenceEqual(direct.Containers[^1].Slots));
        });
        test("Cached retainer positions overlay unique stack quantities and clear confirmed zero items", () =>
        {
            var at = DateTimeOffset.UtcNow;
            var cached = Sample(at: at, quantity: 6);
            var changed = Sample(at: at.AddSeconds(1), quantity: 9);
            Check(cached.TryOverlayQuantities(changed, out var overlaid));
            var oldLocation = cached.Present(1).SelectMany(x => x.Locations).Single();
            var newLocation = overlaid!.Present(1).SelectMany(x => x.Locations).Single();
            Check(newLocation is { Quantity: 9, PositionKind: SlotPositionKind.Display }
                && newLocation.Container == oldLocation.Container && newLocation.Slot == oldLocation.Slot
                && overlaid.PositionCapturedAt == cached.PositionCapturedAt && overlaid.CapturedAt == changed.CapturedAt);

            var removed = new RetainerSnapshot(cached.Token, at.AddSeconds(2),
                cached.Containers.Select(container => new StorageContainer(container.Source, container.Owner, container.Container,
                    container.Capacity, container.Quality, container.IsComplete, container.PositionKind,
                    container.Slots.Select(slot => slot.Item == new ItemKey(10, true)
                        ? new StorageSlot(slot.Index, null, 0)
                        : slot))),
                cached.Order);
            Check(cached.TryOverlayQuantities(removed, out var cleared)
                && cleared!.HasPositions && !cleared.Present(1).SelectMany(x => x.Locations).Any()
                && cleared.PositionCapturedAt == cached.PositionCapturedAt
                && cleared.Containers.Single(x => x.Container == 10006).Slots[24] is { Item: null, Quantity: 0 });
        });
        test("Cached retainer overlay rejects new items and ambiguous multi stack changes", () =>
        {
            var at = DateTimeOffset.UtcNow;
            var cached = Sample(at: at, quantity: 6);
            var added = new RetainerSnapshot(cached.Token, at.AddSeconds(1),
                cached.Containers.Select(container => new StorageContainer(container.Source, container.Owner, container.Container,
                    container.Capacity, container.Quality, container.IsComplete, container.PositionKind,
                    container.Slots.Select(slot => slot.Index == 0 && container.Container == 10000
                        ? new StorageSlot(slot.Index, new ItemKey(11), 1)
                        : slot))),
                cached.Order);
            Check(!cached.TryOverlayQuantities(added, out _));

            var splitContainers = cached.Containers.Select(container => new StorageContainer(container.Source, container.Owner,
                container.Container, container.Capacity, container.Quality, container.IsComplete, container.PositionKind,
                container.Container == 10006
                    ? container.Slots.Select(slot => slot.Index switch
                    {
                        24 => new StorageSlot(slot.Index, new ItemKey(10, true), 4),
                        23 => new StorageSlot(slot.Index, new ItemKey(10, true), 2),
                        _ => slot
                    })
                    : container.Slots)).ToArray();
            var split = new RetainerSnapshot(cached.Token, at.AddSeconds(1), splitContainers, cached.Order);
            Check(!cached.TryOverlayQuantities(split, out _));

            var multiContainers = cached.Containers.Select(container => new StorageContainer(container.Source, container.Owner,
                container.Container, container.Capacity, container.Quality, container.IsComplete, container.PositionKind,
                container.Container switch
                {
                    10006 => container.Slots.Select(slot => slot.Index switch
                    {
                        24 => new StorageSlot(slot.Index, new ItemKey(10, true), 4),
                        23 => new StorageSlot(slot.Index, new ItemKey(10, true), 2),
                        _ => slot
                    }),
                    10005 => container.Slots.Select(slot => slot.Index == 0
                        ? new StorageSlot(0, new ItemKey(20), 6)
                        : slot),
                    _ => container.Slots
                })).ToArray();
            var multiCached = new RetainerSnapshot(cached.Token, at, multiContainers, cached.Order);
            var changedTotals = multiCached.AsQuantityOnly();
            var changedSummary = new RetainerSnapshot(changedTotals.Token, at.AddSeconds(1),
                changedTotals.Containers.Select(container => new StorageContainer(container.Source, container.Owner,
                    container.Container, container.Capacity, container.Quality, container.IsComplete, container.PositionKind,
                    container.Slots.Select(slot => slot.Item == new ItemKey(20)
                        ? slot with
                        {
                            Quantity = 9
                        }
                        : slot))));
            Check(multiCached.TryOverlayQuantities(changedSummary, out var overlaidTotals)
                && overlaidTotals!.SameQuantities(changedSummary)
                && overlaidTotals.Present(1).SelectMany(x => x.Locations)
                    .Where(x => x.Item == new ItemKey(10, true)).Sum(x => x.Quantity) == 6
                && overlaidTotals.Present(1).SelectMany(x => x.Locations)
                    .Single(x => x.Item == new ItemKey(20)).Quantity == 9);
        });
        test("Retainer roster is immutable independent metadata and rejects ambiguous identities or invalid names", () =>
        {
            var at = DateTimeOffset.UtcNow;
            var entries = new[] { new RetainerRosterEntry(55, "测试"), new(56, null) };
            var roster = new RetainerRosterSnapshot(at, entries);
            entries[0] = new(57, "变更");
            Check(roster.Entries[0].Token == 55 && roster.Entries[1].Name is null);
            Reject<InvalidDataException>(() => new RetainerRosterSnapshot(at, [new(55, null), new(55, null)]));
            Reject<InvalidDataException>(() => new RetainerRosterSnapshot(at, [new(0, null)]));
            Reject<InvalidDataException>(() => new RetainerRosterSnapshot(at, [new(55, "坏\n名称")]));
            Reject<InvalidDataException>(() => new RetainerRosterSnapshot(default, []));
        });
        test("Retainer professions accept audited jobs and levels while unsupported observations remain unknown", () =>
        {
            foreach (var job in new byte[] { 1, 7, 16, 17, 18, 19, 35, 37, 42 })
                Check(RetainerProfession.FromObserved(job, 100) is { IsValid: true, Level: 100 });
            foreach (var job in new byte[] { 0, 8, 15, 36, 43, 255 })
                Check(RetainerProfession.FromObserved(job, 100) is null);
            Check(RetainerProfession.FromObserved(16, 0) is null && RetainerProfession.FromObserved(16, 101) is null);
            Reject<InvalidDataException>(() => new RetainerRosterSnapshot(DateTimeOffset.UtcNow, [new(55, null, new(8, 80))]));
            Reject<InvalidDataException>(() => new RetainerRosterSnapshot(DateTimeOffset.UtcNow, [new(55, null, new(16, 0))]));
        });
        test("Retainer profession metadata persists without inventory and missing optional evidence stays unknown", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenRetainerRoster(1);
            var at = DateTimeOffset.UtcNow;
            var oldWriter = parts.OpenRetainerRoster(1);
            store.Save(new(at, [new(55, "测试", new(16, 90)), new(56, null)]));
            var loaded = store.Load()!;
            Check(loaded.Entries[0].Profession is { ClassJobId: 16, Level: 90 } && loaded.Entries[1].Profession is null);
            Check(parts.OpenRetainers(1).Load().Count == 0 && parts.OpenRetainerRoster(2).Load() is null);
            store.Save(new(at.AddSeconds(2), [new(55, "测试", new(16, 91))]));
            oldWriter.Save(new(at.AddSeconds(1), [new(55, "旧数据", new(17, 50))]));
            Check(store.Load()!.Entries.Single().Profession is { ClassJobId: 16, Level: 91 });
            File.Delete(store.FilePath + ".bak");
            File.WriteAllText(store.FilePath, File.ReadAllText(store.FilePath).Replace("\"profession\":{\"classJobId\":16,\"level\":91}", "\"profession\":null"));
            Check(store.Load()!.Entries.Single().Profession is null);
        }));
        test("Retainer roster cache reloads per character and late writers cannot resurrect removed entries", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var old = parts.OpenRetainerRoster(1);
            var latest = parts.OpenRetainerRoster(1);
            var at = DateTimeOffset.UtcNow;
            old.Save(new(at, [new(55, null), new(56, "旧")]));
            latest.Save(new(at.AddSeconds(5), [new(56, "新"), new(57, "新增")]));
            old.Save(new(at.AddSeconds(1), [new(55, "过期")]));
            var loaded = latest.Load()!;
            Check(loaded.CapturedAt == at.AddSeconds(5) && loaded.Entries.Select(x => x.Token).SequenceEqual([56ul, 57ul])
                && loaded.Entries[0].Name == "新" && parts.OpenRetainerRoster(2).Load() is null && parts.OpenRetainers(1).Load().Count == 0);
        }));
        test("Retainer roster future schemas in main or backup reject load and save without overwriting", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainerRoster(1);
            var at = DateTimeOffset.UtcNow;
            store.Save(new(at, [new(55, "测试")]));
            var original = File.ReadAllText(store.FilePath);
            var future = original.Replace("\"schema\":1", "\"schema\":2");
            File.WriteAllText(store.FilePath + ".bak", future);
            Reject<UnsupportedSchemaVersionException>(() => store.Load());
            Reject<UnsupportedSchemaVersionException>(() => store.Save(new(at.AddSeconds(1), [])));
            Check(File.ReadAllText(store.FilePath) == original && File.ReadAllText(store.FilePath + ".bak") == future);
            File.Delete(store.FilePath + ".bak");
            File.WriteAllText(store.FilePath, future);
            Reject<UnsupportedSchemaVersionException>(() => store.Load());
            Reject<UnsupportedSchemaVersionException>(() => store.Save(new(at.AddSeconds(1), [])));
            Check(File.ReadAllText(store.FilePath) == future);
        }));
        test("Retainer roster recovers backup and rejects duplicate fields missing metadata and wrong scope", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenRetainerRoster(1);
            var at = DateTimeOffset.UtcNow;
            store.Save(new(at, [new(55, "测试")]));
            var original = File.ReadAllText(store.FilePath);
            store.Save(new(at.AddSeconds(1), [new(55, "新")]));
            File.WriteAllText(store.FilePath, "{");
            Check(store.Load()!.CapturedAt == at);
            store.Save(new(at.AddSeconds(2), [new(55, "最新")]));
            Check(store.Load()!.Entries[0].Name == "最新");
            File.Delete(store.FilePath + ".bak");
            File.WriteAllText(store.FilePath, original.Replace("\"schema\":1", "\"schema\":1,\"schema\":1"));
            Reject<InvalidDataException>(() => store.Load());
            File.WriteAllText(store.FilePath, "{}");
            Reject<InvalidDataException>(() => store.Load());
            var second = parts.OpenRetainerRoster(2);
            Directory.CreateDirectory(Path.GetDirectoryName(second.FilePath)!);
            File.WriteAllText(second.FilePath, original);
            Reject<InventoryCacheScopeMismatchException>(() => second.Load());
        }));
        test("Retainer names persist per character and renamed owners stay attached to their token", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenRetainers(1);
            var at = DateTimeOffset.UtcNow;
            store.Save([Sample(55, at, name: "测试雇员甲"), Sample(56, at, name: "测试雇员乙")]);
            Check(store.Load().Select(x => x.Name).SequenceEqual(["测试雇员甲", "测试雇员乙"]));
            store.Save([Sample(55, at.AddSeconds(2), name: "新名称")]);
            store.Save([Sample(55, at.AddSeconds(1), name: "过期名称")]);
            var loaded = store.Load();
            Check(loaded.Count == 2 && loaded.Single(x => x.Token == 55).Name == "新名称"
                && loaded.Single(x => x.Token == 56).Name == "测试雇员乙" && parts.OpenRetainers(2).Load().Count == 0);
            Check(!Sample(55, at, name: "新名称").SameContents(Sample(55, at, name: "旧名称")));
        }));
        test("Retainer missing names remain unknown without discarding valid history and invalid names fail closed", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainers(1);
            store.Save([Sample(name: "测试")]);
            var json = File.ReadAllText(store.FilePath);
            using var document = System.Text.Json.JsonDocument.Parse(json);
            var nameProperty = document.RootElement.GetProperty("entries")[0].GetProperty("name").GetRawText();
            File.WriteAllText(store.FilePath, json.Replace(",\"name\":" + nameProperty, ""));
            Check(store.Load().Single().Name is null);
            Reject<InvalidDataException>(() => Sample(name: "坏\n名字"));
            Reject<InvalidDataException>(() => Sample(name: new string('a', 33)));
            Reject<InvalidDataException>(() => Sample(name: " "));
        }));
        test("Retainer late writer preserves newer snapshots and other already persisted owners", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var old = parts.OpenRetainers(1);
            var latest = parts.OpenRetainers(1);
            var at = DateTimeOffset.UtcNow;
            latest.Save([Sample(55, at.AddSeconds(5), 9), Sample(56, at.AddSeconds(5), 12)]);
            old.Save([Sample(55, at, 6)]);
            var loaded = latest.Load();
            Check(loaded.Count == 2 && loaded[0].CapturedAt == at.AddSeconds(5) && loaded[0].Containers[6].Slots[24].Quantity == 9);
        }));
        test("Retainer raw seven pages map to five display pages without losing HQ or empty cells", () =>
        {
            var source = Sample();
            var display = source.Present(3);
            Check(display.Count == 6 && display.Take(5).All(x => x.Capacity == 35 && x.PositionKind == SlotPositionKind.Display));
            var first = display[0].Slots[0];
            Check(first.Index == 0 && first.Item == new ItemKey(10, true) && first.Quantity == 6);
            Check(display.All(x => x.Source == "retainer" && x.Owner == 3 && x.Quality == DataQuality.Stale));
            Check(display.Sum(x => x.Locations.Count()) == 1 && display.Sum(x => x.Slots.Count) == 193);
        });
        test("Retainer missing order preserves quantities and raw positions without drawing invented slots", () =>
        {
            var display = Sample(ordered: false).Present(1);
            Check(display.Count == 8 && display.Take(7).All(x => x.PositionKind == SlotPositionKind.Storage));
            Check(display.SelectMany(x => x.Locations).Single().Slot == 24);
            Check(ItemHoldings.Read(new(10, true), new("test", "current", DataQuality.Unknown), display).RetainersKnownQuantity == 6);
        });
        test("Retainer capture gate waits through identity and content changes and resets", () =>
        {
            var gate = new RetainerCaptureGate();
            var at = DateTimeOffset.UtcNow;
            Check(!gate.Accept(Sample(at: at)) && !gate.Accept(Sample(at: at.AddSeconds(1))));
            Check(gate.Accept(Sample(at: at.AddSeconds(2))));
            Check(!gate.Accept(Sample(56, at.AddSeconds(3))));
            Check(!gate.Accept(Sample(56, at.AddSeconds(5), quantity: 7)));
            Check(gate.Accept(Sample(56, at.AddSeconds(7), quantity: 7)));
            gate.Reset();
            Check(!gate.Accept(Sample(56, at.AddSeconds(20), quantity: 7)));
        });
        test("Retainer snapshots reject incomplete pages duplicate identities and invalid orders", () =>
        {
            var sample = Sample();
            Reject<InvalidDataException>(() => new RetainerSnapshot(55, DateTimeOffset.UtcNow, sample.Containers.Take(7)));
            Reject<InvalidDataException>(() => new RetainerSnapshot(0, DateTimeOffset.UtcNow, sample.Containers));
            Reject<InvalidDataException>(() => new RetainerSnapshot(55, DateTimeOffset.UtcNow, sample.Containers,
                Enumerable.Repeat(new InventorySlotAddress(0, 0), 175)));
            WithDirectory(root => Reject<InvalidDataException>(() => new CharacterDataPartition(root).OpenRetainers(1).Save([sample, sample])));
        });
        test("Retainer cache survives reload in current character HMAC scope and never opens other characters", () => WithDirectory(root =>
        {
            var partitions = new CharacterDataPartition(root);
            var first = partitions.OpenRetainers(1);
            var second = partitions.OpenRetainers(2);
            var sample = Sample();
            first.Save([sample]);
            var loaded = partitions.OpenRetainers(1).Load().Single();
            Check(loaded.Token == sample.Token && loaded.CapturedAt == sample.CapturedAt && loaded.SameContents(sample));
            Check(second.Load().Count == 0 && !File.Exists(second.FilePath));
            Directory.CreateDirectory(Path.GetDirectoryName(second.FilePath)!);
            File.Copy(first.FilePath, second.FilePath);
            Reject<InventoryCacheScopeMismatchException>(() => second.Load());
            Reject<InvalidOperationException>(() => partitions.OpenRetainers(0));
        }));
        test("Retainer cache atomically replaces owner snapshots and recovers malformed primary from backup", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainers(1);
            store.Save([Sample(quantity: 6)]);
            store.Save([Sample(quantity: 9)]);
            Check(store.Load().Single().Containers[6].Slots[24].Quantity == 9);
            File.WriteAllText(store.FilePath, "{");
            Check(store.Load().Single().Containers[6].Slots[24].Quantity == 6);
            store.Save([Sample(quantity: 12)]);
            Check(store.Load().Single().Containers[6].Slots[24].Quantity == 12);
            File.WriteAllText(store.FilePath, "{");
            Check(store.Load().Single().Containers[6].Slots[24].Quantity == 6);
        }));
        test("Retainer cache load reports recovery and classifies corruption without treating it as empty", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainers(1);
            var at = DateTimeOffset.UtcNow;
            store.Save([Sample(at: at)]);
            store.Save([Sample(at: at.AddSeconds(1), quantity: 7)]);
            var valid = File.ReadAllText(store.FilePath);
            File.WriteAllText(store.FilePath, "{");
            Check(store.Load().Count == 1 && store.RecoveredOnLoad && store.LastLoadFailure is null);

            File.Delete(store.FilePath + ".bak");
            File.WriteAllText(store.FilePath, "{");
            Reject<JsonException>(() => store.Load());
            Check(store.LastLoadFailure?.Code == RetainerCacheFailureCode.InvalidJson && !store.RecoveredOnLoad);
            Check(store.LastLoadFailure is { RequiresReset: true });

            var scope = JsonNode.Parse(valid)!;
            scope["scope"] = "foreign";
            File.WriteAllText(store.FilePath, scope.ToJsonString());
            Reject<InventoryCacheScopeMismatchException>(() => store.Load());
            Check(store.LastLoadFailure?.Code == RetainerCacheFailureCode.ScopeMismatch);
            Check(store.LastLoadFailure is { RequiresReset: false });

            File.WriteAllText(store.FilePath, "{\"schema\":4}");
            Reject<UnsupportedSchemaVersionException>(() => store.Load());
            Check(store.LastLoadFailure?.Code == RetainerCacheFailureCode.FutureSchema);
            Check(store.LastLoadFailure is { RequiresReset: false });

            var position = JsonNode.Parse(valid)!;
            var order = position["entries"]![0]!["order"]!.AsArray();
            order[1] = order[0]!.DeepClone();
            File.WriteAllText(store.FilePath, position.ToJsonString());
            Reject<InvalidDataException>(() => store.Load());
            Check(store.LastLoadFailure?.Code == RetainerCacheFailureCode.Position);
        }));
        test("Retainer future schema in any case or backup is never overwritten", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainers(1);
            store.Save([Sample()]);
            var original = File.ReadAllText(store.FilePath);
            foreach (var future in new[] { "{\"schema\":4}", "{\"Schema\":4}", "{\"schema\":3,\"Schema\":4}" })
            {
                File.WriteAllText(store.FilePath, future);
                Reject<UnsupportedSchemaVersionException>(() => store.Load());
                Reject<UnsupportedSchemaVersionException>(() => store.Save([Sample()]));
                Check(File.ReadAllText(store.FilePath) == future);
            }
            File.WriteAllText(store.FilePath, original);
            File.WriteAllText(store.FilePath + ".bak", "{\"schema\":4}");
            Reject<UnsupportedSchemaVersionException>(() => store.Load());
            Reject<UnsupportedSchemaVersionException>(() => store.Save([Sample()]));
            Check(File.ReadAllText(store.FilePath) == original);
        }));
        test("Retainer duplicate and missing cache fields fail closed", () => WithDirectory(root =>
        {
            var store = new CharacterDataPartition(root).OpenRetainers(1);
            store.Save([Sample()]);
            var original = File.ReadAllText(store.FilePath);
            File.WriteAllText(store.FilePath, original.Replace("\"schema\":3", "\"schema\":3,\"schema\":3"));
            Reject<InvalidDataException>(() => store.Load());
            File.WriteAllText(store.FilePath, "{}");
            Reject<InvalidDataException>(() => store.Load());
        }));
    }
    private static string AsSchema1(string json)
    {
        var document = JsonNode.Parse(json)!;
        document["schema"] = 1;
        foreach (var entry in document["entries"]!.AsArray())
        {
            entry!.AsObject().Remove("positionCapturedAt");
            entry.AsObject().Remove("history");
        }
        return document.ToJsonString();
    }
    private static void WithDirectory(Action<string> body)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-retainer-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            body(root);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
}
