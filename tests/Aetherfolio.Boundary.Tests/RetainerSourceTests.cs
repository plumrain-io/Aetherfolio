using System.Collections.Concurrent;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Infrastructure
{
    // 只替换日志出口；采集接收、角色切换、磁盘队列使用产品源码。
    public sealed class DiagnosticTrace
    {
        public readonly ConcurrentQueue<string> Events = new();
        public readonly ConcurrentQueue<string> Details = new();
        public Action<string>? OnEvent;
        public void Event(string operation, string details = "")
        {
            Events.Enqueue(operation);
            Details.Enqueue(details);
            OnEvent?.Invoke(operation);
        }
        public void Fault(string operation, Exception ex) => Events.Enqueue(operation);
        public void Fault(string operation, Exception ex, string details)
        {
            Events.Enqueue(operation);
            Details.Enqueue(details);
        }
    }
}

static class RetainerSourceTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Retainer source assertion failed.");
    }
    private static RetainerSnapshot Sample(DateTimeOffset at, ulong token, long quantity, string? name = null)
        => new(token, at, Enumerable.Range(0, 8).Select(page => new StorageContainer("retainer", 0,
            page == 7 ? 12001u : (uint)(10000 + page), page == 7 ? 18 : 25, DataQuality.Stale, true, SlotPositionKind.Storage,
            Enumerable.Range(0, page == 7 ? 18 : 25).Select(slot => quantity > 0 && page == 0 && slot == 0
                ? new StorageSlot(slot, new ItemKey(10), quantity) : new StorageSlot(slot, null, 0)))), name: name);
    private static RetainerObservation Context(DateTimeOffset at, ulong token = 55, uint visit = 1,
        params RetainerRosterEntry[] entries) => new(new(at, entries.Length == 0 ? [new(token, null)] : entries), token, visit, token == 0);
    private static RetainerInventorySource Source(DiagnosticTrace trace, CharacterDataPartition parts,
        Func<DateTimeOffset, RetainerSnapshot?> capture, Func<DateTimeOffset, RetainerObservation?> observe,
        Func<DateTimeOffset, RetainerSnapshot?>? finder = null)
        => new(trace, parts, capture, observe, (at, owners) =>
        {
            var sample = (finder ?? capture)(at);
            return sample is null || !owners.Any(x => x.Token == sample.Token) ? [] : [Summary(sample)];
        });
    private static RetainerSnapshot Summary(RetainerSnapshot sample) => new(sample.Token, sample.CapturedAt,
    [
        new("retainer", 0, 12999, 175, DataQuality.Stale, true, SlotPositionKind.Unknown,
            sample.Containers.Take(7).SelectMany(x => x.Slots).Select((x, i) => x with { Index = i })),
        new("retainer", 0, 12001, 18, DataQuality.Stale, true, SlotPositionKind.Unknown, sample.Containers[^1].Slots)
    ], name: sample.Name);
    public static void Register(Action<string, Action> test)
    {
        test("Finder publishes valid peers once, backs off when stable and wakes on signal and force", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var trace = new DiagnosticTrace();
            int calls = 0;
            using var source = new RetainerInventorySource(trace, new(root), _ => null,
                t => new(new(t, [new(55, null), new(56, null)]), 0, 0, false), (t, _) =>
                {
                    calls++;
                    var valid = new[] { Summary(Sample(t, 55, 3)), Summary(Sample(t, 56, 5)) };
                    return calls <= 2 ? [.. valid, Summary(Sample(t, 57, 9))] : valid;
                });
            source.SwitchScope(1);
            for (int i = 0; i <= 7; ++i)
                source.Refresh(at.AddSeconds(2 * i));
            Check(source.CachedOwners == 2 && source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 8);
            Check(trace.Events.Count(x => x == "inventory.retainer.finderPublished") == 1);
            Check(calls < 8 && calls >= 6);
            var before = calls;
            source.MarkPending(at.AddSeconds(14));
            source.Refresh(at.AddMilliseconds(14300));
            source.Refresh(at.AddMilliseconds(14400), true);
            Check(calls == before + 2);
        }));
        test("Same quantity split merge and sort revoke contradicted cached positions then publish complete replacement", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var mode = 0;
            RetainerSnapshot Current(DateTimeOffset time)
            {
                var sample = Sample(time, 55, 6);
                return new(55, time, sample.Containers.Select(c => new StorageContainer(c.Source, c.Owner, c.Container,
                    c.Capacity, c.Quality, c.IsComplete, c.PositionKind, c.Slots.Select(s =>
                        c.Container != 10000 ? s : mode switch
                        {
                            1 when s.Index is 0 or 1 => new StorageSlot(s.Index, new ItemKey(10), 3),
                            2 when s.Index == 0 => new StorageSlot(0, null, 0),
                            2 when s.Index == 5 => new StorageSlot(5, new ItemKey(10), 6),
                            _ => s
                        }))), Enumerable.Range(0, 175)
                            .Select(index => mode == 3 ? 174 - index : index)
                            .Select(index => new InventorySlotAddress(index / 25, index % 25)));
            }
            parts.OpenRetainers(1).Save([Current(at.AddHours(-1))]);
            using var source = Source(new(), parts, Current, time => Context(time));
            source.SwitchScope(1);
            foreach (var next in new[] { 1, 0, 3, 2 })
            {
                mode = next;
                at = at.AddSeconds(5);
                source.Refresh(at, force: true);
                Check(source.Containers.Any(c => c.PositionKind == SlotPositionKind.Unknown));
                var unknown = InventoryCapacity.Calculate(source.Containers, [source.Owners.Single().Alias])
                    .Single(x => x.Storage.Source == "retainer");
                Check(unknown.Unknown == 175 && unknown.Empty == 0);
                source.Refresh(at.AddMilliseconds(300), force: true);
                source.Refresh(at.AddSeconds(2.1), force: true);
                var capacity = InventoryCapacity.Calculate(source.Containers, [source.Owners.Single().Alias])
                    .Single(x => x.Storage.Source == "retainer");
                Check(capacity.Unknown == 0 && capacity.Occupied == (mode == 1 ? 2 : 1)
                    && capacity.Empty == 175 - capacity.Occupied);
                Check(source.Containers.SelectMany(c => c.Locations).Sum(x => x.Quantity) == 6);
                if (mode == 2)
                    Check(source.Containers.SelectMany(c => c.Locations).Single().Slot == 5);
                if (mode == 3)
                    Check(source.Containers.SelectMany(c => c.Locations).Single() is { Container: 10004, Slot: 34 });
            }
        }));
        test("Game search quantities replace history but unobserved zero requires a visit", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            parts.OpenRetainers(1).Save([Sample(at.AddDays(-1), 55, 9)]);
            var quantity = 6L;
            using var source = Source(new(), parts, _ => null, _ => null, time => Sample(time, 55, quantity));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddSeconds(2));
            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);
            quantity = 0;
            source.Refresh(at.AddSeconds(4));
            source.Refresh(at.AddSeconds(6));
            Check(source.EmptyRechecks == 1 && source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);
        }));
        test("Inventory events and explicit refresh advance game search sampling outside the bell", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            parts.OpenRetainers(1).Save([Sample(at.AddDays(-1), 55, 9)]);
            var reads = 0;
            using var source = Source(new(), parts, _ => null, _ => null, time =>
            {
                reads++;
                return Sample(time, 55, 6);
            });
            source.SwitchScope(1);
            source.Refresh(at);
            source.MarkPending(at.AddMilliseconds(10));
            source.MarkPending(at.AddMilliseconds(20));
            source.Refresh(at.AddMilliseconds(260));
            Check(reads == 2 && source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);
            source.Refresh(at.AddMilliseconds(270), force: true);
            Check(reads == 3);
        }));
        test("Confirmed withdrawal recapture waits for stable matching raw slots and does not depend on lagging Finder", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var quantity = 6L;
            RetainerSnapshot Capture(DateTimeOffset time) => MappedSample(time, 55, quantity);
            using var source = Source(new(), new(root), Capture, time => Context(time), time => Sample(time, 55, 6));
            source.SwitchScope(1);
            Check(!source.RequestWithdrawalRecapture(Capture(at)));
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(250));
            source.Refresh(at.AddSeconds(3));
            Check(source.PositionReceipt is { Mapped: true });
            var revision = source.PositionReceipt!.Revision;
            quantity = 5;
            Check(source.RequestWithdrawalRecapture(Capture(at.AddSeconds(4))));
            source.Refresh(at.AddSeconds(4));
            source.Refresh(at.AddSeconds(5));
            Check(source.PositionReceipt is null);
            source.Refresh(at.AddSeconds(6));
            Check(source.PositionReceipt is { Mapped: true } receipt && receipt.Revision > revision);
            Check(source.Snapshot(55)!.Containers.SelectMany(c => c.Locations).Sum(s => s.Quantity) == 5);
            Check(SpinWait.SpinUntil(() => !source.CacheWritePending, TimeSpan.FromSeconds(3)));
        }));
        test("Confirmed recapture rejects unrelated changes and cannot be used across cancellation or another owner", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var quantity = 6L;
            RetainerSnapshot Capture(DateTimeOffset time) => MappedSample(time, 55, quantity);
            using var source = Source(new(), new(root), Capture, time => Context(time), time => Sample(time, 55, 6));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(250));
            source.Refresh(at.AddSeconds(3));
            Check(!source.RequestWithdrawalRecapture(MappedSample(at.AddSeconds(4), 56, 5)));
            Check(!source.RequestWithdrawalRecapture(MappedSample(at, 55, 5)));
            Check(source.RequestWithdrawalRecapture(MappedSample(at.AddSeconds(4), 55, 5)));
            quantity = 4;
            source.Refresh(at.AddSeconds(4));
            source.Refresh(at.AddSeconds(7));
            Check(source.PositionReceipt is null);
            source.CancelFullRefreshVisit();
            quantity = 5;
            source.Refresh(at.AddSeconds(8));
            source.Refresh(at.AddSeconds(11));
            Check(source.PositionReceipt is null);
            Check(!source.RequestWithdrawalRecapture(Capture(at.AddSeconds(12))));
        }));
        test("Temporary observation loss revokes a confirmed withdrawal recapture allowance", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var quantity = 6L;
            var observed = true;
            RetainerSnapshot Capture(DateTimeOffset time) => MappedSample(time, 55, quantity);
            using var source = Source(new(), new(root), Capture, time => observed ? Context(time) : null,
                time => Sample(time, 55, 6));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(250));
            source.Refresh(at.AddSeconds(3));
            quantity = 5;
            Check(source.RequestWithdrawalRecapture(Capture(at.AddSeconds(4))));
            observed = false;
            source.Refresh(at.AddSeconds(4));
            observed = true;
            source.Refresh(at.AddSeconds(5));
            source.Refresh(at.AddSeconds(8));
            Check(source.PositionReceipt is null);
        }));
        test("Explicit retainer refresh requires a new stable mapped receipt and saves unchanged contents with a new observation time", () => WithDirectory(root =>
        {
            var trace = new DiagnosticTrace();
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            RetainerSnapshot Capture(DateTimeOffset time)
            {
                var raw = Sample(time, 55, 6);
                return new(raw.Token, time, raw.Containers,
                    Enumerable.Range(0, 175).Select(x => new InventorySlotAddress(x / 25, x % 25)));
            }
            using var source = Source(trace, parts, Capture, time => Context(time));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            source.Refresh(at.AddMilliseconds(250));
            source.Refresh(at.AddSeconds(3));
            Check(source.PositionReceipt is { Mapped: true });
            var oldRevision = source.PositionReceipt!.Revision;
            var previousTime = source.Snapshot(55)!.CapturedAt;
            source.RequestFullRefreshVisit(55);
            Check(source.PositionReceipt is null);
            source.Refresh(at.AddSeconds(4));
            source.Refresh(at.AddMilliseconds(4250));
            Check(source.PositionReceipt is null);
            source.Refresh(at.AddSeconds(7));
            Check(source.PositionReceipt is { Mapped: true } receipt && receipt.Revision > oldRevision
                && receipt.At >= at.AddSeconds(7) && source.Snapshot(55)!.CapturedAt > previousTime);
            source.FlushFullRefresh();
            Check(SpinWait.SpinUntil(() => !source.CacheWritePending, TimeSpan.FromSeconds(3)));
            Check(parts.OpenRetainers(1).Load().Single().CapturedAt > previousTime);
            source.CancelFullRefreshVisit();
            Check(source.PositionReceipt is null);
            source.RequestFullRefreshVisit(55);
            source.SwitchScope(2);
            Check(source.PositionReceipt is null && source.Snapshot(55) is null);
        }));
        test("Published retainer containers and display ordering follow roster changes without changing aliases", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var order = new RetainerRosterEntry[] { new(55, "A"), new(56, "B") };
            var parts = new CharacterDataPartition(root);
            parts.OpenRetainerRoster(1).Save(new(at.AddDays(-1), order));
            parts.OpenRetainers(1).Save([Sample(at.AddDays(-1), 55, 3), Sample(at.AddDays(-1), 56, 4)]);
            using var source = new RetainerInventorySource(new(), parts, _ => null,
                time => new(new(time, order), 0, 0, true), (_, _) => []);
            source.SwitchScope(1);
            var oldOrder = source.DisplayOrder;
            var aliasA = source.Owners[0].Alias;
            var aliasB = source.Owners[1].Alias;
            order = [new(56, "B"), new(55, "A")];
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(1));
            Check(source.Containers.Select(x => x.Owner).Distinct().SequenceEqual([aliasB, aliasA]));
            Check(source.DisplayOrder.RetainerRank(aliasB) == 0 && oldOrder.RetainerRank(aliasA) == 0);
            source.SwitchScope(0);
            Check(source.DisplayOrder.RetainerRank(aliasB) == int.MaxValue);
        }));
        test("A game roster reorder updates tooltip rows without relinking inventory and persists across reload", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            RetainerRosterEntry[] order = [new(55, "A"), new(56, "B"), new(57, "C")];
            parts.OpenRetainerRoster(1).Save(new(at.AddDays(-1), order));
            parts.OpenRetainers(1).Save([
                Sample(at.AddDays(-1), 55, 3), Sample(at.AddDays(-1), 56, 4), Sample(at.AddDays(-1), 57, 5)
            ]);
            var trace = new DiagnosticTrace();
            var saved = new ConcurrentQueue<RetainerRosterSnapshot>();
            trace.OnEvent = operation =>
            {
                if (operation == "inventory.retainer.roster.saved")
                    saved.Enqueue(parts.OpenRetainerRoster(1).Load()!);
            };
            using var source = Source(trace, parts, _ => null, time => Context(time, 0, 0, order));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            var previousOwners = source.Owners;
            var aliases = previousOwners.ToDictionary(x => x.Name!, x => x.Alias);
            var oldIndex = new ItemTooltipHoldingsIndex(source.Containers, previousOwners.Select(x => x.Alias).ToArray());
            var unknown = new InventorySnapshot("test", "test", DataQuality.Unknown);
            Check(oldIndex.Read(10, unknown).Select(x => x.Nq).SequenceEqual(new long?[] { 3, 4, 5 }));

            order = [order[2], order[0], order[1]];
            source.Refresh(at.AddMilliseconds(200));
            Check(ReferenceEquals(source.Owners, previousOwners));
            source.Refresh(at.AddMilliseconds(300));
            Check(!ReferenceEquals(source.Owners, previousOwners));
            Check(source.Owners.Select(x => x.Alias).SequenceEqual([aliases["C"], aliases["A"], aliases["B"]]));
            var index = new ItemTooltipHoldingsIndex(source.Containers, source.Owners.Select(x => x.Alias).ToArray());
            var rows = index.Read(10, unknown);
            Check(rows.Select(x => x.Nq).SequenceEqual(new long?[] { 5, 3, 4 }));
            Check(oldIndex.Read(10, unknown).Select(x => x.Nq).SequenceEqual(new long?[] { 3, 4, 5 }));
            Check(source.CachedOwners == 3 && rows.Sum(x => x.Nq) == 12);

            source.Tick(at.AddSeconds(3));
            Check(SpinWait.SpinUntil(() => saved.Any(x => x.Entries.Select(y => y.Token)
                .SequenceEqual([57ul, 55ul, 56ul])), TimeSpan.FromSeconds(3)));
            source.SwitchScope(2);
            Check(source.Owners.Count == 0);
            source.SwitchScope(1);
            Check(source.Owners.Select(x => x.Name).SequenceEqual(["C", "A", "B"]));
            Check(source.CachedOwners == 3);
        }));
        test("Confirmed roster shrink persists inventory pruning even when no replacement inventory is read", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var old = parts.OpenRetainers(1);
            old.Save([Sample(at.AddDays(-1), 55, 3), Sample(at.AddDays(-1), 56, 4)]);
            var trace = new DiagnosticTrace();
            using var source = Source(trace, parts, _ => null, time => Context(time));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            source.Tick(at.AddSeconds(3));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.cache.saved"), TimeSpan.FromSeconds(3)));
            old.Save([Sample(at.AddSeconds(4), 56, 9)]);
            source.SwitchScope(2);
            source.SwitchScope(1);
            Check(source.CachedOwners == 1 && parts.OpenRetainers(1).Load().Single().Token == 55);
        }));
        test("Own retainer source restores schema1 immediately and upgrades it in the background without a new visit", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenRetainers(1);
            var at = DateTimeOffset.UtcNow.AddDays(-1);
            var sample = Sample(at, 55, 6, "测试雇员");
            store.Save([sample]);
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            json["schema"] = 1;
            json["entries"]![0]!.AsObject().Remove("positionCapturedAt");
            json["entries"]![0]!.AsObject().Remove("history");
            File.WriteAllText(store.FilePath, json.ToJsonString());
            var trace = new DiagnosticTrace();
            using var source = Source(trace, parts, _ => null, _ => null);
            source.SwitchScope(1);
            Check(source.CacheWritable && source.CachedOwners == 1 && source.CapturedAt == at
                && source.Owners.Single().PositionCapturedAt == at && !trace.Events.Contains("inventory.retainer.cacheLoad")
                && trace.Events.Contains("inventory.retainer.cacheUpgradeQueued"));
            source.Tick(DateTimeOffset.UtcNow.AddSeconds(3));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.cache.saved"), TimeSpan.FromSeconds(3)));
            var restored = parts.OpenRetainers(1);
            Check(restored.Load().Single().SameContents(sample) && !restored.RequiresUpgrade
                && File.Exists(store.FilePath + ".bak"));
            source.SwitchScope(2);
            Check(source.CacheWritable && source.CachedOwners == 0 && source.Containers.Count == 0);
        }));
        test("Own roster source publishes stable profession changes persists them and isolates character scopes", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var trace = new DiagnosticTrace();
            var parts = new CharacterDataPartition(root);
            var persisted = new ConcurrentQueue<RetainerRosterSnapshot>();
            // 在写入完成回调中核验磁盘，不用忙轮询打开文件干扰Windows原子替换。
            trace.OnEvent = operation =>
            {
                if (operation == "inventory.retainer.roster.saved")
                    persisted.Enqueue(parts.OpenRetainerRoster(1).Load()!);
            };
            RetainerProfession? profession = new(16, 90);
            using var source = Source(trace, parts, _ => null,
                time => Context(time, 0, 0, new RetainerRosterEntry(55, "测试", profession)));
            source.SwitchScope(1);
            source.Refresh(at);
            Check(source.Owners.Count == 0);
            source.Refresh(at.AddMilliseconds(100));
            var alias = source.Owners.Single().Alias;
            Check(source.Owners.Single().Profession is { ClassJobId: 16, Level: 90 }
                && source.Owners.Single().InventoryCapturedAt is null && source.Containers.Count == 0);
            profession = new(16, 91);
            source.Refresh(at.AddMilliseconds(200));
            Check(source.Owners.Single().Profession?.Level == 90);
            source.Refresh(at.AddMilliseconds(300));
            Check(source.Owners.Single().Alias == alias && source.Owners.Single().Profession?.Level == 91);
            source.Tick(at.AddSeconds(3));
            Check(SpinWait.SpinUntil(() => persisted.Any(x => x.Entries.Single().Profession?.Level == 91), TimeSpan.FromSeconds(3)));
            Check(parts.OpenRetainerRoster(1).Load()!.Entries.Single().Profession?.Level == 91);
            source.SwitchScope(2);
            Check(source.Owners.Count == 0 && source.RosterCapturedAt is null);
            source.SwitchScope(1);
            Check(source.Owners.Single().Profession?.Level == 91 && source.Containers.Count == 0);
            profession = null;
            source.Refresh(at.AddSeconds(4));
            source.Refresh(at.AddMilliseconds(4100));
            Check(source.Owners.Single().Profession is null);
            Check(trace.Details.All(x => !x.Contains("测试")));
            source.Tick(at.AddSeconds(7));
            Check(SpinWait.SpinUntil(() => persisted.Any(x => x.Entries.Single().Profession is null), TimeSpan.FromSeconds(3)));
            Check(parts.OpenRetainerRoster(1).Load()!.Entries.Single().Profession is null);
        }));
        test("Position trace distinguishes unread raw data stability and missing or mismatched keyed quantities", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var trace = new DiagnosticTrace();
            var readable = false;
            long? finderQuantity = null;
            string? finderName = null;
            using var source = Source(trace, new(root), time => readable ? Sample(time, 55, 6) : null,
                time => Context(time), time => finderQuantity is { } quantity ? Sample(time, 55, quantity, finderName) : null);
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(250));
            Check(trace.Details.Count(x => x == "reason=rawSampleUnavailable") == 1);
            readable = true;
            source.Refresh(at.AddMilliseconds(500));
            Check(trace.Details.Any(x => x.Contains("positions=False;reason=verifiedDirectSample"))
                && source.CachedOwners == 1
                && source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6
                && source.Containers.All(x => x.PositionKind != SlotPositionKind.Storage));
            source.Refresh(at.AddMilliseconds(2500));
            Check(trace.Details.Contains("reason=stableKeyedSampleMissing") && source.CachedOwners == 1);
            var retained = source.Containers.SelectMany(x => x.Locations).ToArray();
            Check(retained.Length == 1 && retained[0].Quantity == 6
                && source.Containers.All(x => x.PositionKind != SlotPositionKind.Storage)
                && trace.Details.Any(x => x.Contains("positions=False;reason=verifiedDirectSample")));
            finderQuantity = 9;
            source.Refresh(at.AddMilliseconds(2750));
            source.Refresh(at.AddMilliseconds(3000));
            Check(trace.Details.Contains("reason=keyedQuantityMismatch")
                && source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6
                && source.Containers.All(x => x.PositionKind != SlotPositionKind.Storage));
            finderQuantity = 6;
            source.Refresh(at.AddMilliseconds(3250));
            source.Refresh(at.AddMilliseconds(3500));
            Check(trace.Details.Contains("reason=acceptedRawWithoutDisplayOrder"));
            Check(source.Containers.Any(x => x.PositionKind == SlotPositionKind.Storage));
            finderName = "测试名";
            source.Refresh(at.AddMilliseconds(5500));
            Check(trace.Details.Contains("reason=keyedSampleChanging") && trace.Details.All(x => !x.Contains("测试名")));
        }));
        test("Stable direct quantity survives an initially missing keyed sample when Finder later appears stale", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            long? finderQuantity = null;
            using var source = Source(new(), new(root), time => Sample(time, 55, 6),
                time => Context(time), time => finderQuantity is { } quantity ? Sample(time, 55, quantity) : null);
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddSeconds(2));
            Check(source.CachedOwners == 1 && source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6
                && source.Containers.All(x => x.PositionKind != SlotPositionKind.Storage));

            finderQuantity = 9;
            source.Refresh(at.AddMilliseconds(2100));
            source.Refresh(at.AddMilliseconds(2200));
            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6
                && source.Containers.All(x => x.PositionKind != SlotPositionKind.Storage));
        }));
        test("A later keyed quantity change can refresh a direct snapshot after the active visit ends", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var visiting = true;
            long? finderQuantity = null;
            using var source = Source(new(), new(root), time => Sample(time, 55, 6),
                time => Context(time, visiting ? 55ul : 0, visiting ? 1u : 0, new RetainerRosterEntry(55, null)),
                time => finderQuantity is { } quantity ? Sample(time, 55, quantity) : null);
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddSeconds(2));
            finderQuantity = 9;
            source.Refresh(at.AddMilliseconds(2100));
            source.Refresh(at.AddMilliseconds(2200));
            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);

            visiting = false;
            source.Refresh(at.AddMilliseconds(2300));
            source.Refresh(at.AddMilliseconds(2400));
            finderQuantity = 10;
            source.Refresh(at.AddMilliseconds(2500));
            source.Refresh(at.AddMilliseconds(2600));
            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 10);
        }));
        test("Reentering a retainer protects direct quantities using the current observation", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var visiting = true;
            var finderQuantity = 9L;
            using var source = Source(new(), new(root), time => Sample(time, 55, 6),
                time => Context(time, visiting ? 55ul : 0, visiting ? 1u : 0,
                    new RetainerRosterEntry(55, null)),
                time => Sample(time, 55, finderQuantity));

            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            source.Refresh(at.AddSeconds(2));
            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);

            visiting = false;
            source.Refresh(at.AddMilliseconds(2100));
            finderQuantity = 10;
            source.Refresh(at.AddMilliseconds(2200));
            visiting = true;
            source.Refresh(at.AddMilliseconds(2300));

            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);
        }));
        test("Missing visit observations defer conflicting Finder quantities until the context is known", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var visiting = true;
            var observable = true;
            var finderQuantity = 9L;
            using var source = Source(new(), new(root), time => Sample(time, 55, 6),
                time => observable
                    ? Context(time, visiting ? 55ul : 0, visiting ? 1u : 0,
                        new RetainerRosterEntry(55, null))
                    : null,
                time => Sample(time, 55, finderQuantity));

            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            source.Refresh(at.AddSeconds(2));
            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);

            visiting = false;
            source.Refresh(at.AddMilliseconds(2100));
            finderQuantity = 10;
            source.Refresh(at.AddMilliseconds(2200));
            observable = false;
            source.Refresh(at.AddMilliseconds(2300));
            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);

            observable = true;
            source.Refresh(at.AddMilliseconds(2400));
            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 10);
        }));
        test("Finder changes after an idle observation gap can refresh direct quantities without reopening the bell", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var observable = true;
            var visiting = true;
            var finderAvailable = false;
            var finderQuantity = 6L;
            var trace = new DiagnosticTrace();
            using var source = Source(trace, new(root), time => Sample(time, 55, 6),
                time => observable
                    ? Context(time, visiting ? 55ul : 0, visiting ? 1u : 0,
                        new RetainerRosterEntry(55, null))
                    : null,
                time => finderAvailable ? Sample(time, 55, finderQuantity) : null);

            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddSeconds(2));
            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);

            // 关闭上下文后，Finder 先稳定出新数量，但短暂的空观察仍不能覆盖活动容器直读。
            finderQuantity = 10;
            finderAvailable = true;
            observable = false;
            source.Refresh(at.AddSeconds(2.1));
            source.Refresh(at.AddSeconds(2.2));
            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);

            // 连续空闲超过五秒后，稳定的按键缓存可以独立接管数量；位置继续保持未知。
            source.Refresh(at.AddSeconds(7.3));
            source.Refresh(at.AddSeconds(9.4));
            if (!(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 10
                && source.Containers.All(x => x.PositionKind != SlotPositionKind.Storage)))
                throw new Exception($"q={source.Containers.SelectMany(x => x.Locations).SingleOrDefault()?.Quantity};events={string.Join("|", trace.Events)};details={string.Join("|", trace.Details)}");
        }));
        test("Disposing a retainer source releases published inventory and still persists the final sample", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var trace = new DiagnosticTrace();
            using var source = Source(trace, parts, time => Sample(time, 55, 6),
                time => Context(time), _ => null);

            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddSeconds(2));
            Check(source.CachedOwners == 1 && source.Containers.Count > 0);

            source.Dispose();

            Check(source.CachedOwners == 0 && source.Containers.Count == 0 && source.Owners.Count == 0);
            Check(source.CapturedAt is null && source.RosterCapturedAt is null && !source.CacheWritable);
            Check(source.HistoricalPositions(1).Count == 0);
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.cache.saved"),
                TimeSpan.FromSeconds(3)));
            var saved = parts.OpenRetainers(1).Load().Single();
            Check(!saved.HasPositions && saved.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);

            source.Refresh(at.AddSeconds(4));
            Check(source.Containers.Count == 0 && source.Owners.Count == 0);
        }));
        test("A confirmed replacement in a full roster frees retired inventory without reusing its alias", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            parts.OpenRetainers(1).Save(Enumerable.Range(55, 10)
                .Select(token => Sample(at.AddDays(-1), (ulong)token, 6)).ToArray());
            var entries = Enumerable.Range(55, 9)
                .Select(token => new RetainerRosterEntry((ulong)token, null))
                .Append(new(99, "替补")).ToArray();
            var trace = new DiagnosticTrace();
            using var source = Source(trace, parts, _ => null,
                time => Context(time, 0, 0, entries), time => Sample(time, 99, 33));

            source.SwitchScope(1);
            var originalAlias = source.Owners.First().Alias;
            var retiredAlias = source.Owners.Last().Alias;
            source.Refresh(at);
            Check(source.CachedOwners == 10);
            source.Refresh(at.AddMilliseconds(100));

            var replacement = source.Owners.Single(owner => owner.Name == "替补");
            Check(source.CachedOwners == 10 && replacement.Alias > retiredAlias);
            Check(source.Owners.First().Alias == originalAlias);
            Check(source.Containers.All(container => container.Owner != retiredAlias));
            Check(source.Containers.Where(container => container.Owner == replacement.Alias)
                .SelectMany(container => container.Locations).Single().Quantity == 33);

            source.Tick(at.AddSeconds(3));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.cache.saved"),
                TimeSpan.FromSeconds(3)));
            var saved = parts.OpenRetainers(1).Load();
            Check(saved.Count == 10 && saved.Any(sample => sample.Token == 99)
                && saved.All(sample => sample.Token != 64));
        }));
        test("An unconfirmed roster omission does not retire cached inventory", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            parts.OpenRetainers(1).Save(Enumerable.Range(55, 10)
                .Select(token => Sample(at.AddDays(-1), (ulong)token, 6)).ToArray());
            var complete = Enumerable.Range(55, 10)
                .Select(token => new RetainerRosterEntry((ulong)token, null)).ToArray();
            var entries = complete;
            using var source = Source(new(), parts, _ => null,
                time => Context(time, 0, 0, entries), _ => null);

            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            var retained = source.Containers;
            entries = complete[..^1];
            source.Refresh(at.AddMilliseconds(200));
            Check(source.CachedOwners == 10 && ReferenceEquals(retained, source.Containers));

            entries = complete;
            source.Refresh(at.AddMilliseconds(300));
            source.Refresh(at.AddMilliseconds(400));
            Check(source.CachedOwners == 10 && source.Owners.Count == 10);
        }));
        test("An unchanged restored roster still reconciles retired inventory after live confirmation", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            parts.OpenRetainers(1).Save(Enumerable.Range(55, 10)
                .Select(token => Sample(at.AddDays(-1), (ulong)token, 6)).ToArray());
            var entries = Enumerable.Range(55, 9)
                .Select(token => new RetainerRosterEntry((ulong)token, null))
                .Append(new(99, "替补")).ToArray();
            parts.OpenRetainerRoster(1).Save(new(at, entries));
            using var source = Source(new(), parts, _ => null,
                time => Context(time, 0, 0, entries), time => Sample(time, 99, 33));

            source.SwitchScope(1);
            var replacement = source.Owners.Single(owner => owner.Name == "替补");
            Check(replacement.InventoryCapturedAt is null);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));

            Check(source.CachedOwners == 10);
            Check(source.Containers.Where(container => container.Owner == replacement.Alias)
                .SelectMany(container => container.Locations).Single().Quantity == 33);
        }));
        test("Accepted raw coordinates without display order are queued saved and restored as raw coordinates", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var trace = new DiagnosticTrace();
            using (var source = Source(trace, parts, time => Sample(time, 55, 6), time => Context(time)))
            {
                source.SwitchScope(1);
                source.Refresh(at);
                source.Refresh(at.AddSeconds(2));
                source.Tick(at.AddSeconds(4));
                Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.cache.saved"), TimeSpan.FromSeconds(3)));
                Check(trace.Details.Contains("quantityOnly=0;rawPositions=1;mappedPositions=0"));
                var disk = parts.OpenRetainers(1).Load().Single();
                Check(disk.HasPositions && disk.Order is null && disk.Containers[0].Slots[0].Index == 0 && disk.Containers[0].Slots[0].Quantity == 6);
            }
            using var restored = Source(trace, parts, _ => null, _ => null);
            restored.SwitchScope(1);
            Check(restored.Containers.Any(x => x.PositionKind == SlotPositionKind.Storage)
                && trace.Details.Any(x => x.Contains("rawPositions=1;mappedPositions=0")));
        }));
        test("Same quantity activity reads preserve previously verified retainer positions during stabilization", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var positioned = new RetainerSnapshot(55, at.AddHours(-1), Sample(at, 55, 6).Containers,
                Enumerable.Range(0, 175).Reverse().Select(x => new InventorySlotAddress(x / 25, x % 25)));
            var parts = new CharacterDataPartition(root);
            parts.OpenRetainers(1).Save([positioned]);
            using var source = Source(new(), parts, time => Sample(time, 55, 6), time => Context(time));
            source.SwitchScope(1);
            source.Refresh(at);
            Check(source.Containers.Any(x => x.PositionKind == SlotPositionKind.Display)
                && source.Owners.Single().PositionCapturedAt == positioned.PositionCapturedAt);
        }));
        test("Short visit ends with its last raw capture stage and does not claim coordinates were accepted", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var trace = new DiagnosticTrace();
            var visiting = true;
            using var source = Source(trace, new(root), time => Sample(time, 55, 6),
                time => Context(time, visiting ? 55ul : 0, visiting ? 1u : 0, new RetainerRosterEntry(55, null)));
            source.SwitchScope(1);
            source.Refresh(at);
            visiting = false;
            source.Refresh(at.AddMilliseconds(100));
            Check(trace.Details.Any(x => x.Contains("updated=False;reason=selectionChanged;positionStage=rawSampleAwaitingStability")));
            Check(source.CachedOwners == 1 && source.Containers.Any(x => x.PositionKind == SlotPositionKind.Unknown));
        }));
        test("Reloaded verified positions overlay changed quantities but require a stable visit to clear the last item", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var cachedAt = at.AddHours(-1);
            var parts = new CharacterDataPartition(root);
            var trace = new DiagnosticTrace();
            var quantity = 6L;
            var visiting = false;
            RetainerSnapshot Positioned(DateTimeOffset time)
            {
                var raw = Sample(time, 55, quantity);
                return new(55, time, raw.Containers, Enumerable.Range(0, 175).Reverse()
                    .Select(x => new InventorySlotAddress(x / 25, x % 25)));
            }
            parts.OpenRetainers(1).Save([Positioned(cachedAt)]);
            using var source = Source(trace, parts, time => visiting ? Positioned(time) : null,
                time => Context(time, visiting ? 55ul : 0, visiting ? 1u : 0, new RetainerRosterEntry(55, null)),
                time => Sample(time, 55, quantity));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            Check(source.CapturedAt == at.AddMilliseconds(100) && source.Owners.Single().PositionCapturedAt == cachedAt
                && source.Containers.Count(x => x.Container != 12001) == 5);
            Check(source.Containers.SelectMany(x => x.Locations).Single() is { Container: 10004, Slot: 34, Quantity: 6, PositionKind: SlotPositionKind.Display });
            quantity = 9;
            source.Refresh(at.AddMilliseconds(200));
            source.Refresh(at.AddMilliseconds(300));
            Check(source.CapturedAt == at.AddMilliseconds(300));
            Check(source.Containers.SelectMany(x => x.Locations).Single() is
            { Container: 10004, Slot: 34, Quantity: 9, PositionKind: SlotPositionKind.Display });
            Check(source.Owners.Single().PositionCapturedAt == cachedAt
                && trace.Events.Contains("inventory.retainer.positionsOverlaid"));

            quantity = 0;
            source.Refresh(at.AddMilliseconds(400));
            source.Refresh(at.AddMilliseconds(500));
            Check(source.EmptyRechecks == 1 && source.Containers.SelectMany(x => x.Locations).Single().Quantity == 9
                && source.Owners.Single().PositionCapturedAt == cachedAt);
            visiting = true;
            source.Refresh(at.AddMilliseconds(550));
            Check(source.Containers.SelectMany(x => x.Locations).Single().Quantity == 9);
            source.Refresh(at.AddMilliseconds(2600));
            Check(source.EmptyRechecks == 0 && !source.Containers.SelectMany(x => x.Locations).Any());
            at = at.AddSeconds(5);
            visiting = false;
            quantity = 9;
            source.Refresh(at.AddMilliseconds(600));
            source.Refresh(at.AddMilliseconds(700));
            Check(source.Containers.SelectMany(x => x.Locations).Single() is
            { Container: 12999, Quantity: 9, PositionKind: SlotPositionKind.Unknown });
            visiting = true;
            source.Refresh(at.AddMilliseconds(800));
            source.Refresh(at.AddMilliseconds(3100));
            Check(source.CapturedAt == at.AddMilliseconds(3100));
            Check(source.Containers.SelectMany(x => x.Locations).Single() is { Container: 10004, Slot: 34, Quantity: 9, PositionKind: SlotPositionKind.Display });
            Check(trace.Events.Contains("inventory.retainer.positionsPreserved")
                && trace.Events.Contains("inventory.retainer.positionsInvalidated")
                && trace.Details.Contains("reason=acceptedMappedPositions"));
        }));
        test("Ready roster after dismissal returns keyed reads to fallback cadence and reopening starts fast capture immediately", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var reads = 0;
            var listOpen = true;
            using var source = new RetainerInventorySource(new(), new(root), _ => null,
                time => new(new(time, [new(55, null)]), 0, 0, listOpen),
                (_, _) =>
{
    reads++;
    return [];
});
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            Check(reads == 2);
            listOpen = false;
            source.Refresh(at.AddSeconds(1));
            Check(reads == 3); // 关闭后的补采期仍保持快速。
            source.Refresh(at.AddMilliseconds(5200));
            Check(reads == 4);
            source.Refresh(at.AddMilliseconds(5300));
            source.Refresh(at.AddSeconds(6));
            source.Refresh(at.AddMilliseconds(7199));
            Check(reads == 4); // 名单保持就绪不能把补采期无限续期。
            source.Refresh(at.AddMilliseconds(7200));
            Check(reads == 5);
            listOpen = true;
            source.Refresh(at.AddMilliseconds(7300));
            Check(reads == 6);
            source.Refresh(at.AddMilliseconds(7400));
            Check(reads == 7);
        }));
        test("Rapid automatic collect and redeploy captures all keyed quantities after each short visit has ended", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var trace = new DiagnosticTrace();
            var cached = new Dictionary<ulong, long>();
            var active = 55ul;
            var bell = true;
            RetainerRosterEntry[] roster = [new(55, "甲"), new(56, "乙"), new(57, "丙"), new(58, "丁")];
            using (var source = new RetainerInventorySource(trace, parts, _ => null,
                time => bell ? Context(time, active, (uint)active, roster) : null,
                (time, allowed) => cached.Where(x => allowed.Any(o => o.Token == x.Key)).Select(x => Summary(Sample(time, x.Key, x.Value,
                    roster.Single(o => o.Token == x.Key).Name))).ToArray()))
            {
                source.SwitchScope(1);
                for (var frame = 0; frame <= 20; frame++)
                {
                    if (frame == 1)
                        cached[55] = 6;
                    if (frame == 2)
                    {
                        active = 56;
                        cached[56] = 9;
                    }
                    if (frame == 4)
                    {
                        active = 57;
                        cached[57] = 12;
                    }
                    if (frame == 6)
                        bell = false; // 每位仅约100ms，之后仍可按雇员键补采。
                    source.MarkPending(at.AddMilliseconds(frame * 50));
                    source.Refresh(at.AddMilliseconds(frame * 50));
                }
                Check(source.Owners.Count == 4 && source.CachedOwners == 3 && source.Owners.Count(x => x.InventoryCapturedAt is null) == 1);
                foreach (var (token, quantity) in cached)
                {
                    var owner = source.Owners.Single(x => x.Name == roster.Single(o => o.Token == token).Name);
                    Check(source.Containers.Where(x => x.Owner == owner.Alias).SelectMany(x => x.Locations).Sum(x => x.Quantity) == quantity);
                }
                Check(source.Containers.Where(x => x.Container == 12999).All(x => x.PositionKind == SlotPositionKind.Unknown));
                source.SwitchScope(2);
                Check(source.Containers.Count == 0 && source.Owners.Count == 0);
                source.SwitchScope(1);
                Check(source.CachedOwners == 3 && source.Owners.Count == 4);
            }
            Check(trace.Events.Contains("inventory.retainer.keyedCaptured") && trace.Details.All(x => !roster.Any(o => x.Contains(o.Name!))));
        }));
        test("Late keyed data for A while B is active updates A and never overwrites B or uses a stale position", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var active = 55ul;
            long a = 6, b = 9;
            using var source = new RetainerInventorySource(new(), new(root), _ => null,
                time => Context(time, active, (uint)active, new(55, "甲"), new(56, "乙")),
                (time, _) => [Summary(Sample(time, 55, a, "甲")), Summary(Sample(time, 56, b, "乙"))]);
            source.SwitchScope(1);
            source.Refresh(at);
            active = 56;
            source.Refresh(at.AddMilliseconds(100));
            a = 17;
            source.Refresh(at.AddMilliseconds(200));
            source.Refresh(at.AddMilliseconds(300));
            var aAlias = source.Owners.Single(x => x.Name == "甲").Alias;
            var bAlias = source.Owners.Single(x => x.Name == "乙").Alias;
            Check(source.Containers.Where(x => x.Owner == aAlias).SelectMany(x => x.Locations).Sum(x => x.Quantity) == 17
                && source.Containers.Where(x => x.Owner == bAlias).SelectMany(x => x.Locations).Sum(x => x.Quantity) == 9);
        }));
        test("Keyed cache failure preserves history and foreign scope keys are rejected after switching character", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var fail = false;
            var foreign = false;
            using var source = new RetainerInventorySource(new(), new(root), _ => null,
                time => Context(time, foreign ? 77ul : 55ul),
                (time, _) => fail ? throw new IOException() : [Summary(Sample(time, 55, 6))]);
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            Check(source.CachedOwners == 1);
            fail = true;
            source.Refresh(at.AddMilliseconds(200));
            Check(source.CachedOwners == 1 && source.Containers.All(x => x.Quality == DataQuality.Stale));
            foreign = true;
            fail = false;
            source.SwitchScope(2);
            source.Refresh(at.AddMilliseconds(300));
            source.Refresh(at.AddMilliseconds(400));
            Check(source.CachedOwners == 0);
        }));
        test("Corrupt retainer cache becomes writable again after a fresh keyed sample", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenRetainers(1);
            Directory.CreateDirectory(Path.GetDirectoryName(store.FilePath)!);
            File.WriteAllText(store.FilePath, "{");
            File.WriteAllText(store.FilePath + ".bak", "{");
            var trace = new DiagnosticTrace();
            using var source = Source(trace, parts, time => null,
                time => Context(time, 55, 1, new RetainerRosterEntry(55, "测试")),
                time => Sample(time, 55, 6, "测试"));
            source.SwitchScope(1);
            Check(source.CacheLoadFailure is { RequiresReset: true } && source.CacheWritable);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            Check(source.CachedOwners == 1 && source.CacheLoadFailure is null);
            source.Tick(at.AddSeconds(3));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.cache.saved"), TimeSpan.FromSeconds(3)));
            Check(parts.OpenRetainers(1).Load().Single().Token == 55);
        }));
        test("Damaged retainer roster rebuilds from a stable roster without requiring inventory capture", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var path = parts.OpenRetainerRoster(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{\"schema\":1}");
            File.WriteAllText(path + ".bak", "{");
            var trace = new DiagnosticTrace();
            using (var source = Source(trace, parts, _ => null, time => Context(time, 0, 0, new RetainerRosterEntry(55, "新名字", new(16, 90)))))
            {
                source.SwitchScope(1);
                Check(source.RosterCacheWritable && source.Owners.Count == 0);
                source.Refresh(at);
                Check(File.ReadAllText(path) == "{\"schema\":1}");
                source.Refresh(at.AddMilliseconds(500));
                source.Tick(at.AddSeconds(3));
                Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.roster.saved"), TimeSpan.FromSeconds(3)));
            }
            using var reload = Source(new(), parts, _ => null, _ => null);
            reload.SwitchScope(1);
            Check(reload.RosterCacheWritable && reload.Owners.Count == 1 && reload.OwnerName(1) == "新名字"
                && reload.CachedOwners == 0);
            Check(parts.OpenRetainerRoster(1).Load()!.Entries.Single().Profession == new RetainerProfession(16, 90));
        }));
        test("Future or foreign roster remains protected while stable live roster can still be displayed", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenRetainerRoster(1);
            store.Save(new(at, [new(55, "旧名字")]));
            var original = File.ReadAllText(store.FilePath);
            var foreign = System.Text.Json.Nodes.JsonNode.Parse(original)!;
            foreign["scope"] = "foreign-character";
            foreach (var protectedText in new[] { "{\"schema\":2}", foreign.ToJsonString() })
            {
                File.WriteAllText(store.FilePath, protectedText);
                File.WriteAllText(store.FilePath + ".bak", original);
                using (var source = Source(new(), parts, _ => null, time => Context(time, 0, 0, new RetainerRosterEntry(55, "新名字"))))
                {
                    source.SwitchScope(1);
                    Check(!source.RosterCacheWritable && source.Owners.Count == 0);
                    source.Refresh(at);
                    source.Refresh(at.AddMilliseconds(500));
                    source.Tick(at.AddSeconds(3));
                    Check(!source.RosterCacheWritable && source.Owners.Count == 1 && source.OwnerName(1) == "新名字");
                }
                Check(File.ReadAllText(store.FilePath) == protectedText && File.ReadAllText(store.FilePath + ".bak") == original);
            }
        }));
        test("Full roster appears without inventory capture repairs unnamed history and survives scoped reload", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            parts.OpenRetainers(1).Save([Sample(at, 55, 6)]);
            var trace = new DiagnosticTrace();
            using (var source = Source(trace, parts, _ => null,
                time => Context(time, 0, 0, new(55, "测试甲"), new(56, "测试乙"), new(57, "测试丙"))))
            {
                source.SwitchScope(1);
                source.Refresh(at);
                source.Refresh(at.AddMilliseconds(500));
                Check(source.Owners.Count == 3 && source.CachedOwners == 1 && source.OwnerName(1) == "测试甲");
                Check(source.Owners.Count(x => x.InventoryCapturedAt is null) == 2
                    && source.Containers.All(x => x.Owner == 1) && source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 6);
                source.SwitchScope(2);
                Check(source.Owners.Count == 0 && source.Containers.Count == 0);
                source.SwitchScope(1);
                Check(source.Owners.Count == 3 && source.OwnerName(1) == "测试甲");
            }
            Check(SpinWait.SpinUntil(() => File.Exists(parts.OpenRetainerRoster(1).FilePath), TimeSpan.FromSeconds(3)));
            using var reload = Source(new(), parts, _ => null, _ => null);
            reload.SwitchScope(1);
            Check(reload.Owners.Count == 3 && reload.CachedOwners == 1);
            Check(trace.Details.All(x => !x.Contains("测试") && !x.Contains("55") && !x.Contains("56")));
        }));
        test("Per-frame identity observation rejects rapid A B A visits between heavy inventory scans", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            ulong token = 55;
            uint visit = 1;
            using var source = Source(new(), new(root), time => Sample(time, token, 9),
                time => Context(time, token, visit, new(55, "甲"), new(56, "乙")));
            source.SwitchScope(1);
            source.Refresh(at);
            token = 56;
            visit = 2;
            source.Refresh(at.AddMilliseconds(100));
            token = 55;
            visit = 3;
            source.Refresh(at.AddMilliseconds(200));
            Check(source.CachedOwners == 2 && source.Containers.Any(x => x.PositionKind == SlotPositionKind.Unknown));
            source.Refresh(at.AddSeconds(2));
            Check(source.CachedOwners == 2 && source.Containers.Any(x => x.PositionKind == SlotPositionKind.Unknown));
            source.Refresh(at.AddMilliseconds(2300));
            Check(source.CachedOwners == 2
                && source.Containers.Where(x => x.Owner > 0).Select(x => source.OwnerName(x.Owner)).Distinct()
                    .Order(StringComparer.Ordinal).SequenceEqual(new[] { "乙", "甲" }.Order(StringComparer.Ordinal)));
        }));
        test("Returning to roster and resummoning the same retainer invalidates its previous candidate", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            ulong token = 55;
            uint visit = 1;
            using var source = Source(new(), new(root), time => Sample(time, 55, 9),
                time => Context(time, token, visit, new RetainerRosterEntry(55, null)));
            source.SwitchScope(1);
            source.Refresh(at);
            token = 0;
            source.Refresh(at.AddMilliseconds(100));
            token = 55;
            source.Refresh(at.AddMilliseconds(200));
            Check(source.CachedOwners == 1 && source.Containers.Any(x => x.PositionKind == SlotPositionKind.Unknown));
            source.Refresh(at.AddSeconds(2));
            Check(source.Containers.Any(x => x.PositionKind == SlotPositionKind.Unknown));
            visit = 2;
            source.Refresh(at.AddMilliseconds(2200)); // 不经列表但同Token重新召唤也须重新计时。
            source.Refresh(at.AddSeconds(4));
            Check(source.Containers.Any(x => x.PositionKind == SlotPositionKind.Unknown));
            source.Refresh(at.AddMilliseconds(4300));
            Check(source.CachedOwners == 1);
        }));
        test("Capture owner mismatch or visit changed inside copy never attributes the sample", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var mismatch = true;
            var changeDuringRead = false;
            uint visit = 1;
            using var source = Source(new(), new(root), time =>
            {
                if (changeDuringRead)
                    visit++;
                return Sample(time, mismatch ? 56ul : 55ul, 9);
            }, time => Context(time, 55, visit), time => mismatch || changeDuringRead ? null : Sample(time, 55, 9));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddSeconds(2));
            Check(source.CachedOwners == 0);
            mismatch = false;
            changeDuringRead = true;
            source.Refresh(at.AddSeconds(3));
            source.Refresh(at.AddSeconds(5));
            Check(source.CachedOwners == 0);
            changeDuringRead = false;
            source.Refresh(at.AddSeconds(6));
            source.Refresh(at.AddSeconds(8));
            Check(source.CachedOwners == 1);
        }));
        test("Unrelated inventory event bursts keep sampling promptly without resetting position stability", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var reads = 0;
            using var source = Source(new(), new(root), time =>
{
    reads++;
    return Sample(time, 55, 9);
}, time => Context(time), time => Sample(time, 55, 9));
            source.SwitchScope(1);
            source.Refresh(at);
            Check(reads == 1);
            source.Refresh(at.AddMilliseconds(20));
            Check(reads == 1);
            for (var i = 1; i <= 15; i++)
            {
                var time = at.AddMilliseconds(i * 200);
                source.MarkPending(time);
                source.Refresh(time);
            }
            Check(reads >= 6 && source.Containers.Any(x => x.PositionKind == SlotPositionKind.Storage));
            source.MarkPending(at.AddMilliseconds(3200));
            source.Refresh(at.AddMilliseconds(3200));
            Check(source.Containers.Any(x => x.PositionKind == SlotPositionKind.Storage));
            source.Refresh(at.AddMilliseconds(5200));
            Check(source.CachedOwners == 1);
        }));
        test("Inventory event bursts publish changed retainer quantities within the bounded scan interval", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var quantity = 6L;
            var reads = 0;
            using var source = Source(new(), new(root), time =>
            {
                reads++;
                return Sample(time, 55, quantity);
            }, time => Context(time), time => Sample(time, 55, quantity));
            source.SwitchScope(1);
            source.Refresh(at);
            quantity = 9;
            for (var i = 1; i <= 3; i++)
            {
                var time = at.AddMilliseconds(i * 100);
                source.MarkPending(time);
                source.Refresh(time);
            }
            Check(reads == 2 && source.Containers.SelectMany(c => c.Locations).Single().Quantity == 9);
            Check(source.Containers.All(c => c.PositionKind != SlotPositionKind.Storage));
            // The changed position sample still needs two seconds of stability.
            source.Refresh(at.AddMilliseconds(2200));
            Check(source.Containers.All(c => c.PositionKind != SlotPositionKind.Storage));
            source.Refresh(at.AddMilliseconds(2450));
            Check(source.Containers.Any(c => c.PositionKind == SlotPositionKind.Storage));
        }));
        test("Unchanged event bursts keep published storage references stable and raw reads bounded", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var reads = 0;
            using var source = Source(new(), new(root), time =>
            {
                reads++;
                return Sample(time, 55, 6);
            }, time => Context(time), time => Sample(time, 55, 6));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddSeconds(2));
            var storage = source.Containers;
            var owners = source.Owners;
            var before = reads;
            for (var i = 1; i <= 100; i++)
            {
                var time = at.AddMilliseconds(2000 + i * 10);
                source.MarkPending(time);
                source.Refresh(time);
            }
            Check(reads > before && reads - before <= 4);
            Check(ReferenceEquals(storage, source.Containers) && ReferenceEquals(owners, source.Owners));
            Check(source.State == RetainerCaptureState.Captured);

            // A periodic timestamp refresh must not publish a new storage projection when
            // the verified slot contents are unchanged; the UI uses this reference as its
            // browse revision and would otherwise clear/rebuild the match view.
            var beforeTimestampRefresh = source.Containers;
            source.Refresh(at.AddMinutes(2), force: true);
            Check(ReferenceEquals(beforeTimestampRefresh, source.Containers));
        }));
        test("Preserving equal direct positions does not let lagging Finder quantities replace them", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var finderQuantity = 6L;
            using var source = Source(new(), new(root), time => Sample(time, 55, 6),
                time => Context(time), time => Sample(time, 55, finderQuantity));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddSeconds(2));
            Check(source.Containers.Any(c => c.PositionKind == SlotPositionKind.Storage));
            // A new visit reads the same physical inventory before Finder changes.
            source.Suspend();
            source.Refresh(at.AddMilliseconds(2100));
            finderQuantity = 9;
            source.Refresh(at.AddMilliseconds(2200));
            source.Refresh(at.AddMilliseconds(2300));
            Check(source.Containers.Any(c => c.PositionKind == SlotPositionKind.Storage)
                && source.Containers.SelectMany(c => c.Locations).Single().Quantity == 6);
        }));
        test("Actual slot changes during event bursts restart stability even when keyed quantities stay equal", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var moved = false;
            RetainerSnapshot Capture(DateTimeOffset time)
            {
                var raw = Sample(time, 55, 9);
                if (!moved)
                    return raw;
                return new(55, time, raw.Containers.Select(c => c.Container != 10000 ? c
                    : new StorageContainer("retainer", 0, c.Container, c.Capacity, c.Quality, true, c.PositionKind,
                        c.Slots.Select(s => s.Index == 0 ? new StorageSlot(0, null, 0)
                            : s.Index == 1 ? new StorageSlot(1, new ItemKey(10), 9) : s))));
            }
            using var source = Source(new(), new(root), Capture, time => Context(time), time => Sample(time, 55, 9));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            moved = true;
            source.MarkPending(at.AddMilliseconds(500));
            source.Refresh(at.AddMilliseconds(1500));
            source.Refresh(at.AddMilliseconds(2500));
            Check(source.Containers.All(c => c.PositionKind != SlotPositionKind.Storage));
            source.Refresh(at.AddMilliseconds(3500));
            Check(source.Containers.SelectMany(c => c.Locations).Single() is { Slot: 1, PositionKind: SlotPositionKind.Storage });
        }));
        test("Roster reorder rename and replacement keep session aliases attached to the same token", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var reverse = false;
            var parts = new CharacterDataPartition(root);
            parts.OpenRetainers(1).Save([Sample(at, 55, 6), Sample(at, 56, 9)]);
            using var source = Source(new(), parts, _ => null, time => Context(time, 0, 0,
                reverse ? new(56, "乙新") : new(55, "甲"), reverse ? new(57, "丙") : new(56, "乙")));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(500));
            reverse = true;
            source.Refresh(at.AddSeconds(1));
            source.Refresh(at.AddMilliseconds(1500));
            Check(source.Owners.Select(x => x.Alias).SequenceEqual([2, 3]) && source.OwnerName(2) == "乙新"
                && source.OwnerName(1) is null && source.Containers.All(x => x.Owner == 2)
                && source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 9);
        }));
        test("Future roster file is protected independently of inventory capture and cache recovery", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var file = parts.OpenRetainerRoster(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            const string future = "{\"schema\":2}";
            File.WriteAllText(file, future);
            using (var source = Source(new(), parts, time => Sample(time, 55, 6), time => Context(time)))
            {
                source.SwitchScope(1);
                Check(source.CacheWritable && !source.RosterCacheWritable);
                source.Refresh(at);
                source.Refresh(at.AddSeconds(2));
                Check(source.CachedOwners == 1 && source.Owners.Count == 1 && !source.RosterCacheWritable);
                source.SwitchScope(2);
                Check(source.Owners.Count == 0);
            }
            Check(File.ReadAllText(file) == future && !File.Exists(file + ".bak"));
        }));
        test("Retainer roster rename refreshes persisted display metadata by stable token and preserves inventory snapshot", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var original = Sample(at, 55, 6, "旧名");
            parts.OpenRetainers(1).Save([original]);
            var trace = new DiagnosticTrace();
            using var source = new RetainerInventorySource(trace, parts, _ => null,
                time => new(new(time, [new RetainerRosterEntry(55, time >= at.AddMilliseconds(200) ? "新名" : "旧名")]), 0, 0, false),
                (_, _) => []);
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            Check(source.OwnerName(1) == "旧名" && source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6
                && source.CapturedAt == at);
            source.Refresh(at.AddMilliseconds(200));
            source.Refresh(at.AddMilliseconds(300));
            Check(source.OwnerName(1) == "新名" && source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6
                && source.CapturedAt == at);
            source.Tick(at.AddSeconds(3));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.cache.saved"), TimeSpan.FromSeconds(3)));
            var updated = parts.OpenRetainers(1).Load().Single();
            Check(updated.Token == original.Token && updated.Name == "新名" && updated.CapturedAt == original.CapturedAt
                && updated.SameQuantities(original) && updated.PositionCapturedAt == original.PositionCapturedAt);
        }));
        test("Retainer UI aliases resolve cached names stay stable across renames and clear with character scope", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            parts.OpenRetainers(1).Save([Sample(at, 55, 6, "测试雇员甲"), Sample(at, 56, 9, "测试雇员乙")]);
            var trace = new DiagnosticTrace();
            using var source = Source(trace, parts, time => Sample(time, 55, 6, "新名称"),
                time => Context(time, 55, 1, new(55, "新名称"), new(56, "测试雇员乙")));
            source.SwitchScope(1);
            Check(source.OwnerName(1) == "测试雇员甲" && source.OwnerName(2) == "测试雇员乙"
                && source.OwnerName(0) is null && source.OwnerName(3) is null);
            source.Refresh(at.AddSeconds(1));
            source.Refresh(at.AddSeconds(3));
            Check(source.OwnerName(1) == "新名称" && source.OwnerName(2) == "测试雇员乙"
                && source.Containers.Where(x => x.Owner == 2).SelectMany(x => x.Locations).Sum(x => x.Quantity) == 9);
            source.SwitchScope(2);
            Check(source.OwnerName(1) is null && source.Containers.Count == 0);
            Check(trace.Details.All(x => !x.Contains("测试雇员") && !x.Contains("新名称")));
        }));
        test("Own retainer source isolates scopes keeps latest queued snapshot and reloads its own file", () => WithDirectory(root =>
        {
            var partitions = new CharacterDataPartition(root);
            var time = DateTimeOffset.UtcNow;
            ulong token = 55;
            long quantity = 6;
            using (var source = Source(new(), partitions, at => Sample(at, token, quantity), at => Context(at, token)))
            {
                source.SwitchScope(1);
                source.Refresh(time);
                source.Refresh(time.AddSeconds(2));
                Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 6);
                source.SwitchScope(2);
                Check(source.Containers.Count == 0);
                token = 77;
                quantity = 9;
                source.Refresh(time.AddSeconds(3));
                source.Refresh(time.AddSeconds(5));
                Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 9);
                source.SwitchScope(1);
                Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 6);
                source.SwitchScope(0);
                Check(source.Containers.Count == 0 && source.CachedOwners == 0);
            }
            Check(SpinWait.SpinUntil(() => File.Exists(partitions.OpenRetainers(2).FilePath), TimeSpan.FromSeconds(3)));
            using var reload = Source(new(), partitions, _ => null, _ => null);
            reload.SwitchScope(2);
            Check(reload.CachedOwners == 1 && reload.CapturedAt == time.AddSeconds(5));
            Check(reload.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 9);
        }));
        test("Retainer capture failure stays local and safe quantity changes retain cached positions", () => WithDirectory(root =>
        {
            var time = DateTimeOffset.UtcNow;
            var fail = false;
            var quantity = 6;
            using var source = Source(new(), new(root), at => fail ? throw new IOException() : Sample(at, 55, quantity), at => Context(at));
            source.SwitchScope(1);
            source.Refresh(time);
            source.Refresh(time.AddSeconds(2));
            fail = true;
            source.Refresh(time.AddSeconds(3), force: true);
            Check(source.State == RetainerCaptureState.Error && source.Containers.All(x => x.Quality == DataQuality.Stale));
            quantity = 9;
            fail = false;
            source.Refresh(time.AddSeconds(4));
            Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 9
                && source.Containers.Any(x => x.PositionKind == SlotPositionKind.Storage));
            source.MarkPending(time.AddSeconds(4));
            source.Refresh(time.AddSeconds(6));
            Check(source.State == RetainerCaptureState.Captured);
            source.Refresh(time.AddSeconds(8));
            Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 9);
            source.Suspend();
            Check(source.State == RetainerCaptureState.Unavailable && source.CachedOwners == 1);
        }));
        test("Retainer future cache stays untouched while current session may collect isolated history", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var file = parts.OpenRetainers(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            const string future = "{\"schema\":4}";
            File.WriteAllText(file, future);
            var time = DateTimeOffset.UtcNow;
            using (var source = Source(new(), parts, at => Sample(at, 55, 6), at => Context(at)))
            {
                source.SwitchScope(1);
                Check(!source.CacheWritable && source.State == RetainerCaptureState.Error);
                source.Refresh(time);
                source.Refresh(time.AddSeconds(2));
                source.Tick(time.AddSeconds(5));
                Check(source.CachedOwners == 1 && !source.CacheWritable);
            }
            Check(File.ReadAllText(file) == future && !File.Exists(file + ".bak"));
        }));
        test("One retainer partition write failure cannot block another queued character save", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var time = DateTimeOffset.UtcNow;
            using var source = Source(new(), parts, at => Sample(at, 55, 6), at => Context(at));
            source.SwitchScope(1);
            source.Refresh(time);
            source.Refresh(time.AddSeconds(2));
            var first = parts.OpenRetainers(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(first)!);
            const string future = "{\"schema\":4}";
            File.WriteAllText(first, future);
            source.Tick(time.AddSeconds(5));
            Check(SpinWait.SpinUntil(() => !source.CacheWritable, TimeSpan.FromSeconds(3)));
            source.SwitchScope(2);
            source.Refresh(time.AddSeconds(6));
            source.Refresh(time.AddSeconds(8));
            source.Tick(time.AddSeconds(11));
            var second = parts.OpenRetainers(2).FilePath;
            Check(SpinWait.SpinUntil(() => File.Exists(second), TimeSpan.FromSeconds(3)));
            Check(source.CacheWritable && parts.OpenRetainers(2).Load().Count == 1 && File.ReadAllText(first) == future);
        }));
    }
    private static RetainerSnapshot MappedSample(DateTimeOffset at, ulong token, long quantity)
    {
        var raw = Sample(at, token, quantity);
        return new(token, at, raw.Containers,
            Enumerable.Range(0, 175).Select(i => new InventorySlotAddress(i / 25, i % 25)));
    }

    private static void WithDirectory(Action<string> run)
    {
        var directory = Path.Combine(Path.GetTempPath(), "af-retainer-source-" + Guid.NewGuid().ToString("N"));
        try
        {
            run(directory);
        }
        finally
        {
            // 产品Dispose只作有界等待；Windows写入尚未关闭的临时文件不能立刻删。
            // 仅测试清理重试共享冲突，不扩大产品卸载等待，也不跳过测试断言。
            var cleanup = System.Diagnostics.Stopwatch.StartNew();
            while (Directory.Exists(directory))
            {
                try
                {
                    Directory.Delete(directory, true);
                }
                catch (IOException) when (cleanup.Elapsed < TimeSpan.FromSeconds(3))
                {
                    Thread.Sleep(10);
                }
            }
        }
    }
}
