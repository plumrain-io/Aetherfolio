using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

static class RetainerEquipmentSourceTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Retainer equipment source assertion failed.");
    }
    private static RetainerEquipmentSnapshot Sample(DateTimeOffset now, ulong token = 55)
        => new(token, now, new(16, 50), Enumerable.Range(0, 14)
            .Select(slot => new RetainerEquipmentSlot(slot, slot == 0 ? new(10, true) : null,
                Enumerable.Range(0, 5).Select(_ => new RetainerMateria(0, 0)).ToArray())).ToArray(), 100, 200, 300);
    private static RetainerObservation Context(DateTimeOffset now, ulong token = 55, uint obj = 1)
        => new(new(now, [new(55, "测试", new(16, 50)), new(56, "另一位", new(16, 50))]), token, obj, false);
    public static void Register(Action<string, Action> test)
    {
        test("Equipment write failures keep the accepted sample pending and retry without another capture", () => InDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var trace = new DiagnosticTrace();
            using var source = new RetainerEquipmentSource(trace, parts, time => Sample(time));
            source.SwitchScope(1);
            source.Refresh(at, Context(at), () => Context(at));
            source.Refresh(at.AddSeconds(2), Context(at), () => Context(at));
            var path = parts.OpenRetainerEquipment(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                source.Tick(at.AddSeconds(5));
                Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.equipment.cache.save"),
                    TimeSpan.FromSeconds(3)));
                Check(source.CacheWritePending && source.CacheWriteFailed && !source.CacheWritable
                    && source.CacheLoadFailure is null && source.Find(55)?.Gathering == 200);
            }
            source.Tick(at.AddSeconds(20));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.equipment.cache.saved")
                && !source.CacheWritePending, TimeSpan.FromSeconds(3)));
            Check(!source.CacheWriteFailed && source.CacheWritable
                && parts.OpenRetainerEquipment(1).Load().Single().CapturedAt == at.AddSeconds(2));
        }));
        test("Confirmed equipment membership survives background save and reload without resurrecting a retired owner", () => InDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var old = parts.OpenRetainerEquipment(1);
            old.Save([Sample(at.AddDays(-1)), Sample(at.AddDays(-1), 56)]);
            ulong? capturedOwner = null;
            var trace = new DiagnosticTrace();
            using var source = new RetainerEquipmentSource(trace, parts,
                time => capturedOwner is { } owner ? Sample(time, owner) : null);
            source.SwitchScope(1);
            var roster = new RetainerRosterSnapshot(at,
                [new(55, "更名", new(16, 50)), new(57, "新成员", new(16, 50))]);
            source.RetainOwners(roster, at);
            Check(source.Find(55) is not null && source.Find(56) is null && source.CacheWritePending);
            source.Tick(at.AddSeconds(3));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.equipment.cache.saved")
                && !source.CacheWritePending, TimeSpan.FromSeconds(3)));
            old.Save([Sample(at.AddSeconds(4), 56)]);
            source.SwitchScope(2);
            source.SwitchScope(1);
            Check(source.CachedOwners == 1 && source.Find(55)?.CapturedAt == at.AddDays(-1)
                && source.Find(56) is null && !source.CacheWritePending);

            capturedOwner = 57;
            var context = new RetainerObservation(roster, 57, 2, false);
            source.Refresh(at.AddSeconds(5), context, () => context);
            source.Refresh(at.AddSeconds(7), context, () => context);
            Check(source.Find(57) is not null && source.CachedOwners == 2 && source.CacheWritePending);
            source.Tick(at.AddSeconds(10));
            Check(SpinWait.SpinUntil(() => trace.Events.Count(x => x == "inventory.retainer.equipment.cache.saved") == 2
                && !source.CacheWritePending, TimeSpan.FromSeconds(3)));
            Check(parts.OpenRetainerEquipment(1).Load().Select(x => x.Token).SequenceEqual([55ul, 57ul]));
        }));
        test("Equipment diagnostics distinguish corrupt history accepted samples pending writes and a reset scope", () => InDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var path = parts.OpenRetainerEquipment(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{");
            var trace = new DiagnosticTrace();
            using var source = new RetainerEquipmentSource(trace, parts, time => Sample(time));
            source.SwitchScope(1);
            Check(source.CacheLoadFailure is { Code: RetainerCacheFailureCode.InvalidJson, RequiresReset: true }
                && source.CacheWritable && !source.CacheWritePending && !source.CacheRecoveredOnLoad);
            source.Refresh(at, Context(at), () => Context(at));
            source.Refresh(at.AddSeconds(2), Context(at), () => Context(at));
            Check(source.Stage == "accepted" && source.CacheWritePending && source.Find(55) is not null);
            source.Tick(at.AddSeconds(5));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.equipment.cache.saved")
                && !source.CacheWritePending, TimeSpan.FromSeconds(3)));
            Check(parts.OpenRetainerEquipment(1).Load().Count == 1
                && trace.Details.Contains("reason=InvalidJson;rebuild=True"));
            source.SwitchScope(2);
            Check(source.CacheLoadFailure is null && !source.CacheRecoveredOnLoad && !source.CacheWritePending
                && source.CachedOwners == 0);
        }));
        test("Equipment schema upgrade runs without opening the equipment window and backup recovery is explicit", () => InDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow.AddDays(-1);
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenRetainerEquipment(1);
            store.Save([Sample(at)]);
            var document = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            document["schema"] = 1;
            document.AsObject().Remove("membership");
            File.WriteAllText(store.FilePath + ".bak", document.ToJsonString());
            File.WriteAllText(store.FilePath, "{");
            var trace = new DiagnosticTrace();
            using var source = new RetainerEquipmentSource(trace, parts, _ => null);
            source.SwitchScope(1);
            Check(source.CacheRecoveredOnLoad && source.CacheLoadFailure is null && source.CacheWritePending
                && source.Find(55)?.CapturedAt == at);
            source.Tick(DateTimeOffset.UtcNow.AddSeconds(3));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.equipment.cache.saved")
                && !source.CacheWritePending, TimeSpan.FromSeconds(3)));
            var restored = parts.OpenRetainerEquipment(1);
            Check(restored.Load().Single().CapturedAt == at && !restored.RequiresUpgrade);
        }));
        test("Equipment source persists only after stable owner samples and restores history in the same scope", () => InDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var trace = new DiagnosticTrace();
            var parts = new CharacterDataPartition(root);
            using var source = new RetainerEquipmentSource(trace, parts, time => Sample(time));
            source.SwitchScope(1);
            source.Refresh(at, Context(at), () => Context(at));
            source.Refresh(at.AddSeconds(1), Context(at), () => Context(at));
            Check(source.Find(55) is null);
            source.Refresh(at.AddSeconds(2), Context(at), () => Context(at));
            Check(source.Find(55)?.Gathering == 200);
            source.Tick(at.AddSeconds(5));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.equipment.cache.saved"), TimeSpan.FromSeconds(3)));
            source.SwitchScope(2);
            Check(source.Find(55) is null);
            source.SwitchScope(1);
            Check(source.Find(55)?.Gathering == 200);
        }));
        test("Equipment source rejects late owner results and resets stability when the summoned object changes", () => InDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            using var source = new RetainerEquipmentSource(new(), parts, time => Sample(time));
            source.SwitchScope(1);
            source.Refresh(at, Context(at), () => Context(at, 56));
            source.Refresh(at.AddSeconds(2), Context(at), () => Context(at));
            Check(source.Find(55) is null);
            source.Refresh(at.AddSeconds(4), Context(at, obj: 2), () => Context(at, obj: 2));
            Check(source.Find(55) is null);
            source.Refresh(at.AddSeconds(6), Context(at, obj: 2), () => Context(at, obj: 2));
            Check(source.Find(55) is not null);
            source.ForgetCurrentCache();
            Check(source.Find(55) is null);
        }));
    }
    private static void InDirectory(Action<string> action)
    {
        var directory = Path.Combine(Path.GetTempPath(), "af-equipment-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            action(directory);
        }
        finally { Directory.Delete(directory, true); }
    }
}
