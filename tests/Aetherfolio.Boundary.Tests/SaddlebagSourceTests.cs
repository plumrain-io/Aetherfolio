using Aetherfolio.Core;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

static class SaddlebagSourceTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Saddlebag source assertion failed.");
    }
    private static SaddlebagSnapshot Sample(SaddlebagGroup group, DateTimeOffset at, long quantity)
        => new(group, at, Enumerable.Range(0, 2).Select(page => new StorageContainer("saddlebag", 0,
            SaddlebagSnapshot.FirstContainer(group) + (uint)page, 35, DataQuality.Stale, true, SlotPositionKind.Storage,
            Enumerable.Range(0, 35).Select(slot => page == 0 && slot == 0 && quantity > 0 ? new StorageSlot(slot, new ItemKey(10), quantity)
                : new StorageSlot(slot, null, 0)))), Enumerable.Range(0, 70).Select(i => new InventorySlotAddress(i / 35, i % 35)));
    public static void Register(Action<string, Action> test)
    {
        test("Hidden empty groups cannot erase history or establish a first zero; stable visible empty can", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            parts.OpenSaddlebags(1).Save([Sample(SaddlebagGroup.Normal, at, 6)]);
            var hidden = true;
            using var source = new SaddlebagInventorySource(new(), parts, (group, time) =>
                new(group, time, Sample(group, time, 0).Containers, afterClose: hidden));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddSeconds(3));
            Check(source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Recheck
                && source.Containers.SelectMany(x => x.Locations).Single().Quantity == 6
                && source.CapturedAt(SaddlebagGroup.Premium) == null);
            hidden = false;
            source.Refresh(at.AddSeconds(4));
            Check(source.CapturedAt(SaddlebagGroup.Normal) == at);
            source.Refresh(at.AddSeconds(6));
            Check(source.Containers.Count == 4 && !source.Containers.SelectMany(x => x.Locations).Any());
        }));
        test("Visible stable empty group is retained after the context expires", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            parts.OpenSaddlebags(1).Save([Sample(SaddlebagGroup.Normal, at, 6), Sample(SaddlebagGroup.Premium, at, 9)]);
            var trace = new DiagnosticTrace();
            // 可见期见证稳定全空；额外组始终不可读。
            using (var source = new SaddlebagInventorySource(trace, parts, (group, time) =>
                group == SaddlebagGroup.Normal && time < at.AddSeconds(8)
                    ? Sample(group, time, time < at.AddSeconds(1) ? 6 : 0) : null))
            {
                source.SwitchScope(1);
                source.Refresh(at);
                source.MarkPending(at.AddMilliseconds(100));
                source.Refresh(at.AddMilliseconds(800));
                source.Refresh(at.AddMilliseconds(1300));
                Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 15);
                source.Refresh(at.AddMilliseconds(3300));
                Check(source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Captured
                    && source.Containers.Where(x => x.Container < 4100).SelectMany(x => x.Locations).Count() == 0
                    && source.CapturedAt(SaddlebagGroup.Premium) == at);
                source.Refresh(at.AddSeconds(8));
                Check(source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Waiting
                    && source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 9);
                source.Tick(at.AddSeconds(9));
                Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.saddlebag.cache.saved"),
                    TimeSpan.FromSeconds(3)));
            }
            using var reload = new SaddlebagInventorySource(new(), parts, (_, _) => null);
            reload.SwitchScope(1);
            Check(reload.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 9
                && reload.CapturedAt(SaddlebagGroup.Normal) == at.AddMilliseconds(3300));
        }));
        test("Corrupt saddlebag history is rebuilt from stable loaded groups without inventing the unobserved group", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var path = parts.OpenSaddlebags(1).FilePath;
            var at = DateTimeOffset.UtcNow;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{}");
            File.WriteAllText(path + ".bak", "{");
            var trace = new DiagnosticTrace();
            using (var source = new SaddlebagInventorySource(trace, parts,
                (group, time) => group == SaddlebagGroup.Normal ? Sample(group, time, 9) : null))
            {
                source.SwitchScope(1);
                Check(source.CacheWritable && source.Containers.Count == 0);
                source.Refresh(at);
                source.Tick(at.AddSeconds(1));
                Check(File.ReadAllText(path) == "{}");
                source.Refresh(at.AddSeconds(2));
                source.Tick(at.AddSeconds(5));
                Check(source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Captured
                    && source.CapturedAt(SaddlebagGroup.Premium) is null);
                Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.saddlebag.cache.saved"), TimeSpan.FromSeconds(3)));
            }
            using var reload = new SaddlebagInventorySource(new(), parts, (_, _) => null);
            reload.SwitchScope(1);
            Check(reload.CacheWritable && reload.Containers.Count == 2
                && reload.CapturedAt(SaddlebagGroup.Normal) == at.AddSeconds(2)
                && reload.CapturedAt(SaddlebagGroup.Premium) is null);
        }));
        test("Saddlebag cache rejects a foreign backup without overwriting either file after capture", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenSaddlebags(1);
            var at = DateTimeOffset.UtcNow;
            store.Save([Sample(SaddlebagGroup.Normal, at, 4)]);
            var original = File.ReadAllText(store.FilePath);
            var foreign = System.Text.Json.Nodes.JsonNode.Parse(original)!;
            foreign["scope"] = "foreign-character";
            var bytes = foreign.ToJsonString();
            File.WriteAllText(store.FilePath + ".bak", bytes);
            using (var source = new SaddlebagInventorySource(new(), parts, (group, time) => Sample(group, time, 9)))
            {
                source.SwitchScope(1);
                Check(!source.CacheWritable && source.Containers.Count == 0);
                source.Refresh(at);
                source.Refresh(at.AddSeconds(2));
                source.Tick(at.AddSeconds(5));
                Check(!source.CacheWritable && source.Containers.Count == 4);
            }
            Check(File.ReadAllText(store.FilePath) == original && File.ReadAllText(store.FilePath + ".bak") == bytes);
        }));
        test("Saddlebag source restores both groups but unreadable premium does not block normal or erase history", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            parts.OpenSaddlebags(1).Save([Sample(SaddlebagGroup.Normal, at, 5), Sample(SaddlebagGroup.Premium, at, 8)]);
            var trace = new DiagnosticTrace();
            var failNormal = false;
            var quantity = 6L;
            using var source = new SaddlebagInventorySource(trace, parts, (group, time) => group == SaddlebagGroup.Premium ? null
                : failNormal ? throw new IOException() : Sample(group, time, quantity));
            source.SwitchScope(1);
            Check(source.Containers.Count == 4 && source.CapturedAt(SaddlebagGroup.Premium) == at);
            source.Refresh(at.AddSeconds(1));
            Check(source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Stabilizing);
            source.Refresh(at.AddSeconds(3));
            Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 14);
            failNormal = true;
            source.Refresh(at.AddSeconds(5));
            Check(source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Error && source.Containers.Count == 4);
            failNormal = false;
            quantity = 10;
            source.Refresh(at.AddSeconds(7));
            source.MarkPending();
            source.Refresh(at.AddSeconds(9));
            Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 14);
            source.Refresh(at.AddSeconds(11));
            Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 18);
            source.Suspend();
            Check(source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Unavailable && source.Containers.Count == 4);
            source.SwitchScope(2);
            Check(source.Containers.Count == 0 && source.CapturedAt(SaddlebagGroup.Premium) is null);
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.saddlebag.cache.saved"), TimeSpan.FromSeconds(3)));
        }));
        test("Saddlebag group exceptions stay isolated while accepted data persists and reloads", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            using (var source = new SaddlebagInventorySource(new(), parts, (group, time) => group == SaddlebagGroup.Normal
                ? throw new InvalidOperationException() : Sample(group, time, 9)))
            {
                source.SwitchScope(1);
                source.Refresh(at);
                source.Refresh(at.AddSeconds(2));
                Check(source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Error && source.State(SaddlebagGroup.Premium) == SaddlebagCaptureState.Captured
                    && source.Containers.Select(x => x.Container).SequenceEqual([4100u, 4101u]));
                source.Tick(at.AddSeconds(5));
                Check(SpinWait.SpinUntil(() => File.Exists(parts.OpenSaddlebags(1).FilePath), TimeSpan.FromSeconds(3)));
            }
            using var restored = new SaddlebagInventorySource(new(), parts, (_, _) => null);
            restored.SwitchScope(1);
            Check(restored.Containers.Count == 2 && restored.CapturedAt(SaddlebagGroup.Premium) == at.AddSeconds(2));
            Check(restored.Containers.All(x => x.Quality == DataQuality.Stale));
        }));
        test("Saddlebag polling retries while the window remains readable without a main inventory event", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var reads = 0;
            var trace = new DiagnosticTrace();
            using var source = new SaddlebagInventorySource(trace, parts, (group, time) =>
            {
                reads++;
                return Sample(group, time, 9);
            });
            source.SwitchScope(1);
            source.Refresh(at);
            Check(reads == 2 && source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Stabilizing);
            source.Refresh(at.AddMilliseconds(100));
            Check(reads == 2);
            source.Refresh(at.AddMilliseconds(500));
            Check(reads == 4);
            source.Refresh(at.AddSeconds(2));
            Check(source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Captured
                && source.State(SaddlebagGroup.Premium) == SaddlebagCaptureState.Captured);
            // 产品卸载只短暂等待；测试先确认异步落盘完成，再删除自己的临时目录。
            source.Tick(at.AddSeconds(5));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.saddlebag.cache.saved"),
                TimeSpan.FromSeconds(3)));
        }));
        test("Saddlebag inventory events debounce the next independent sample", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var reads = 0;
            using var source = new SaddlebagInventorySource(new(), parts, (group, time) =>
            {
                reads++;
                return Sample(group, time, 9);
            });
            source.SwitchScope(1);
            source.Refresh(at);
            source.MarkPending(at.AddMilliseconds(100));
            source.Refresh(at.AddMilliseconds(500));
            Check(reads == 2);
            source.Refresh(at.AddMilliseconds(800));
            Check(reads == 4);
        }));
        test("Unrelated inventory events preserve the saddlebag stable candidate", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            using var source = new SaddlebagInventorySource(new(), new(root),
                (group, time) => group == SaddlebagGroup.Normal ? Sample(group, time, 9) : null);
            source.SwitchScope(1);
            source.Refresh(at);
            source.MarkPending(at.AddMilliseconds(100));
            source.Refresh(at.AddMilliseconds(800));
            source.MarkPending(at.AddMilliseconds(1500));
            source.Refresh(at.AddMilliseconds(2200));
            Check(source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Captured
                && source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 9
                && source.CapturedAt(SaddlebagGroup.Premium) is null);
        }));
        test("Continuous inventory noise cannot starve independent saddlebag samples", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var reads = 0;
            using var source = new SaddlebagInventorySource(new(), new(root), (group, time) =>
            {
                reads++;
                return Sample(group, time, 9);
            });
            source.SwitchScope(1);
            source.Refresh(at);
            for (var milliseconds = 100; milliseconds <= 3100; milliseconds += 100)
            {
                source.MarkPending(at.AddMilliseconds(milliseconds));
                source.Refresh(at.AddMilliseconds(milliseconds));
            }
            Check(reads == 4 && source.State(SaddlebagGroup.Normal) == SaddlebagCaptureState.Captured
                && source.State(SaddlebagGroup.Premium) == SaddlebagCaptureState.Captured);
        }));
        test("Actual saddlebag changes and suspension still require a new stable interval", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var quantity = 9L;
            using var source = new SaddlebagInventorySource(new(), new(root),
                (group, time) => Sample(group, time, quantity));
            source.SwitchScope(1);
            source.Refresh(at);
            source.Refresh(at.AddSeconds(2));
            quantity = 12;
            source.MarkPending(at.AddMilliseconds(2100));
            source.Refresh(at.AddMilliseconds(2800));
            source.Refresh(at.AddSeconds(4));
            Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 18);
            source.Refresh(at.AddMilliseconds(4800));
            Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 24);
            quantity = 15;
            source.Refresh(at.AddMilliseconds(5300));
            source.Suspend();
            source.Refresh(at.AddMilliseconds(7300));
            Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 24);
            source.Refresh(at.AddMilliseconds(9300));
            Check(source.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 30);
        }));
        test("Saddlebag future cache protection keeps disk immutable while current session can collect", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var file = parts.OpenSaddlebags(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            const string future = "{\"schema\":2}";
            File.WriteAllText(file, future);
            var at = DateTimeOffset.UtcNow;
            using (var source = new SaddlebagInventorySource(new(), parts, (group, time) => Sample(group, time, 6)))
            {
                source.SwitchScope(1);
                Check(!source.CacheWritable);
                source.Refresh(at);
                source.Refresh(at.AddSeconds(2));
                source.Tick(at.AddSeconds(5));
                Check(source.Containers.Count == 4 && !source.CacheWritable);
            }
            Check(File.ReadAllText(file) == future && !File.Exists(file + ".bak"));
        }));
        test("Saddlebag position previews keep all four pages at thirty-five slots without accepting invalid identities", () =>
        {
            foreach (var id in new uint[] { 4000, 4001, 4100, 4101 })
                foreach (var kind in Enum.GetValues<SlotPositionKind>())
                {
                    var bag = new StorageContainer("saddlebag", 0, id, 35, DataQuality.Stale, true, kind, []);
                    var location = new StorageLocation("saddlebag", 0, id, 34, 1, new(10), DataQuality.Stale, kind);
                    if (kind == SlotPositionKind.Unknown)
                    {
                        Check(StoragePositionGrid.Create(bag, location) is null);
                        continue;
                    }
                    Check(StoragePositionGrid.Create(bag, location) is { Columns: 5, Rows: 7, Row: 6, Column: 4 } grid
                        && grid.StorageOrder == (kind == SlotPositionKind.Storage));
                    Check(StoragePositionGrid.Create(bag, location with { Slot = 35 }) is null);
                    Check(StoragePositionGrid.Create(bag, location with { Owner = 1 }) is null);
                }
        });
    }
    private static void WithDirectory(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-saddlebag-source-" + Guid.NewGuid().ToString("N"));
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
