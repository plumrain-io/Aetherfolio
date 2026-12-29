using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

static class CraftingListBoundaryTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Crafting list boundary assertion failed.");
    }

    private static void WithState(Action<Workspace, PersonalDataStore> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-crafting-list-" + Guid.NewGuid().ToString("N"));
        var state = new Workspace();
        var first = new CraftingListDefinition(Guid.NewGuid(), "Materials", [new(42, 3)]);
        var second = new CraftingListDefinition(Guid.NewGuid(), "Furniture", [new(99, 7)]);
        state.Personal.CraftingLists = [first, second];
        state.Personal.ActiveCraftingListId = first.Id;
        state.Personal.GetOrCreate(new(10)).Note = "Keep personal policies";
        try
        {
            run(state, state.ConfigureBatchStore(root));
        }
        finally
        {
            state.StopForLinks(true);
            Directory.Delete(root, true);
        }
    }

    public static void Register(Action<string, Action> test)
    {
        test("Crafting list rename persists without a loaded recipe catalog", () => WithState((state, store) =>
        {
            state.Game.Recipes = [];
            var id = state.ActiveCraftingListId;
            Check(state.RenameCraftingList(id, "  New materials  "));
            var restored = store.Load().Data;
            Check(restored.ActiveCraftingListId == id && restored.CraftingLists.Count == 2);
            Check(restored.CraftingLists[0].Name == "New materials");
            Check(restored.CraftingLists[0].Entries.SequenceEqual([new CraftingListEntry(42, 3)]));
            Check(restored.CraftingLists[1].Name == "Furniture"
                && restored.CraftingLists[1].Entries.SequenceEqual([new CraftingListEntry(99, 7)]));
            Check(restored.Items.Single().Note == "Keep personal policies" && state.CraftingListRevision == 1);
        }));
        test("Crafting list rename keeps historical recipes absent from a loaded catalog", () => WithState((state, store) =>
        {
            state.Game.Recipes = [new(true, RecipeCompletion.Unknown) { Id = 10 }];
            Check(state.RenameCraftingList(state.ActiveCraftingListId, "Historical"));
            Check(store.Load().Data.CraftingLists[0].Entries.Single() == new CraftingListEntry(42, 3));
        }));
        test("Crafting list rename rejects blank long and duplicate names without writing", () => WithState((state, store) =>
        {
            var original = state.Personal;
            var disk = File.ReadAllText(store.FilePath);
            foreach (var name in new[] { "", "  ", new string('a', 81), " furniture ", "FURNITURE" })
            {
                Check(!state.RenameCraftingList(state.ActiveCraftingListId, name));
                Check(ReferenceEquals(original, state.Personal) && state.CraftingListRevision == 0);
                Check(File.ReadAllText(store.FilePath) == disk);
            }
            Check(state.RenameCraftingList(state.ActiveCraftingListId, "Materials"));
            Check(state.CraftingListRevision == 0);
        }));
        test("Deleting the active crafting list selects its neighbour and preserves other data", () => WithState((state, store) =>
        {
            state.Game.Recipes = [];
            var removed = state.ActiveCraftingListId;
            var survivor = state.CraftingLists[1].Id;
            Check(state.DeleteCraftingList(removed));
            var restored = store.Load().Data;
            Check(restored.CraftingLists.Single().Id == survivor && restored.ActiveCraftingListId == survivor);
            Check(restored.CraftingLists[0].Name == "Furniture"
                && restored.CraftingLists[0].Entries.Single() == new CraftingListEntry(99, 7));
            Check(restored.Items.Single().Note == "Keep personal policies");
            Check(!state.DeleteCraftingList(removed) && state.CraftingListRevision == 1);
        }));
        test("Deleting another crafting list leaves the active selection unchanged", () => WithState((state, store) =>
        {
            var active = state.ActiveCraftingListId;
            Check(state.DeleteCraftingList(state.CraftingLists[1].Id));
            Check(store.Load().Data.ActiveCraftingListId == active && state.ActiveCraftingListId == active);
            Check(state.ActiveCraftingList!.Entries.Single() == new CraftingListEntry(42, 3));
        }));
        test("Deleting the last crafting list persists a new empty default list", () => WithState((state, store) =>
        {
            var first = state.CraftingLists[0].Id;
            var second = state.CraftingLists[1].Id;
            Check(state.DeleteCraftingList(first) && state.DeleteCraftingList(second));
            var restored = store.Load().Data;
            var replacement = restored.CraftingLists.Single();
            Check(replacement.Id != first && replacement.Id != second && replacement.Id != Guid.Empty);
            Check(replacement.Name == "" && replacement.Entries.Count == 0
                && restored.ActiveCraftingListId == replacement.Id);
            Check(state.CreateCraftingList("New list", out var created) && created == state.ActiveCraftingListId);
            Check(store.Load().Data.CraftingLists.Count == 2);
        }));
        test("Deleting the last selected list chooses the previous list", () => WithState((state, store) =>
        {
            var first = state.CraftingLists[0].Id;
            var second = state.CraftingLists[1].Id;
            Check(state.SetActiveCraftingList(second) && state.DeleteCraftingList(second));
            Check(store.Load().Data.ActiveCraftingListId == first);
        }));
        test("Creating a crafting list enforces the persisted list limit with feedback", () => WithState((state, store) =>
        {
            for (var index = 2; index < 100; index++)
                state.Personal.CraftingLists.Add(new CraftingListDefinition(Guid.NewGuid(), $"List {index}"));
            store.Save(state.Personal);
            Check(!state.CreateCraftingList("One too many", out var id) && id == Guid.Empty);
            Check(state.CraftingLists.Count == 100 && state.NoticeKey == "craftingList.limit");
            Check(store.Load().Data.CraftingLists.Count == 100);
        }));
        test("Crafting metadata writes fail atomically without replacing the in-memory lists", () =>
        {
            foreach (var delete in new[] { false, true })
                WithState((state, store) =>
                {
                    var original = state.Personal;
                    const string future = """{"schemaVersion":999,"preserve":"do not overwrite"}""";
                    File.WriteAllText(store.FilePath, future);
                    Check(!(delete ? state.DeleteCraftingList(state.ActiveCraftingListId)
                        : state.RenameCraftingList(state.ActiveCraftingListId, "Blocked")));
                    Check(ReferenceEquals(original, state.Personal) && state.CraftingListRevision == 0);
                    Check(state.FailureCount == 1 && File.ReadAllText(store.FilePath) == future);
                });
        });
        test("Crafting metadata obeys read-only policy session and disposal gates", () =>
        {
            foreach (var mode in Enumerable.Range(0, 4))
                WithState((state, store) =>
                {
                    switch (mode)
                    {
                        case 0:
                            state.CanSave = false;
                            break;
                        case 1:
                            state.PolicyDirty = true;
                            break;
                        case 2:
                            state.LogoutForLinks();
                            break;
                        default:
                            state.StopForLinks(true);
                            break;
                    }
                    var disk = File.ReadAllText(store.FilePath);
                    Check(!state.RenameCraftingList(state.ActiveCraftingListId, "Blocked"));
                    Check(!state.DeleteCraftingList(state.ActiveCraftingListId));
                    Check(state.CraftingListRevision == 0 && File.ReadAllText(store.FilePath) == disk);
                });
        });
        test("A stale crafting list identifier cannot modify another character", () => WithState((state, _) =>
        {
            var old = state.ActiveCraftingListId;
            var root = Path.Combine(Path.GetTempPath(), "af-crafting-scope-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = state.OpenPlanningCharacter(root, 2);
                store.Save(state.Personal);
                var disk = File.ReadAllText(store.FilePath);
                Check(!state.RenameCraftingList(old, "Wrong character") && !state.DeleteCraftingList(old));
                Check(File.ReadAllText(store.FilePath) == disk && state.CraftingListRevision == 0);
            }
            finally
            {
                Directory.Delete(root, true);
            }
        }));
        test("Crafting entry edits preserve list names and accept saved historical recipes", () => WithState((state, store) =>
        {
            state.Game.Recipes = [new(true, RecipeCompletion.Unknown) { Id = 10 }];
            var id = state.ActiveCraftingListId;
            Check(state.SaveCraftingListEntries(id, [new(42, 8)]));
            var saved = store.Load().Data.CraftingLists[0];
            Check(saved.Name == "Materials" && saved.Entries.Single() == new CraftingListEntry(42, 8));
            Check(!state.SaveCraftingListEntries(id, [new(123, 2)]));
            Check(state.NoticeKey == "craftingList.invalid");
            Check(state.ClearActiveCraftingList());
            Check(store.Load().Data.CraftingLists[0].Entries.Count == 0);
        }));
        test("Crafting recipe additions distinguish the shared entry budget and preserve rejected selections", () => WithState((state, store) =>
        {
            state.Personal.CraftingLists[1].Entries = Enumerable.Range(1000, 19998)
                .Select(id => new CraftingListEntry((uint)id, 1)).ToList();
            store.Save(state.Personal);
            state.Game.Recipes =
            [
                new(true, RecipeCompletion.Unknown) { Id = 42 },
                new(true, RecipeCompletion.Unknown) { Id = 100 },
                new(true, RecipeCompletion.Unknown) { Id = 101 }
            ];
            Check(state.AddCraftingRecipes([42, 100]));
            Check(state.Personal.CraftingLists.Sum(list => list.Entries.Count) == 20000);
            Check(state.ActiveCraftingList!.Entries.SequenceEqual(
                [new CraftingListEntry(42, 3), new CraftingListEntry(100, 1)]));
            var original = state.Personal;
            var revision = state.CraftingListRevision;
            var disk = File.ReadAllText(store.FilePath);
            state.SetCraftingRecipeSelection([100, 101], true);
            Check(!state.AddCraftingRecipes(state.SelectedCraftingRecipes));
            Check(state.NoticeKey == "craftingList.entryLimit" && state.FailureCount == 0);
            Check(ReferenceEquals(original, state.Personal) && state.CraftingListRevision == revision);
            Check(state.SelectedCraftingRecipes.SetEquals([100, 101]));
            Check(File.ReadAllText(store.FilePath) == disk);
        }));
        test("Invalid crafting counts retain their own error without changing saved entries", () => WithState((state, store) =>
        {
            var original = state.Personal;
            var disk = File.ReadAllText(store.FilePath);
            foreach (var crafts in new[] { -1, 0, 10000 })
            {
                Check(!state.SaveCraftingListEntries(state.ActiveCraftingListId, [new(42, crafts)]));
                Check(state.NoticeKey == "craftingList.invalid");
                Check(ReferenceEquals(original, state.Personal) && state.CraftingListRevision == 0);
                Check(File.ReadAllText(store.FilePath) == disk);
            }
        }));
        test("Crafting list mutation errors are localized in Chinese and English", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            foreach (var locale in new[] { "zh-CN", "en-US" })
            {
                text.SetLocale(locale);
                foreach (var key in new[] { "invalidName", "limit", "entryLimit", "delete", "deleteTitle", "deleteHint", "deleteLastHint" })
                    Check(text.T("craftingList." + key) != "craftingList." + key);
                var confirm = text.T("craftingList.deleteConfirm", new
                {
                    name = "Furniture",
                    count = 7
                });
                Check(confirm.Contains("Furniture") && confirm.Contains('7') && !confirm.Contains('{'));
                Check(RecipeNotebookLabel.Display(text, RecipeNotebookCategory.Master, "Master Recipes X") == "Master Recipes X");
                Check(RecipeNotebookLabel.Display(text, RecipeNotebookCategory.Master, "") == text.T("goals.notebook.master"));
                Check(RecipeNotebookLabel.Display(text, RecipeNotebookCategory.Unknown, "") == text.T("common.unknown"));
            }
        });
    }
}
