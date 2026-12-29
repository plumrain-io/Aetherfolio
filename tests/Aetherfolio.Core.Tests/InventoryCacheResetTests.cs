using Aetherfolio.Core;

static class InventoryCacheResetTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Cache reset assertion failed.");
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
        throw new Exception("Expected reset rejection.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Invalid generation metadata never permits automatic rebuild in any inventory cache", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var inventory = parts.OpenInventory(1);
            var retainers = parts.OpenRetainers(1);
            var roster = parts.OpenRetainerRoster(1);
            var saddle = parts.OpenSaddlebags(1);
            var market = parts.OpenRetainerMarket(1);
            var equipment = parts.OpenRetainerEquipment(1);
            var stores = new (string Path, Action Load, Action Save, Func<bool> CanRebuild)[]
            {
                (inventory.FilePath, () => inventory.Load(), () => inventory.Save(CharacterInventoryCacheTests.Sample(at: at)),
                    () => inventory.CanRebuildAfterLoadFailure),
                (retainers.FilePath, () => retainers.Load(), () => retainers.Save([RetainerInventoryTests.Sample(at: at)]),
                    () => retainers.LastLoadFailure?.RequiresReset == true),
                (roster.FilePath, () => roster.Load(), () => roster.Save(new(at, [new(55, "测试")])),
                    () => roster.CanRebuildAfterLoadFailure),
                (saddle.FilePath, () => saddle.Load(), () => saddle.Save([]), () => saddle.CanRebuildAfterLoadFailure),
                (market.FilePath, () => market.Load(), () => market.Save([RetainerMarketTests.Sample(at)]),
                    () => market.LastLoadFailure?.RequiresReset == true),
                (equipment.FilePath, () => equipment.Load(), () => equipment.Save([RetainerEquipmentTests.Sample(at)]),
                    () => equipment.CanRebuildAfterLoadFailure)
            };
            foreach (var store in stores)
            {
                store.Save();
                var original = File.ReadAllText(store.Path);
                var damaged = System.Text.Json.Nodes.JsonNode.Parse(original)!;
                damaged["generation"] = "invalid";
                foreach (var useBackup in new[] { false, true })
                {
                    File.WriteAllText(store.Path, original);
                    File.WriteAllText(store.Path + ".bak", original);
                    File.WriteAllText(store.Path + (useBackup ? ".bak" : ""), damaged.ToJsonString());
                    var before = File.ReadAllText(store.Path);
                    var backup = File.ReadAllText(store.Path + ".bak");
                    Reject<InvalidOperationException>(store.Load);
                    Check(!store.CanRebuild());
                    Reject<InvalidOperationException>(store.Save);
                    Check(File.ReadAllText(store.Path) == before && File.ReadAllText(store.Path + ".bak") == backup);
                }
            }
        }));
        test("All six collection caches protect foreign scope in either primary or backup on load and late save", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var inventory = parts.OpenInventory(1);
            var retainers = parts.OpenRetainers(1);
            var roster = parts.OpenRetainerRoster(1);
            var saddle = parts.OpenSaddlebags(1);
            var market = parts.OpenRetainerMarket(1);
            var equipment = parts.OpenRetainerEquipment(1);
            var stores = new (string Path, Action Load, Action Save)[]
            {
                (inventory.FilePath, () => inventory.Load(), () => inventory.Save(CharacterInventoryCacheTests.Sample(at: at))),
                (retainers.FilePath, () => retainers.Load(), () => retainers.Save([RetainerInventoryTests.Sample(at: at)])),
                (roster.FilePath, () => roster.Load(), () => roster.Save(new(at, [new(55, "测试")]))),
                (saddle.FilePath, () => saddle.Load(), () => saddle.Save([])),
                (market.FilePath, () => market.Load(), () => market.Save([RetainerMarketTests.Sample(at)])),
                (equipment.FilePath, () => equipment.Load(), () => equipment.Save([RetainerEquipmentTests.Sample(at)]))
            };
            foreach (var store in stores)
            {
                store.Save();
                var original = File.ReadAllText(store.Path);
                var foreign = System.Text.Json.Nodes.JsonNode.Parse(original)!;
                foreign["scope"] = "another-character";
                foreach (var useBackup in new[] { false, true })
                {
                    File.WriteAllText(store.Path, original);
                    File.WriteAllText(store.Path + ".bak", original);
                    store.Load();
                    // 已读过正确文件的旧实例也必须在写入时重验，而不能只在首次加载检查。
                    File.WriteAllText(store.Path + (useBackup ? ".bak" : ""), foreign.ToJsonString());
                    var before = File.ReadAllText(store.Path);
                    var backup = File.ReadAllText(store.Path + ".bak");
                    Reject<InventoryCacheScopeMismatchException>(store.Load);
                    Reject<InventoryCacheScopeMismatchException>(store.Save);
                    Check(File.ReadAllText(store.Path) == before && File.ReadAllText(store.Path + ".bak") == backup);
                }
            }
        }));
        test("Explicit cache reset deletes only current character collection files and backups while keeping personal data settings and other characters", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var sample = CharacterInventoryCacheTests.Sample();
            var current = parts.OpenInventory(1);
            current.Save(sample);
            current.Save(sample);
            var retainers = parts.OpenRetainers(1);
            retainers.Save([RetainerInventoryTests.Sample()]);
            retainers.Save(retainers.Load());
            var roster = parts.OpenRetainerRoster(1);
            roster.Save(new(DateTimeOffset.UtcNow, [new(55, "测试")]));
            roster.Save(roster.Load()!);
            var saddle = parts.OpenSaddlebags(1);
            saddle.Save([]);
            saddle.Save([]);
            var at = DateTimeOffset.UtcNow;
            var market = parts.OpenRetainerMarket(1);
            market.Save([RetainerMarketTests.Sample(at)]);
            market.Save(market.Load());
            var equipment = parts.OpenRetainerEquipment(1);
            equipment.Save([RetainerEquipmentTests.Sample(at)]);
            equipment.Save(equipment.LoadState()!);
            var personal = Path.Combine(Path.GetDirectoryName(current.FilePath)!, "personal-data.json");
            File.WriteAllText(personal, "keep personal data");
            var settings = Path.Combine(root, "developer-api.json");
            File.WriteAllText(settings, "keep settings");
            var key = File.ReadAllBytes(Path.Combine(root, "character-partition.key"));
            var other = parts.OpenInventory(2);
            other.Save(sample);
            other.Save(sample);
            var otherRetainers = parts.OpenRetainers(2);
            otherRetainers.Save([RetainerInventoryTests.Sample()]);
            otherRetainers.Save(otherRetainers.Load());
            var otherRoster = parts.OpenRetainerRoster(2);
            otherRoster.Save(new(DateTimeOffset.UtcNow, [new(55, "其他角色雇员")]));
            otherRoster.Save(otherRoster.Load()!);
            var otherSaddle = parts.OpenSaddlebags(2);
            otherSaddle.Save([]);
            otherSaddle.Save([]);
            var otherMarket = parts.OpenRetainerMarket(2);
            otherMarket.Save([RetainerMarketTests.Sample(DateTimeOffset.UtcNow)]);
            otherMarket.Save(otherMarket.Load());
            var otherEquipment = parts.OpenRetainerEquipment(2);
            otherEquipment.Save([RetainerEquipmentTests.Sample(DateTimeOffset.UtcNow)]);
            otherEquipment.Save(otherEquipment.LoadState()!);
            var files = new[]
            {
                current.FilePath,
                retainers.FilePath,
                roster.FilePath,
                saddle.FilePath,
                market.FilePath,
                equipment.FilePath
            };
            var otherFiles = new[]
            {
                other.FilePath,
                otherRetainers.FilePath,
                otherRoster.FilePath,
                otherSaddle.FilePath,
                otherMarket.FilePath,
                otherEquipment.FilePath
            };
            Check(files.All(x => File.Exists(x) && File.Exists(x + ".bak")));
            Check(otherFiles.All(x => File.Exists(x) && File.Exists(x + ".bak")));
            Check(parts.ClearInventoryCaches(1) == 6);
            Check(files.All(x => !File.Exists(x) && !File.Exists(x + ".bak") && File.Exists(x + ".generation")));
            Check(File.ReadAllText(personal) == "keep personal data" && File.ReadAllText(settings) == "keep settings"
                && key.SequenceEqual(File.ReadAllBytes(Path.Combine(root, "character-partition.key"))));
            Check(parts.OpenInventory(1).Load() is null && parts.OpenRetainers(1).Load().Count == 0
                && parts.OpenRetainerRoster(1).Load() is null && parts.OpenSaddlebags(1).Load().Count == 0
                && parts.OpenRetainerMarket(1).Load().Count == 0 && parts.OpenRetainerEquipment(1).Load().Count == 0);
            Check(otherFiles.All(x => File.Exists(x) && File.Exists(x + ".bak")));
            Check(parts.OpenInventory(2).Load()!.SameContents(sample)
                && parts.OpenRetainers(2).Load().Single().Token == 55
                && parts.OpenRetainerRoster(2).Load()!.Entries.Single().Name == "其他角色雇员"
                && parts.OpenSaddlebags(2).Load().Count == 0
                && parts.OpenRetainerMarket(2).Load().Single().Token == 55
                && parts.OpenRetainerEquipment(2).Load().Single().Token == 55);
            Reject<InvalidOperationException>(() => parts.ClearInventoryCaches(0));
        }));
        test("Cache reset rejects old instance late writes and allows newly opened stores to rebuild in the new generation", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var old = parts.OpenInventory(1);
            old.Save(CharacterInventoryCacheTests.Sample());
            var retainer = parts.OpenRetainers(1);
            var roster = parts.OpenRetainerRoster(1);
            var saddle = parts.OpenSaddlebags(1);
            parts.ClearInventoryCaches(1);
            Reject<InvalidOperationException>(() => old.Save(CharacterInventoryCacheTests.Sample(9)));
            Reject<InvalidOperationException>(() => old.Load());
            Reject<InvalidOperationException>(() => retainer.Save([RetainerInventoryTests.Sample()]));
            Reject<InvalidOperationException>(() => roster.Save(new(DateTimeOffset.UtcNow, [new(55, null)])));
            Reject<InvalidOperationException>(() => saddle.Save([]));
            // 代次与时钟无关，采样时钟回拨也不能让旧实例复活或阻断新实例重建。
            var fresh = CharacterInventoryCacheTests.Sample(12, DateTimeOffset.UnixEpoch.AddDays(10));
            parts.OpenInventory(1).Save(fresh);
            Check(parts.OpenInventory(1).Load()!.SameContents(fresh));
            parts.ClearInventoryCaches(1);
            Check(parts.OpenInventory(1).Load() is null);
        }));
        test("Restoring an old main file or backup after reset cannot resurrect a previous generation", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var cache = parts.OpenInventory(1);
            cache.Save(CharacterInventoryCacheTests.Sample());
            var oldBytes = File.ReadAllBytes(cache.FilePath);
            parts.ClearInventoryCaches(1);
            File.WriteAllBytes(cache.FilePath, oldBytes);
            File.WriteAllBytes(cache.FilePath + ".bak", oldBytes);
            Check(parts.OpenInventory(1).Load() is null);
            parts.OpenInventory(1).Save(CharacterInventoryCacheTests.Sample(19));
            Check(parts.OpenInventory(1).Load()!.HistoricalCounts().GetCount(new(10, true)).Quantity == 19);
        }));
        test("Explicit reset can remove corrupt future schema and malformed generation while ordinary writes stay protected", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var path = parts.OpenInventory(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{\"schema\":2}");
            File.WriteAllText(path + ".bak", "{\"schema\":3}");
            Reject<UnsupportedSchemaVersionException>(() => parts.OpenInventory(1).Save(CharacterInventoryCacheTests.Sample()));
            parts.ClearInventoryCaches(1);
            Check(parts.OpenInventory(1).Load() is null);
            File.WriteAllText(path + ".generation", "corrupt");
            Reject<InvalidDataException>(() => parts.OpenInventory(1));
            parts.ClearInventoryCaches(1);
            Check(parts.OpenInventory(1).Load() is null);
        }));
        test("Reset lock conflict reports partial failure keeps locked file and allows an explicit retry", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var cache = parts.OpenInventory(1);
            cache.Save(CharacterInventoryCacheTests.Sample());
            var retainer = parts.OpenRetainers(1);
            retainer.Save([RetainerInventoryTests.Sample()]);
            using (var held = new FileStream(cache.FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                try
                {
                    parts.ClearInventoryCaches(1);
                    throw new Exception("Expected partial reset failure.");
                }
                catch (InventoryCacheResetException ex)
                {
                    Check(ex.ResetFiles == 5 && ex.FailedFiles == 1 && ex.InnerExceptions.Count == 1);
                }
                Check(File.Exists(cache.FilePath) && !File.Exists(retainer.FilePath));
            }
            parts.ClearInventoryCaches(1);
            Check(parts.OpenInventory(1).Load() is null && parts.OpenRetainers(1).Load().Count == 0);
        }));
        test("Cache maintenance command only selects confirmation entry and rejects confirmation arguments and disabled actions", () =>
        {
            var parser = new CommandParser();
            Check(parser.Parse("CLEARCACHE").Action == CommandAction.ClearCache);
            Check(parser.Parse("clearcache confirm").Action == CommandAction.Invalid
                && parser.Parse("clearcache ../other").Action == CommandAction.Invalid);
            Check(new CommandParser([CommandAction.Settings]).Parse("clearcache").Action == CommandAction.Invalid);
        });
    }
    private static void WithDirectory(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-cache-reset-" + Guid.NewGuid().ToString("N"));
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
