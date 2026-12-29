using Aetherfolio.Core;

static class IngredientPatchIndexTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Ingredient patch index assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Public item knowledge exposes item introduction independently from material use and missing mappings", () =>
        {
            using var items = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""{"10":2,"20":3}"""));
            using var versions = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                """{"2":{"version":"2.0"},"3":{"version":"7.2"}}"""));
            var patches = ItemPatchCatalog.Read(items, versions);
            var knowledge = new ItemKnowledgeIndex([new(1, 20, 1, "制造", 1, [new(10, 1)], Patch: 7.2m)],
                [], itemPatches: patches);
            var uses = new IngredientPatchIndex([(10u, 20u, 7.2m)], patches);
            Check(knowledge.IntroductionPatch(10)?.ToString() == "2.0");
            Check(uses.IntroductionPatch(10)?.ToString() == "2.0" && uses.HighestItemPatch(10)?.ToString() == "7.2");
            Check(knowledge.IntroductionPatch(99) is null && new ItemKnowledgeIndex([], []).IntroductionPatch(10) is null);
        });
        test("Item introduction versions are parsed with optional minor suffixes", () =>
        {
            Check(ItemPatchVersion.TryParse("7.5", out var current) && current.ToString() == "7.5");
            Check(ItemPatchVersion.TryParse("3.55a", out var prerelease) && prerelease.ToString() == "3.55a");
            Check(!ItemPatchVersion.TryParse("0", out _));
            Check(!ItemPatchVersion.TryParse("8.000", out _));
        });

        test("Item patch catalog reads introduction mapping independently of recipe edges", () =>
        {
            using var items = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("""{"10":2,"11":2,"12":3}"""));
            using var versions = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(
                """{"2":{"version":"2.0"},"3":{"version":"3.55a"}}"""));
            var catalog = ItemPatchCatalog.Read(items, versions);
            Check(catalog.ItemCount == 3 && catalog.RangeCount == 2
                && catalog.Read(10)?.ToString() == "2.0"
                && catalog.Read(12)?.ToString() == "3.55a"
                && catalog.Read(99) is null);
        });

        test("Ingredient patch lookup follows direct and indirect recipes and keeps the highest version", () =>
        {
            var index = new IngredientPatchIndex([
                (1u, 2u, 6m),
                (1u, 4u, 5m),
                (2u, 3u, 7m),
                (4u, 3u, 9m),
            ]);
            Check(index.EdgeCount == 4 && index.HighestPatch(1) == 9m);
            Check(index.HighestPatch(3) is null && index.HighestPatch(0) is null);
        });

        test("Ingredient patch lookup terminates on recipe cycles and stays bounded on deep chains", () =>
        {
            var cycle = new IngredientPatchIndex([(1u, 2u, 5m), (2u, 1u, 8m)]);
            Check(cycle.HighestPatch(1) == 8m);
            var chain = Enumerable.Range(1, 5_000)
                .Select(x => ((uint)x, (uint)(x + 1), (decimal)x));
            var bounded = new IngredientPatchIndex(chain);
            // Depth starts at zero, so the edge from depth 128 is the last one included.
            Check(bounded.HighestPatch(1) == 129m);
        });

        test("Ingredient patch index rejects excess edges while streaming the source", () =>
        {
            var enumerated = 0;
            IEnumerable<(uint IngredientId, uint OutputId, decimal Patch)> Edges()
            {
                for (uint i = 1; i <= 100_001; i++)
                {
                    enumerated++;
                    yield return (i % 1000 + 1, i + 1001, 1m);
                }
            }

            try
            {
                _ = new IngredientPatchIndex(Edges());
            }
            catch (InvalidDataException)
            {
                Check(enumerated == 100_001);
                return;
            }
            throw new Exception("Oversized ingredient patch index was accepted.");
        });
    }
}
