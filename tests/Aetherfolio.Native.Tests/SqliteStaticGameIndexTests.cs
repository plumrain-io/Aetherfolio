using Aetherfolio.Game;

static class SqliteStaticGameIndexTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("SQLite static game index assertion failed.");
    }

    public static void Register(Action<string, Action> add)
    {
        add("Linked Windows imports use the same system DLL policy as the plugin", () =>
        {
            var assembly = typeof(SqliteStaticGameIndex).Assembly;
            var policy = (System.Runtime.InteropServices.DefaultDllImportSearchPathsAttribute?)
                Attribute.GetCustomAttribute(assembly, typeof(System.Runtime.InteropServices.DefaultDllImportSearchPathsAttribute));
            Check(policy?.Paths == System.Runtime.InteropServices.DllImportSearchPath.System32);
        });
        add("Static recipe output index survives reopen and rejects a changed game-data fingerprint", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "af-static-index-" + Guid.NewGuid().ToString("N"));
            var path = Path.Combine(root, "game-data.sqlite3");
            try
            {
                var first = new SqliteStaticGameIndex(path, "game-data-v1");
                Check(first.TryStoreRecipeOutputs([100U, 200U, 100U, 0U], CancellationToken.None,
                    out var distinct, out var saved) && distinct == 2 && saved == "staticIndex.saved");

                var reopened = new SqliteStaticGameIndex(path, "game-data-v1");
                Check(reopened.TryLoadRecipeOutputs(out var index, out var loaded) && loaded == "staticIndex.loaded");
                Check(index?.DistinctItemCount == 2 && index.CountFor(100) == 2 && index.CountFor(200) == 1
                    && index.CountFor(300) == 0);
                Check(reopened.TryGetRecipeOutputCount(100, out var count, out _) && count == 2);
                Check(reopened.TryGetRecipeOutputCount(300, out count, out _) && count == 0);
                Check(reopened.TryGetRecipeOutputCounts([100U, 200U, 300U], default, out var batch, out _)
                    && batch.Count == 3 && batch[100] == 2 && batch[200] == 1 && batch[300] == 0);

                var updated = new SqliteStaticGameIndex(path, "game-data-v2");
                Check(!updated.TryLoadRecipeOutputs(out var stale, out var mismatch)
                    && stale is null && mismatch == "staticIndex.dataChanged");
                Check(updated.TryStoreRecipeOutputs([300U], CancellationToken.None, out distinct, out _));
                Check(updated.TryLoadRecipeOutputs(out index, out _) && index?.CountFor(300) == 1
                    && index.CountFor(100) == 0);
            }
            finally
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        });

        add("Corrupt rebuildable index is replaced without modifying unrelated files", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "af-static-index-corrupt-" + Guid.NewGuid().ToString("N"));
            var path = Path.Combine(root, "game-data.sqlite3");
            Directory.CreateDirectory(root);
            var unrelated = Path.Combine(root, "personal-data.json");
            File.WriteAllText(path, "not a sqlite database");
            File.WriteAllText(unrelated, "preserve");
            try
            {
                var store = new SqliteStaticGameIndex(path, "stable-version");
                Check(store.TryStoreRecipeOutputs([7U, 7U, 8U], CancellationToken.None, out _, out _));
                Check(store.TryLoadRecipeOutputs(out var index, out _)
                    && index?.CountFor(7) == 2 && index.CountFor(8) == 1);
                Check(File.ReadAllText(unrelated) == "preserve");
            }
            finally
            {
                Directory.Delete(root, true);
            }
        });

        add("Static index safely disables when the game-data fingerprint is unavailable", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "af-static-index-disabled-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new SqliteStaticGameIndex(Path.Combine(root, "game-data.sqlite3"), null!);
                Check(!store.IsEnabled && !store.TryStoreRecipeOutputs([1U], CancellationToken.None,
                    out var distinct, out var status) && distinct == 0 && status == "staticIndex.unavailable");
            }
            finally
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        });

        add("Cancelled static index replacement preserves the committed version and removes temporary files", () =>
        {
            WithStore((store, root, indexPath) =>
            {
                Check(store.TryStoreRecipeOutputs([1U], default, out _, out _));
                using var cancellation = new CancellationTokenSource();
                IEnumerable<uint> Interrupted()
                {
                    yield return 2;
                    cancellation.Cancel(); // enumeration ends; cancellation is observed inside the write transaction
                }
                try
                {
                    store.TryStoreRecipeOutputs(Interrupted(), cancellation.Token, out _, out _);
                    Check(false);
                }
                catch (OperationCanceledException) { }
                Check(store.TryGetRecipeOutputCount(1, out var count, out _) && count == 1);
                Check(store.TryGetRecipeOutputCount(2, out count, out _) && count == 0);
                Check(Directory.GetFiles(root).Select(Path.GetFileName).SequenceEqual(["game-data.sqlite3"]));
            });
        });
        add("A locked destination refuses publication while retaining the usable static index", () =>
        {
            WithStore((store, root, path) =>
            {
                Check(store.TryStoreRecipeOutputs([1U], default, out _, out _));
                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Check(!store.TryStoreRecipeOutputs([2U], default, out _, out _));
                Check(store.TryGetRecipeOutputCount(1, out var count, out _) && count == 1);
                Check(Directory.GetFiles(root).Length == 1);
                Check(store.TryStoreRecipeOutputs([2U], default, out _, out _));
                Check(store.TryGetRecipeOutputCount(2, out count, out _) && count == 1);
            });
        });
        add("Unknown static index schemas are rejected and replaced atomically", () =>
        {
            WithStore((store, indexRoot, path) =>
            {
                Check(store.TryStoreRecipeOutputs([1U], default, out _, out _));
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write))
                {
                    stream.Position = 60;
                    stream.Write([0, 0, 0, 99]);
                }
                Check(!store.TryGetRecipeOutputCount(1, out _, out var status) && status == "staticIndex.schemaMismatch");
                Check(store.TryStoreRecipeOutputs([2U], default, out _, out _));
                Check(store.TryGetRecipeOutputCount(2, out var count, out _) && count == 1);
            });
        });
        add("Oversized static index input leaves the prior index intact", () =>
        {
            WithStore((store, indexRoot, indexPath) =>
            {
                Check(store.TryStoreRecipeOutputs([1U], default, out _, out _));
                Check(!store.TryStoreRecipeOutputs(Enumerable.Range(1, 100_001).Select(x => (uint)x), default, out _, out _));
                Check(store.TryGetRecipeOutputCount(1, out var count, out _) && count == 1);
            });
        });
        add("An empty valid static index distinguishes no associated recipe from an unavailable index", () =>
        {
            WithStore((store, indexRoot, indexPath) =>
            {
                Check(!store.TryGetRecipeOutputCount(1, out _, out _));
                Check(store.TryStoreRecipeOutputs([], default, out var distinct, out _) && distinct == 0);
                Check(store.TryGetRecipeOutputCount(1, out var count, out _) && count == 0);
            });
        });
    }

    private static void WithStore(Action<SqliteStaticGameIndex, string, string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-static-index-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(root, "game-data.sqlite3");
        try
        {
            run(new(path, "test-game-version"), root, path);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
}
