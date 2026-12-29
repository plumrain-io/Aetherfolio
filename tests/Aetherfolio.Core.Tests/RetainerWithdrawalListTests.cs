using Aetherfolio.Core;

static class RetainerWithdrawalListTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Withdrawal list assertion failed.");
    }

    private static void WithPartition(Action<CharacterDataPartition> test)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-withdrawal-list-" + Guid.NewGuid().ToString("N"));
        try
        {
            test(new(root));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    public static void Register(Action<string, Action> test)
    {
        test("Withdrawal list merges exact qualities without mutating source lists or execution requests", () =>
        {
            RetainerWithdrawalItem[] original = [new(10, 2), new(10, 3, true)];
            var execution = new RetainerWithdrawal(original);
            var merged = RetainerWithdrawalList.Merge(original, [new(10, 4), new(20, 1)]);
            Check(merged.SequenceEqual([new RetainerWithdrawalItem(10, 6), new(10, 3, true), new(20, 1)]));
            Check(original[0].Quantity == 2 && execution.Remaining[new(10)] == 2);
            original[0] = new(99, 1);
            Check(merged[0].ItemId == 10 && execution.Remaining[new(10)] == 2);
        });
        test("Withdrawal list rejects combined entry and quantity overflow atomically and supports clearing", () =>
        {
            var original = RetainerWithdrawalList.Validate(Enumerable.Range(100, 200).Select(id => new RetainerWithdrawalItem((uint)id, 1)));
            var rejected = false;
            try
            {
                RetainerWithdrawalList.Merge(original, [new(999, 1)]);
            }
            catch (ArgumentException) { rejected = true; }
            Check(rejected && original.Count == 200 && original.All(x => x.Quantity == 1));
            rejected = false;
            try
            {
                RetainerWithdrawalList.Merge([new(10, 999999)], [new(10, 1)]);
            }
            catch (ArgumentException) { rejected = true; }
            Check(rejected && RetainerWithdrawalList.Validate([]).Count == 0);
        });
        test("Withdrawal list persists by character and survives inventory cache reset without storing execution state", () => WithPartition(parts =>
        {
            var first = parts.OpenRetainerWithdrawalList(1);
            first.Save([new(10, 5), new(10, 2, true)]);
            parts.OpenRetainerWithdrawalList(2).Save([new(20, 4)]);
            parts.ClearInventoryCaches(1);
            Check(first.Load().Items.SequenceEqual([new RetainerWithdrawalItem(10, 5), new(10, 2, true)]));
            Check(parts.OpenRetainerWithdrawalList(2).Load().Items.Single() == new RetainerWithdrawalItem(20, 4));
            var json = File.ReadAllText(first.FilePath);
            Check(!json.Contains("Pending") && !json.Contains("Slot") && !json.Contains("Owner"));
            first.Save([]);
            Check(first.Load().Items.Count == 0);
        }));
        test("Withdrawal list protects future schemas and foreign partitions against load and save", () => WithPartition(parts =>
        {
            var first = parts.OpenRetainerWithdrawalList(1);
            var second = parts.OpenRetainerWithdrawalList(2);
            first.Save([new(10, 2)]);
            second.Save([new(20, 3)]);
            var current = File.ReadAllText(first.FilePath);
            var future = current.Replace("\"schemaVersion\":1", "\"schemaVersion\":99");
            File.WriteAllText(first.BackupPath, future);
            var rejected = false;
            try
            {
                first.Save([]);
            }
            catch (UnsupportedViewSchemaException) { rejected = true; }
            Check(rejected && File.ReadAllText(first.FilePath) == current && File.ReadAllText(first.BackupPath) == future);
            File.Delete(first.BackupPath);
            var foreign = File.ReadAllText(second.FilePath);
            File.WriteAllText(first.FilePath, foreign);
            rejected = false;
            try
            {
                first.Load();
            }
            catch (ViewStateScopeException) { rejected = true; }
            Check(rejected && File.ReadAllText(first.FilePath) == foreign);
        }));
        test("Withdrawal list restores a valid backup after corruption and preserves the backup during repair", () => WithPartition(parts =>
        {
            var store = parts.OpenRetainerWithdrawalList(1);
            store.Save([new(10, 2)]);
            store.Save([new(10, 5)]);
            var backup = File.ReadAllText(store.BackupPath);
            File.WriteAllText(store.FilePath, "{broken");
            var restored = store.Load();
            Check(restored.RecoveredFromBackup && restored.Items.Single().Quantity == 2);
            store.Save([new(10, 7)]);
            Check(store.Load().Items.Single().Quantity == 7 && File.ReadAllText(store.BackupPath) == backup);
        }));
        test("Checklist retrieval uses the latest per-owner quantities across rules and keeps qualities distinct", () =>
        {
            var checklist = new InventoryOrganizationChecklist();
            var now = DateTimeOffset.UtcNow;
            InventoryOptimizationRow Row(params StorageLocation[] locations) => new(new(10, "Item", "Material", true),
                new(10), locations.Sum(x => x.Quantity), locations.Length, 0, 0, 0, false, 0,
                locations, new(null, null, null, null, false), null, 2, null, null);
            StorageLocation Location(int owner, long quantity, bool hq = false, string source = "retainer")
                => new(source, owner, 10000, 0, quantity, new(10, hq), DataQuality.Stale, SlotPositionKind.Display);
            Check(checklist.Add(Row(Location(1, 9), Location(2, 4)), new(), [], now));
            Check(checklist.Add(Row(Location(1, 6), Location(0, 100, source: "current")),
                new(Rule: InventoryOptimizationRule.SmallStacks), [], now.AddSeconds(1)));
            Check(checklist.Add(Row(Location(1, 3, true)) with
            {
                Key = new(10, true)
            }, new(), [], now.AddSeconds(1)));
            Check(checklist.Add(Row(Location(1, 50)), new(Rule: InventoryOptimizationRule.Distributed), [], now.AddSeconds(2)));
            checklist.Entries.Last().Completed = true;
            var items = RetainerWithdrawalList.FromChecklist(checklist.Entries).ToDictionary(x => x.Key, x => x.Quantity);
            Check(items.Count == 2 && items[new(10)] == 10 && items[new(10, true)] == 3);
            var first = checklist.Entries[0];
            first.Specify(2, new("current"), new("retainer", 2));
            Check(RetainerWithdrawalList.FromChecklist(checklist.Entries).Single(x => !x.Key.IsHQ).Quantity == 2);
            first.Specify(8, new("current"), new("retainer", 2));
            Check(RetainerWithdrawalList.FromChecklist(checklist.Entries).Single(x => !x.Key.IsHQ).Quantity == 4);
            first.Specify(2, new("retainer", 1), new("retainer", 2));
            Check(RetainerWithdrawalList.FromChecklist(checklist.Entries).Single().Key.IsHQ);
            checklist.Entries[1].Specify(2, new("current"), new("retainer", 1));
            try
            {
                RetainerWithdrawalList.FromChecklist(checklist.Entries);
                throw new Exception("Conflicting origins accepted.");
            }
            catch (ArgumentException) { }
            foreach (var entry in checklist.Entries)
                entry.Completed = true;
            Check(RetainerWithdrawalList.FromChecklist(checklist.Entries).Count == 0);
        });
        test("Withdrawal list rejects malformed persisted keys quantities and duplicate fields", () => WithPartition(parts =>
        {
            var store = parts.OpenRetainerWithdrawalList(1);
            store.Save([new(10, 2)]);
            var original = File.ReadAllText(store.FilePath);
            foreach (var malformed in new[]
            {
                original.Replace("10:nq", "010:nq"),
                original.Replace("10:nq", "10:any"),
                original.Replace("\"10:nq\":2", "\"10:nq\":0"),
                original.Replace("\"10:nq\":2", "\"10:nq\":2,\"10:nq\":3")
            })
            {
                Check(malformed != original);
                File.WriteAllText(store.FilePath, malformed);
                var rejected = false;
                try
                {
                    store.Load();
                }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected && File.ReadAllText(store.FilePath) == malformed);
            }
        }));
    }
}
