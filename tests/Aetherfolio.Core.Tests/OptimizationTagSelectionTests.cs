using System.Text.Json.Nodes;

using Aetherfolio.Core;

static class OptimizationTagSelectionTests
{
    private static void Check(bool value)
    {
        if (!value)
        {
            throw new Exception("Optimization tag selection assertion failed.");
        }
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

    private static void WithStore(Action<CharacterDataPartition, OptimizationTagSelectionStore> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-optimization-tags-" + Guid.NewGuid().ToString("N"));
        try
        {
            var parts = new CharacterDataPartition(root);
            run(parts, parts.OpenOptimizationTags(1));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    public static void Register(Action<string, Action> test)
    {
        test("Optimization exclusions roundtrip frozen stable IDs separately per role and survive inventory clearing", () =>
            WithStore((parts, store) =>
            {
                var id = Guid.NewGuid();
                var selected = new HashSet<Guid> { id };
                store.Save(selected);
                var loaded = store.Load();
                selected.Clear();
                Check(loaded.TagIds.SetEquals(new[] { id }) && !loaded.RecoveredFromBackup);
                Check(parts.OpenOptimizationTags(2).Load().TagIds.Count == 0);
                parts.ClearInventoryCaches(1);
                Check(store.Load().TagIds.SetEquals(new[] { id }));
                store.Save(new HashSet<Guid>());
                Check(store.Load().TagIds.Count == 0);
            }));

        test("Optimization exclusion invalid IDs limits and malformed flags preserve the last good backup", () =>
            WithStore((_, store) =>
            {
                var id = Guid.NewGuid();
                store.Save(new HashSet<Guid> { id });
                var valid = File.ReadAllText(store.FilePath);
                Reject<InvalidDataException>(() => store.Save(new HashSet<Guid> { Guid.Empty }));
                Reject<InvalidDataException>(() => store.Save(Enumerable.Range(0, OptimizationTagSelectionStore.MaximumTags + 1)
                    .Select(_ => Guid.NewGuid()).ToHashSet()));
                Check(File.ReadAllText(store.FilePath) == valid);

                store.Save(new HashSet<Guid> { id });
                var broken = JsonNode.Parse(valid)!;
                broken["filter"]!["excludedTags"]![id.ToString()] = false;
                File.WriteAllText(store.FilePath, broken.ToJsonString());
                Check(store.Load() is { RecoveredFromBackup: true } recovered && recovered.TagIds.Contains(id));
                store.Save(new HashSet<Guid>());
                Check(store.Load().TagIds.Count == 0 && File.ReadAllText(store.BackupPath) == valid);
            }));

        test("Optimization exclusion future metadata and foreign partitions cannot be overwritten", () =>
            WithStore((parts, store) =>
            {
                store.Save(new HashSet<Guid> { Guid.NewGuid() });
                var future = File.ReadAllText(store.FilePath).Replace("\"schemaVersion\":1", "\"schemaVersion\":2");
                File.WriteAllText(store.BackupPath, future);
                Reject<UnsupportedViewSchemaException>(() => store.Load());
                Reject<UnsupportedViewSchemaException>(() => store.Save(new HashSet<Guid>()));
                Check(File.ReadAllText(store.BackupPath) == future);

                var foreign = parts.OpenOptimizationTags(2);
                Directory.CreateDirectory(Path.GetDirectoryName(foreign.FilePath)!);
                File.Copy(store.FilePath, foreign.FilePath);
                var original = File.ReadAllText(foreign.FilePath);
                Reject<ViewStateScopeException>(() => foreign.Load());
                Reject<ViewStateScopeException>(() => foreign.Save(new HashSet<Guid>()));
                Check(File.ReadAllText(foreign.FilePath) == original);
            }));

        test("Optimization exclusion save failure remains retryable without changing the old selection", () =>
            WithStore((_, store) =>
            {
                var first = Guid.NewGuid();
                var second = Guid.NewGuid();
                store.Save(new HashSet<Guid> { first });
                using (var locked = new FileStream(store.FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Reject<IOException>(() => store.Save(new HashSet<Guid> { second }));
                }
                Check(store.Load().TagIds.SetEquals(new[] { first }));
                store.Save(new HashSet<Guid> { second });
                Check(store.Load().TagIds.SetEquals(new[] { second }));
            }));
    }
}
