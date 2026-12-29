using System.Text.Json.Nodes;

using Aetherfolio.Core;

static class PlanningPersistenceTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Planning persistence assertion failed.");
    }
    private static void Reject(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new Exception("Invalid planning data was accepted.");
    }
    private static void WithStore(Action<PersonalDataStore> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-planning-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            run(new(Path.Combine(root, "personal.json")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
    public static void Register(Action<string, Action> test)
    {
        test("v4 adds empty planning collections without rewriting the original file", () => WithStore(store =>
        {
            const string original = """{"schemaVersion":4,"locale":"zh-CN","items":[],"tagDefinitions":[],"savedFilters":[]}""";
            File.WriteAllText(store.FilePath, original);
            var loaded = store.Load();
            Check(loaded.WasMigrated && loaded.Data.SchemaVersion == PersonalDataStore.CurrentSchemaVersion);
            Check(loaded.Data.RecipeTargets.Count == 0 && loaded.Data.DirectPurchaseItems.Count == 0);
            Check(File.ReadAllText(store.FilePath) == original);
            store.Save(loaded.Data);
            Check(!store.Load().WasMigrated && File.ReadAllText(store.BackupPath) == original);
        }));
        test("Saved planning choices roundtrip without merging HQ and NQ", () => WithStore(store =>
        {
            var data = new PersonalData { RecipeTargets = [100, 200], DirectPurchaseItems = [new(10), new(10, true)] };
            store.Save(data);
            var restored = store.Load().Data;
            Check(restored.RecipeTargets.SequenceEqual(data.RecipeTargets));
            Check(restored.DirectPurchaseItems.SequenceEqual(data.DirectPurchaseItems));
        }));
        test("Tag and policy edits preserve planning choices through atomic save", () => WithStore(store =>
        {
            var original = new PersonalData { RecipeTargets = [100], DirectPurchaseItems = [new(10, true)] };
            var next = PersonalDataEditor.SaveChanges(original, candidate =>
            {
                var tag = TagRegistry.Create(candidate, "材料");
                TagRegistry.Assign(candidate, new(10), [tag.Id]);
                candidate.GetOrCreate(new(10)).IsProtected = true;
            }, store.Save);
            Check(original.Items.Count == 0 && original.TagDefinitions.Count == 0);
            Check(!ReferenceEquals(original.RecipeTargets, next.RecipeTargets) && !ReferenceEquals(original.DirectPurchaseItems, next.DirectPurchaseItems));
            var restored = store.Load().Data;
            Check(restored.Items.Single().IsProtected && restored.RecipeTargets.SequenceEqual([100u]));
            Check(restored.DirectPurchaseItems.SequenceEqual([new ItemKey(10, true)]));
        }));
        test("Failed planning save leaves original lists and policies untouched", () =>
        {
            var original = new PersonalData { RecipeTargets = [100], DirectPurchaseItems = [new(10)] };
            original.GetOrCreate(new(10)).Note = "保留";
            try
            {
                PersonalDataEditor.SaveChanges(original, candidate =>
                {
                    candidate.RecipeTargets.Clear();
                    candidate.DirectPurchaseItems.Add(new(10, true));
                    candidate.Items[0].Note = "改动";
                }, _ => throw new IOException("test failure"));
                throw new Exception("Save unexpectedly succeeded.");
            }
            catch (IOException) { }
            Check(original.RecipeTargets.SequenceEqual([100u]) && original.DirectPurchaseItems.SequenceEqual([new ItemKey(10)]));
            Check(original.Items.Single().Note == "保留");
        });
        test("Current schema rejects missing duplicate and wrongly typed planning fields", () => WithStore(store =>
        {
            store.Save(new());
            var valid = File.ReadAllText(store.FilePath);
            foreach (var field in new[] { "recipeTargets", "directPurchaseItems" })
            {
                foreach (var value in new[] { "null", "{}", "1" })
                {
                    var node = JsonNode.Parse(valid)!;
                    node[field] = JsonNode.Parse(value);
                    File.WriteAllText(store.FilePath, node.ToJsonString());
                    Reject(() => store.Load());
                }
                var missing = JsonNode.Parse(valid)!;
                missing.AsObject().Remove(field);
                File.WriteAllText(store.FilePath, missing.ToJsonString());
                Reject(() => store.Load());
                File.WriteAllText(store.FilePath, valid.TrimEnd()[..^1] + ",\"" + field.ToUpperInvariant() + "\":[]}");
                Reject(() => store.Load());
            }
        }));
        test("Planning identity and size limits reject invalid writes without replacing disk", () => WithStore(store =>
        {
            store.Save(new());
            var before = File.ReadAllText(store.FilePath);
            foreach (var invalid in new PersonalData[]
            {
                new() { RecipeTargets = null! }, new() { DirectPurchaseItems = null! },
                new() { RecipeTargets = [0] }, new() { RecipeTargets = [1, 1] },
                new() { RecipeTargets = Enumerable.Range(1, 20001).Select(x => (uint)x).ToList() },
                new() { DirectPurchaseItems = [new(0)] }, new() { DirectPurchaseItems = [new(10), new(10)] },
                new() { DirectPurchaseItems = Enumerable.Range(1, 10001).Select(x => new ItemKey((uint)x)).ToList() }
            })
            {
                Reject(() => store.Save(invalid));
                Check(File.ReadAllText(store.FilePath) == before);
            }
        }));
    }
}
