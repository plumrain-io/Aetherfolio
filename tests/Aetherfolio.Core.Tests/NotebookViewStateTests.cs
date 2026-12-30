using System.Text.Json;
using System.Text.Json.Nodes;

using Aetherfolio.Core;

static class NotebookViewStateTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Notebook view assertion failed.");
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
    private static void WithStore(Action<CharacterDataPartition, NotebookViewStateStore> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-notebook-views-" + Guid.NewGuid().ToString("N"));
        try
        {
            var parts = new CharacterDataPartition(root);
            run(parts, parts.OpenNotebookViews(1));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
    private static NotebookViewState Sample() => new()
    {
        Recipes = new("灵银", 0b00100101, 20, 90, RecipeProgressFilter.Complete, RecipeKind.Master, false,
            false, RecipeSort.Name, "材料", new(4, "金属", false), 10, Notebook: RecipeNotebookFilter.Special,
            IngredientText: "灵银矿"),
        Gathering = new("采集", new(200, 300), GatheringCompletion.Incomplete, 30, 70, GatheringJobMask.Miner)
        {
            IncludeSpecialSources = true
        },
        Achievements = new("海钓", 3, 4, AchievementCompletion.Unknown, false, 123),
        RetainerVentureText = "lyinkuai",
        SelectedRecipeId = 456,
        SelectedAchievementId = 789
    };
    public static void Register(Action<string, Action> test)
    {
        test("Notebook views roundtrip all three pages with immutable lightweight values and no derived collections", () => WithStore((_, store) =>
        {
            var sample = Sample();
            store.Save(sample);
            Check(store.Load().Filter == sample);
            var json = JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            Check(json["filter"]!["recipes"]!["craftJobs"]!.GetValue<int>() == 37
                && json["filter"]!["recipes"]!["notebook"]!.GetValue<string>() == "Special"
                && json["filter"]!["gathering"]!["jobs"]!.GetValue<string>() == "Miner"
                && json["filter"]!["gathering"]!["includeSpecialSources"]!.GetValue<bool>()
                && json["filter"]!["retainerVentureText"]!.GetValue<string>() == "lyinkuai"
                && new FileInfo(store.FilePath).Length <= NotebookViewStateStore.MaximumBytes);
            foreach (var field in new[] { "outputItems", "craftTypes", "rows", "counters", "selectedRows", "owner", "characterId", "mapLabel" })
                Check(!File.ReadAllText(store.FilePath).Contains("\"" + field + "\""));
        }));
        test("Recipe view job selection distinguishes clear subset and all without retaining caller collections", () =>
        {
            foreach (var mask in new byte[] { 0, 1, 0b10000001, 255 })
            {
                var query = new RecipeViewFilter(CraftJobs: mask).ToQuery(new());
                Check(query.Notebook == RecipeNotebookFilter.General);
                Check(new RecipeViewFilter(CraftJobs: mask, Notebook: RecipeNotebookFilter.All).ToQuery(new()).Notebook == RecipeNotebookFilter.All);
                Check(query.CraftTypes!.SetEquals(Enumerable.Range(0, 8).Where(x => (mask & (1 << x)) != 0).Select(x => (uint)x)));
            }
        });
        test("Special notebook selections persist numeric keys and old special views still include every section", () => WithStore((_, store) =>
        {
            var recipe = Sample().Recipes with
            {
                SpecialSection = new(2, 1045)
            };
            store.Save(Sample() with
            {
                Recipes = recipe
            });
            var restored = store.Load().Filter!.Recipes;
            Check(restored == recipe && restored.ToQuery(new()).SpecialSection == new RecipeSpecialFilter(2, 1045));
            var json = JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            json["filter"]!["recipes"]!.AsObject().Remove("specialSection");
            File.WriteAllText(store.FilePath, json.ToJsonString());
            Check(store.Load().Filter!.Recipes == Sample().Recipes);
        }));
        test("Older saved recipe conditions default to level-based and master sections without losing other filters", () => WithStore((_, store) =>
        {
            store.Save(Sample());
            var json = JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            json["filter"]!["recipes"]!.AsObject().Remove("notebook");
            File.WriteAllText(store.FilePath, json.ToJsonString());
            var recipe = store.Load().Filter!.Recipes;
            Check(recipe == Sample().Recipes with
            {
                Notebook = RecipeNotebookFilter.General
            });
            Check(recipe.ToQuery(new()).Notebook == RecipeNotebookFilter.General);
        }));
        test("Older recipe views default material text to empty and material text never enters the business query", () => WithStore((_, store) =>
        {
            store.Save(Sample());
            var json = JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            json["filter"]!["recipes"]!.AsObject().Remove("ingredientText");
            File.WriteAllText(store.FilePath, json.ToJsonString());
            Check(store.Load().Filter!.Recipes.IngredientText == "");
            var filter = new RecipeViewFilter(IngredientText: "灵银矿");
            Check(filter.ToQuery(new()).Text == "" && filter.ToQuery(new()).OutputItems is null);
            Reject<InvalidDataException>(() => store.Save(Sample() with { Recipes = filter with { IngredientText = new('x', 257) } }));
            Check(store.Load().Filter!.Recipes.IngredientText == "");
        }));
        test("Recipe view rederives tag output set from current personal data and intersects exact target", () =>
        {
            var personal = new PersonalData
            {
                Items = [new() { Item = new(10), Tags = ["材料"] }, new() { Item = new(20), Tags = ["材料"] },
                    new() { Item = new(30, true), Tags = ["材料"] }]
            };
            var filter = Sample().Recipes;
            var first = filter.ToQuery(personal);
            Check(first.OutputItems!.SetEquals(new uint[] { 10 }) && first.Progress == RecipeProgressFilter.Complete
                && first.Kind == RecipeKind.Master && first.MinLevel == 20 && first.MaxLevel == 90
                && first.Sort == RecipeSort.Name && !first.UseRegex && !first.IncludeUnknown && first.OutputType == filter.OutputType);
            var tagged = (filter with
            {
                OutputItemId = null
            }).ToQuery(personal);
            personal.Items[0].Tags.Clear();
            var changed = filter.ToQuery(personal);
            Check(tagged.OutputItems!.SetEquals(new uint[] { 10, 20 }) && changed.OutputItems!.Count == 0
                && first.OutputItems.SetEquals(new uint[] { 10 }));
        });
        test("Notebook views remain role isolated and inventory cache clearing preserves both view files and personal data", () => WithStore((parts, first) =>
        {
            first.Save(Sample());
            var second = parts.OpenNotebookViews(2);
            second.Save(new()
            {
                Gathering = new("other")
            });
            var item = parts.OpenItemView(1);
            item.Save(new("item"));
            var personal = parts.OpenCurrent(1);
            personal.Save(new()
            {
                Locale = "en-US"
            });
            parts.ClearInventoryCaches(1);
            Check(first.Load().Filter == Sample() && second.Load().Filter!.Gathering.Text == "other"
                && item.Load().Filter!.Text == "item" && personal.Load().Data.Locale == "en-US");
        }));
        test("Notebook view invalid fields reject before disk writes including unknown enums masks and ranges", () => WithStore((_, store) =>
        {
            var sample = Sample();
            store.Save(sample);
            var before = File.ReadAllText(store.FilePath);
            var invalid = new NotebookViewState[]
            {
                sample with { Recipes = null! }, sample with { Gathering = null! }, sample with { Achievements = null! },
                sample with { Recipes = new(Text: new('x', 513)) }, sample with { Recipes = new(Tag: new('x', 65)) },
                sample with { Recipes = new(MinLevel: 0) }, sample with { Recipes = new(MaxLevel: 101) },
                sample with { Recipes = new(MinLevel: 30, MaxLevel: 20) }, sample with { Recipes = new(Progress: (RecipeProgressFilter)99) },
                sample with { Recipes = new(Kind: (RecipeKind)99) }, sample with { Recipes = new(Sort: (RecipeSort)99) },
                sample with { Recipes = new(Notebook: (RecipeNotebookFilter)99) },
                sample with { Recipes = new(Notebook: RecipeNotebookFilter.All, SpecialSection: new(2)) },
                sample with { Recipes = new(Notebook: RecipeNotebookFilter.Special, SpecialSection: new(0)) },
                sample with { Recipes = new(OutputItemId: 0) }, sample with { Recipes = new(OutputType: new(Category: null!)) },
                sample with { Gathering = new(Text: new('x', 129)) }, sample with { Gathering = new(Map: new(0, 2)) },
                sample with { RetainerVentureText = new('x', 513) },
                sample with { Gathering = new(Jobs: (GatheringJobMask)8) }, sample with { Gathering = new(Completion: (GatheringCompletion)99) },
                sample with { Gathering = new(MinLevel: 90, MaxLevel: 10) }, sample with { Achievements = new(Text: new('x', 513)) },
                sample with { Achievements = new(Kind: 0) }, sample with { Achievements = new(Category: 0) },
                sample with { Achievements = new(RewardItemId: 0) }, sample with { Achievements = new(Completion: (AchievementCompletion)99) },
                sample with { SelectedRecipeId = 0 }, sample with { SelectedAchievementId = 0 }
            };
            foreach (var value in invalid)
                Reject<InvalidDataException>(() => store.Save(value));
            Check(File.ReadAllText(store.FilePath) == before && !File.Exists(store.BackupPath));
        }));
        test("Notebook views accept incomplete regex and retain default unknown inclusion", () => WithStore((_, store) =>
        {
            var value = new NotebookViewState { Recipes = new("(?unfinished"), Achievements = new("(?unfinished") };
            store.Save(value);
            Check(store.Load().Filter == value && store.Load().Filter!.Recipes.IncludeUnknown);
        }));
        test("Notebook views recover corrupt primary but protect future or foreign metadata in either file", () => WithStore((_, store) =>
        {
            store.Save(Sample());
            var original = File.ReadAllText(store.FilePath);
            File.Copy(store.FilePath, store.BackupPath);
            File.WriteAllText(store.FilePath, "{");
            Check(store.Load() is { RecoveredFromBackup: true } result && result.Filter == Sample());
            foreach (var suffix in new[] { "", ".bak" })
                foreach (var foreign in new[] { false, true })
                {
                    File.WriteAllText(store.FilePath, original);
                    File.WriteAllText(store.BackupPath, original);
                    var invalid = original.Insert(1, foreign ? "\"SCOPE\":\"other\"," : "\"SchemaVersion\":2,");
                    File.WriteAllText(store.FilePath + suffix, invalid);
                    if (foreign)
                    {
                        Reject<ViewStateScopeException>(() => store.Load());
                        Reject<ViewStateScopeException>(() => store.Save(new()));
                    }
                    else
                    {
                        Reject<UnsupportedViewSchemaException>(() => store.Load());
                        Reject<UnsupportedViewSchemaException>(() => store.Save(new()));
                    }
                    Check(File.ReadAllText(store.FilePath + suffix) == invalid);
                }
        }));
        test("Notebook views reject nested duplicate properties integer enums and oversized files", () => WithStore((_, store) =>
        {
            store.Save(Sample());
            var original = File.ReadAllText(store.FilePath);
            File.WriteAllText(store.FilePath, original.Replace("\"text\":", "\"Text\":\"duplicate\",\"text\":"));
            Reject<InvalidDataException>(() => store.Load());
            File.WriteAllText(store.FilePath, original.Replace("\"progress\":\"Complete\"", "\"progress\":3"));
            Reject<JsonException>(() => store.Load());
            File.WriteAllText(store.FilePath, new string(' ', NotebookViewStateStore.MaximumBytes + 1));
            Reject<IOException>(() => store.Load());
            Reject<IOException>(() => store.Save(new()));
        }));
        test("Notebook views missing or older partial page conditions use defaults without touching item schema", () => WithStore((_, store) =>
        {
            Check(store.Load().Filter is null);
            store.Save(Sample());
            var doc = JsonNode.Parse(File.ReadAllText(store.FilePath))!;
            doc["filter"] = new JsonObject { ["gathering"] = new JsonObject { ["text"] = "map" } };
            File.WriteAllText(store.FilePath, doc.ToJsonString());
            var value = store.Load().Filter!;
            Check(value.Recipes == new RecipeViewFilter() && value.Achievements == new AchievementQuery()
                && value.Gathering.Text == "map" && value.Gathering.Jobs == GatheringJobMask.All
                && value.RetainerVentureText.Length == 0);
        }));
    }
}
