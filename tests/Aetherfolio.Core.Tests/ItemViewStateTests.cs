using System.Text.Json;
using System.Text.Json.Nodes;

using Aetherfolio.Core;

static class ItemViewStateTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item view assertion failed.");
    }
    private static void Reject<T>(Action run) where T : Exception
    {
        try
        {
            run();
        }
        catch (T)
        {
            return;
        }
        throw new Exception("Expected " + typeof(T).Name);
    }
    private static void WithStore(Action<CharacterDataPartition, ItemViewStateStore> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-item-view-" + Guid.NewGuid().ToString("N"));
        try
        {
            var partitions = new CharacterDataPartition(root);
            run(partitions, partitions.OpenItemView(1));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
    private static JsonObject Document(ItemViewStateStore store) => JsonNode.Parse(File.ReadAllText(store.FilePath))!.AsObject();
    public static void Register(Action<string, Action> test)
    {
        test("Item view optional page cursor roundtrips separately from named filter conditions", () => WithStore((_, store) =>
        {
            var query = new ItemBrowseQuery("灵银", ItemBrowseScope.Catalog, Page: 7, OwnedOnly: true);
            var filter = ItemBrowseFilter.FromQuery(query);
            var cursor = ItemViewPageCursor.Capture(query);
            store.Save(filter, cursor);
            var loaded = store.Load();
            Check(loaded.Filter == filter && loaded.Cursor == cursor && ItemViewPageCursor.Restore(loaded.Cursor, query) == 7);
            Check(!Document(store)["filter"]!.AsObject().ContainsKey("page") && loaded.Filter!.ToQuery().Page == 0);
            store.Save(filter);
            Check(store.Load().Cursor is null && !Document(store).ContainsKey("cursor"));
        }));
        test("Item view page cursor binds scope query ownership page size and held-only conditions", () =>
        {
            var query = new ItemBrowseQuery("10", ItemBrowseScope.Catalog, Page: 6, OwnedOnly: true);
            var cursor = ItemViewPageCursor.Capture(query);
            Check(ItemViewPageCursor.Restore(cursor, query with
            {
                Page = 0,
                Options = new()
            }) == 6);
            foreach (var changed in new[]
            {
                query with { Text = "20" }, query with { Scope = ItemBrowseScope.Inventory },
                query with { Tag = "tag" }, query with { Category = "category" },
                query with { Quality = ItemQualityFilter.Hq }, query with { Sort = ItemBrowseSort.Name },
                query with { Source = InventorySourceFilter.Retainers }, query with { ReverseSort = true },
                query with { OwnedOnly = false }, query with { Owner = 1 }, query with { PageSize = 60 },
                query with { Options = new(MinItemLevel: 10) }
            })
                Check(ItemViewPageCursor.Restore(cursor, changed) == 0);
            Check(ItemViewPageCursor.Capture(query with { Owner = 1 }) is null);
        });
        test("Item view invalid optional cursor leaves valid filter readable and cannot be saved", () => WithStore((_, store) =>
        {
            var query = new ItemBrowseQuery("safe", Page: 3);
            var cursor = ItemViewPageCursor.Capture(query)!;
            store.Save(ItemBrowseFilter.FromQuery(query), cursor);
            var original = File.ReadAllText(store.FilePath);
            foreach (var invalid in new[]
            {
                cursor with { Page = -1 }, cursor with { Page = ViewPageCursor.MaximumPage + 1 },
                cursor with { PageSize = 0 }, cursor with { PageSize = 101 },
                cursor with { QueryKey = "invalid" }, cursor with { QueryKey = new string('G', 64) }
            })
            {
                Reject<InvalidDataException>(() => store.Save(new("changed"), invalid));
                Check(File.ReadAllText(store.FilePath) == original);
                var doc = JsonNode.Parse(original)!.AsObject();
                doc["cursor"] = JsonSerializer.SerializeToNode(invalid, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                File.WriteAllText(store.FilePath, doc.ToJsonString());
                Check(store.Load().Filter!.Text == "safe" && store.Load().Cursor is null);
                File.WriteAllText(store.FilePath, original);
            }
        }));
        test("Item view backup recovery keeps the cursor paired with its own saved conditions", () => WithStore((_, store) =>
        {
            var first = new ItemBrowseQuery("first", Page: 4);
            var second = new ItemBrowseQuery("second", Page: 2);
            store.Save(ItemBrowseFilter.FromQuery(first), ItemViewPageCursor.Capture(first));
            store.Save(ItemBrowseFilter.FromQuery(second), ItemViewPageCursor.Capture(second));
            var backup = File.ReadAllBytes(store.BackupPath);
            File.WriteAllText(store.FilePath, "{");
            var loaded = store.Load();
            Check(loaded.RecoveredFromBackup && loaded.Filter!.Text == "first");
            Check(ItemViewPageCursor.Restore(loaded.Cursor, first) == 4
                && ItemViewPageCursor.Restore(loaded.Cursor, second) == 0);
            store.Save(ItemBrowseFilter.FromQuery(second), ItemViewPageCursor.Capture(second));
            Check(File.ReadAllBytes(store.BackupPath).SequenceEqual(backup)
                && ItemViewPageCursor.Restore(store.Load().Cursor, second) == 2);
        }));
        test("Item view roundtrip preserves all lightweight conditions and string enums", () => WithStore((_, store) =>
        {
            var filter = new ItemBrowseFilter("灵银块.*HQ", ItemBrowseScope.Catalog, "金属", "手工标签",
                ItemQualityFilter.Hq, ItemPolicyFilter.Protected, ItemBrowseSort.Quantity, InventorySourceFilter.All,
                10000, 2, 99, DataQuality.Stale, true,
                new(10, 90, 20, 999, true, false, true, false, true, 1, 5, true), true, 4);
            store.Save(filter);
            Check(store.Load().Filter == filter);
            var doc = Document(store);
            Check(doc["filter"]!["scope"]!.GetValue<string>() == "Catalog"
                && doc["filter"]!["quality"]!.GetValue<string>() == "Hq"
                && new FileInfo(store.FilePath).Length <= ItemViewStateStore.MaximumBytes);
        }));
        test("Item view excludes session owner page selection and result data", () => WithStore((_, store) =>
        {
            var query = new ItemBrowseQuery("test", Page: 8, PageSize: 200, Owner: 10, OwnedOnly: true);
            store.Save(ItemBrowseFilter.FromQuery(query));
            var fields = Document(store)["filter"]!.AsObject();
            foreach (var name in new[] { "owner", "page", "pageSize", "ownedOnly", "selected", "rows", "catalog" })
                Check(!fields.ContainsKey(name));
            var restored = store.Load().Filter!.ToQuery();
            Check(restored.Owner == 0 && restored.Page == 0 && !restored.OwnedOnly);
        }));
        test("Item view is role partitioned and inventory cleanup preserves view and personal data", () => WithStore((parts, first) =>
        {
            var second = parts.OpenItemView(2);
            first.Save(new("角色一"));
            second.Save(new("角色二"));
            var personal = parts.OpenCurrent(1);
            personal.Save(new()
            {
                TagDefinitions = [new(Guid.NewGuid(), "保留")]
            });
            var before = File.ReadAllText(personal.FilePath);
            parts.ClearInventoryCaches(1);
            Check(first.FilePath != second.FilePath && first.Load().Filter!.Text == "角色一"
                && second.Load().Filter!.Text == "角色二" && File.ReadAllText(personal.FilePath) == before);
        }));
        test("Malformed item view primary metadata and missing filter recover independent backup", () => WithStore((_, store) =>
        {
            store.Save(new("backup"));
            var original = File.ReadAllText(store.FilePath);
            foreach (var field in new[] { "\"bad\"", "null", "true", "1.5" })
            {
                File.WriteAllText(store.BackupPath, original);
                var doc = JsonNode.Parse(original)!.AsObject();
                doc["schemaVersion"] = JsonNode.Parse(field);
                File.WriteAllText(store.FilePath, doc.ToJsonString());
                var loaded = store.Load();
                Check(loaded.RecoveredFromBackup && loaded.Filter!.Text == "backup");
            }
            var missing = JsonNode.Parse(original)!.AsObject();
            missing.Remove("filter");
            File.WriteAllText(store.FilePath, missing.ToJsonString());
            Check(store.Load().RecoveredFromBackup);
            File.WriteAllText(store.FilePath, "{");
            Check(store.Load().RecoveredFromBackup);
            store.Save(new("repaired"));
            Check(store.Load().Filter!.Text == "repaired");
        }));
        test("Item view future schema in primary or backup cannot fall back or be overwritten", () => WithStore((_, store) =>
        {
            store.Save(new("safe"));
            var original = File.ReadAllText(store.FilePath);
            foreach (var suffix in new[] { "", ".bak" })
                foreach (var metadata in new[] { "\"schemaVersion\":2", "\"schemaVersion\":1,\"SchemaVersion\":2",
                    "\"SchemaVersion\":2,\"schemaVersion\":1" })
                {
                    File.WriteAllText(store.FilePath, original);
                    File.WriteAllText(store.BackupPath, original);
                    var future = original.Replace("\"schemaVersion\":1", metadata);
                    File.WriteAllText(store.FilePath + suffix, future);
                    Reject<UnsupportedViewSchemaException>(() => store.Load());
                    Reject<UnsupportedViewSchemaException>(() => store.Save(new("unsafe")));
                    Check(File.ReadAllText(store.FilePath + suffix) == future);
                }
        }));
        test("Item view foreign scope protects primary and backup including duplicate metadata", () => WithStore((_, store) =>
        {
            store.Save(new("safe"));
            var original = File.ReadAllText(store.FilePath);
            foreach (var suffix in new[] { "", ".bak" })
            {
                File.WriteAllText(store.FilePath, original);
                File.WriteAllText(store.BackupPath, original);
                var foreign = original.Replace("\"schemaVersion\":1", "\"Scope\":\"foreign\",\"schemaVersion\":1");
                File.WriteAllText(store.FilePath + suffix, foreign);
                Reject<ViewStateScopeException>(() => store.Load());
                Reject<ViewStateScopeException>(() => store.Save(new("unsafe")));
                Check(File.ReadAllText(store.FilePath + suffix) == foreign);
            }
        }));
        test("Item view validates enum bounds text and equipment ranges before touching disk", () => WithStore((_, store) =>
        {
            store.Save(new("safe"));
            var before = File.ReadAllText(store.FilePath);
            foreach (var filter in new ItemBrowseFilter[] { new(Scope: (ItemBrowseScope)99), new(Quality: (ItemQualityFilter)99),
                new(Policy: (ItemPolicyFilter)99), new(Sort: (ItemBrowseSort)99), new(Source: (InventorySourceFilter)99),
                new(Status: (DataQuality)99), new(Text: new('x', 513)), new(Category: new('x', 257)), new(Tag: new('x', 65)),
                new(MinQuantity: -1), new(MinQuantity: 5, MaxQuantity: 4), new(Options: new(MinLevel: -1)),
                new(Options: new(MinItemLevel: 20, MaxItemLevel: 10)), new(Options: new(MaxMateriaSlots: 6)),
                new(Options: new(MinMateriaSlots: 4, MaxMateriaSlots: 2)) })
                Reject<InvalidDataException>(() => store.Save(filter));
            Check(File.ReadAllText(store.FilePath) == before && !File.Exists(store.BackupPath));
        }));
        test("Item view rejects invalid enum encodings and duplicate or array fields", () => WithStore((_, store) =>
        {
            store.Save(new("safe"));
            var original = File.ReadAllText(store.FilePath);
            foreach (var value in new[] { "\"FutureScope\"", "100" })
            {
                File.WriteAllText(store.FilePath, original.Replace("\"scope\":\"Inventory\"", "\"scope\":" + value));
                Reject<JsonException>(() => store.Load());
            }
            foreach (var extra in new[] { "\"FILTER\":{},", "\"unexpected\":[]," })
            {
                File.WriteAllText(store.FilePath, original.Insert(1, extra));
                Reject<InvalidDataException>(() => store.Load());
            }
        }));
        test("Item view oversized files cannot be recovered then overwritten", () => WithStore((_, store) =>
        {
            store.Save(new("backup"));
            File.Copy(store.FilePath, store.BackupPath);
            var oversized = new string(' ', ItemViewStateStore.MaximumBytes + 1);
            foreach (var suffix in new[] { "", ".bak" })
            {
                store.Save(new("backup"));
                File.WriteAllText(store.FilePath + suffix, oversized);
                Reject<IOException>(() => store.Load());
                Reject<IOException>(() => store.Save(new("unsafe")));
                Check(File.ReadAllText(store.FilePath + suffix) == oversized);
                File.Delete(store.FilePath + suffix);
            }
        }));
        test("Item view rejects deep payloads and double corruption without changing personal data", () => WithStore((parts, store) =>
        {
            var personal = parts.OpenCurrent(1);
            personal.Save(new()
            {
                Locale = "en-US"
            });
            var before = File.ReadAllText(personal.FilePath);
            store.Save(new());
            var original = File.ReadAllText(store.FilePath);
            var deep = original.Insert(1, "\"deep\":" + new string('[', 9) + "0" + new string(']', 9) + ",");
            File.WriteAllText(store.FilePath, deep);
            Reject<JsonException>(() => store.Load());
            File.WriteAllText(store.FilePath, "{");
            File.WriteAllText(store.BackupPath, "{");
            Reject<JsonException>(() => store.Load());
            Check(File.ReadAllText(personal.FilePath) == before && personal.Load().Data.Locale == "en-US");
        }));
        test("Item view preserves an unfinished regex without compiling or running it", () => WithStore((_, store) =>
        {
            var filter = new ItemBrowseFilter("(?<unfinished", UseRegex: true);
            store.Save(filter);
            Check(store.Load().Filter == filter);
        }));
        test("Item view missing primary restores backup and missing files keep default state", () => WithStore((_, store) =>
        {
            Check(store.Load().Filter is null);
            store.Save(new("backup"));
            File.Move(store.FilePath, store.BackupPath);
            Check(store.Load() is { RecoveredFromBackup: true, Filter.Text: "backup" });
        }));
        test("Item view failed atomic replacement preserves files and removes temporary data", () => WithStore((_, store) =>
        {
            store.Save(new("safe"));
            var before = File.ReadAllText(store.FilePath);
            using (var held = new FileStream(store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
                Reject<IOException>(() => store.Save(new("unsafe")));
            Check(File.ReadAllText(store.FilePath) == before
                && Directory.GetFiles(Path.GetDirectoryName(store.FilePath)!, "*.tmp").Length == 0);
        }));
    }
}
