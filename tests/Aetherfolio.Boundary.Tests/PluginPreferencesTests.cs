using Aetherfolio.Infrastructure;

static class PluginPreferencesTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Plugin preferences assertion failed.");
    }
    private static void Reject(Action body)
    {
        try
        {
            body();
        }
        catch (IOException)
        {
            return;
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new Exception("Expected failed preferences operation.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Missing opt-ins stay off, explicit legacy choices survive load without writes", () =>
        {
            string[] fields = ["ShowFloatingLauncher", "ItemContextMenuActions", "ShowItemLocationTooltip",
                "ShowFirstCraftTooltip", "ShowIngredientPatchTooltip"];
            static BooleanPreference[] Options(PluginPreferencesState p) =>
                [p.ShowFloatingLauncher, p.ItemContextMenuActions, p.ShowItemLocationTooltip,
                    p.ShowFirstCraftTooltip, p.ShowIngredientPatchTooltip];
            var writes = 0;
            PluginPreferences? disk = null;
            PluginPreferencesState Load() => new(() => disk, value => { disk = value; writes++; }, (_, _) => { });
            Check(Options(Load()).All(x => !x.Value));
            foreach (var missing in fields)
            {
                var json = fields.Where(x => x != missing).ToDictionary(x => x, _ => true);
                disk = System.Text.Json.JsonSerializer.Deserialize<PluginPreferences>(
                    System.Text.Json.JsonSerializer.Serialize(json));
                Check(Options(Load()).Select(x => x.Value).SequenceEqual(fields.Select(x => x != missing)));
            }
            disk = System.Text.Json.JsonSerializer.Deserialize<PluginPreferences>(
                """{"Version":1,"ShowFloatingLauncher":true,"ShowIngredientPatchTooltip":false,"ShowFirstCraftTooltip":true}""");
            Check(Options(Load()).Select(x => x.Value).SequenceEqual([true, false, false, true, false]));
            Check(writes == 0);
            disk = null;
            var current = Load();
            foreach (var option in Options(current))
                option.Set(true);
            current.SavePrefix("bags");
            Check(Options(Load()).All(x => x.Value));
            foreach (var option in Options(current))
                option.Set(false);
            Check(Options(Load()).All(x => !x.Value) && Load().ReadPrefix() == "bags");
            foreach (var failed in new PluginPreferencesState[] {
                new(() => throw new IOException(), _ => writes++, (_, _) => { }),
                new(() => new() { Version = 99, ShowIngredientPatchTooltip = true }, _ => writes++, (_, _) => { }) })
            {
                var before = writes;
                Check(Options(failed).All(x => !x.Value));
                foreach (var option in Options(failed))
                    option.Set(true);
                Check(writes == before && Options(failed).All(x => x.ErrorKey == "preferences.readOnly"));
            }
        });
        test("First craft tooltip defaults off persists independently and survives unrelated preference saves", () =>
        {
            PluginPreferences? disk = null;
            var prefs = new PluginPreferencesState(() => disk, value => disk = value, (_, _) => { });
            Check(!prefs.ShowFirstCraftTooltip.Value);
            prefs.ShowFirstCraftTooltip.Set(true);
            prefs.ShowIngredientPatchTooltip.Set(false);
            prefs.ShowItemLocationTooltip.Set(false);
            prefs.Privacy.SetMaskNames(true);
            var restored = new PluginPreferencesState(() => disk, value => disk = value, (_, _) => { });
            Check(restored.ShowFirstCraftTooltip.Value && !restored.ShowIngredientPatchTooltip.Value
                && !restored.ShowItemLocationTooltip.Value);
            restored.ShowFirstCraftTooltip.Set(false);
            Check(disk?.ShowFirstCraftTooltip == false);
        });
        test("Host configuration projection copies every preference field and freezes navigation array", () =>
        {
            var source = new PluginPreferences();
            foreach (var property in typeof(PluginPreferences).GetProperties())
            {
                var value = property.GetValue(source);
                property.SetValue(source, value switch
                {
                    bool flag => !flag,
                    int number => number + 1,
                    float width => width + 17,
                    string => "copy-" + property.Name,
                    string[] => new[] { "Overview", "Catalog" },
                    _ => throw new Exception("New preference type requires coverage: " + property.Name)
                });
            }
            var projected = source.ToConfiguration<TestHostConfiguration>();
            foreach (var property in typeof(PluginPreferences).GetProperties())
            {
                var value = property.GetValue(source);
                var copied = property.GetValue(projected);
                Check(value is string[] pages ? copied is string[] target && pages.SequenceEqual(target) : Equals(value, copied));
            }
            Check(!ReferenceEquals(source.NavigationPages, projected.NavigationPages));
            source.NavigationPages[0] = "Settings";
            Check(projected.NavigationPages[0] == "Overview");
        });
        test("Navigation page and sidebar settings survive reload and merge with every global preference", () =>
        {
            PluginPreferences? disk = null;
            var writes = 0;
            var prefs = new PluginPreferencesState(() => disk, value =>
{
    disk = value;
    writes++;
}, (_, _) => { });
            prefs.Navigation.Set(WorkspacePage.GatheringNotebook, true, 310);
            prefs.Privacy.SetMaskNames(true);
            prefs.ShowFloatingLauncher.Set(false);
            prefs.SavePrefix("bags");
            var restored = new PluginPreferencesState(() => disk, value => disk = value, (_, _) => { });
            Check(restored.Navigation.Value == new MainWindowNavigationState(WorkspacePage.GatheringNotebook, true, 310));
            Check(restored.Privacy.MaskNames && !restored.ShowFloatingLauncher.Value && restored.ReadPrefix() == "bags" && writes == 4);
            restored.Navigation.Set(WorkspacePage.Goals, false, 260);
            Check(disk is
            {
                MainWindowPage: "Goals", NavigationCollapsed: false, NavigationWidth: 260,
                MaskNames: true, ShowFloatingLauncher: false, CommandPrefix: "bags"
            });
        });
        test("Navigation defaults and malformed page widths are safe and never use numeric page identities", () =>
        {
            foreach (var name in new string?[] { null, "", "99", "1", "RemovedPage", "goals" })
                Check(MainWindowNavigationState.Normalize(name, false, float.NaN)
                    == new MainWindowNavigationState(WorkspacePage.Overview, false, 210));
            Check(MainWindowNavigationState.Normalize("Goals", true, float.PositiveInfinity)
                == new MainWindowNavigationState(WorkspacePage.Goals, true, 210));
            Check(MainWindowNavigationState.Normalize("Inventory", false, -10).Width == 128);
            Check(MainWindowNavigationState.Normalize("Catalog", false, 9999).Width == 420);
            foreach (var page in Enum.GetValues<WorkspacePage>())
                Check(MainWindowNavigationState.Normalize(page.ToString(), false, 260).Page == page);
        });
        test("Navigation saves are event based and unchanged successful snapshots do not write repeatedly", () =>
        {
            var writes = 0;
            var prefs = new PluginPreferencesState(() => null, _ => writes++, (_, _) => { });
            for (var i = 0; i < 100; i++)
                prefs.Navigation.Set(WorkspacePage.Overview, false, MainWindowNavigationState.DefaultWidth, widthCustomized: false);
            Check(writes == 0);
            for (var i = 0; i < 100; i++)
                prefs.Navigation.Set(WorkspacePage.Goals, true, 300);
            Check(writes == 1);
        });
        test("Legacy default sidebar widths become automatic without writing on load while custom widths survive", () =>
        {
            foreach (var width in new[] { 210f, 260f, 310f })
            {
                PluginPreferences disk = new()
                {
                    MainWindowPage = "Catalog",
                    NavigationWidth = width
                };
                var writes = 0;
                var prefs = new PluginPreferencesState(() => disk, value => { disk = value; writes++; }, (_, _) => { });
                var expected = new MainWindowNavigationState(WorkspacePage.Catalog, false,
                    width == 310 ? 310 : MainWindowNavigationState.DefaultWidth, width == 310);
                Check(prefs.Navigation.Value == expected && writes == 0);
                prefs.Navigation.Set(expected.Page, expected.Collapsed, expected.Width, widthCustomized: expected.WidthCustomized);
                Check(writes == 0);
                prefs.Privacy.SetMaskNames(true);
                var restored = new PluginPreferencesState(() => disk, _ => { }, (_, _) => { });
                Check(restored.Navigation.Value == expected && disk.NavigationWidthCustomized == expected.WidthCustomized && writes == 1);
            }
        });
        test("Explicit manual widths equal to former defaults persist and reset to automatic without losing history", () =>
        {
            foreach (var width in new[] { 210f, 260f })
            {
                PluginPreferences? disk = null;
                var writes = 0;
                var prefs = new PluginPreferencesState(() => disk, value => { disk = value; writes++; }, (_, _) => { });
                var history = PageNavigationHistory.Start(WorkspacePage.Overview).Visit(WorkspacePage.Catalog);
                prefs.Navigation.Set(WorkspacePage.Catalog, false, width, history);
                prefs.Privacy.SetMaskNames(true);
                var restored = new PluginPreferencesState(() => disk, value => { disk = value; writes++; }, (_, _) => { });
                Check(restored.Navigation.Value == new MainWindowNavigationState(WorkspacePage.Catalog, false, width, true)
                    && restored.Navigation.History.Matches(history) && writes == 2);
                restored.Navigation.Set(WorkspacePage.Catalog, false, width, history, widthCustomized: false);
                var automatic = new PluginPreferencesState(() => disk, _ => { }, (_, _) => { });
                Check(automatic.Navigation.Value == new MainWindowNavigationState(WorkspacePage.Catalog, false,
                    MainWindowNavigationState.DefaultWidth, false) && automatic.Privacy.MaskNames
                    && automatic.Navigation.History.Matches(history) && writes == 3);
                restored.Navigation.Set(WorkspacePage.Catalog, false, width, history, widthCustomized: false);
                Check(writes == 3);
            }
        });
        test("Failed automatic width reset keeps session mode and retries without changing other preferences", () =>
        {
            PluginPreferences disk = new()
            {
                NavigationWidth = 310,
                MaskNames = true
            };
            var fail = true;
            var writes = 0;
            var prefs = new PluginPreferencesState(() => disk, value =>
            {
                writes++;
                if (fail)
                    throw new IOException("test");
                disk = value;
            }, (_, _) => { });
            prefs.Navigation.Set(WorkspacePage.Overview, false, 310, widthCustomized: false);
            Check(!prefs.Navigation.Value.WidthCustomized && prefs.Navigation.ErrorKey == "preferences.saveFailed"
                && disk.NavigationWidth == 310 && writes == 1);
            fail = false;
            prefs.Navigation.Set(WorkspacePage.Overview, false, 310, widthCustomized: false);
            Check(!disk.NavigationWidthCustomized && disk.NavigationWidth == MainWindowNavigationState.DefaultWidth
                && disk.MaskNames && prefs.Navigation.ErrorKey is null && writes == 2);
        });
        test("Navigation save and logger failures remain local and explicit retry preserves session state", () =>
        {
            var fail = true;
            var reports = 0;
            PluginPreferences? disk = null;
            var prefs = new PluginPreferencesState(() => disk, value =>
                {
                    if (fail)
                        throw new IOException("private path");
                    disk = value;
                },
                (_, _) =>
{
    reports++;
    throw new Exception("reporter");
});
            prefs.Navigation.Set(WorkspacePage.Goals, true, 300);
            Check(disk is null && reports == 1 && prefs.Navigation.Value.Page == WorkspacePage.Goals
                && prefs.Navigation.ErrorKey == "preferences.saveFailed");
            fail = false;
            prefs.Navigation.Set(WorkspacePage.Goals, true, 300);
            Check(disk is { MainWindowPage: "Goals" } && prefs.Navigation.ErrorKey is null && reports == 1);
        });
        test("Future and unreadable configurations never get overwritten by navigation changes", () =>
        {
            foreach (Func<PluginPreferences?> read in new Func<PluginPreferences?>[] {
                () => new() { Version = 99, MainWindowPage = "Goals" }, () => throw new IOException("private path") })
            {
                var writes = 0;
                var prefs = new PluginPreferencesState(read, _ => writes++, (_, _) => { });
                prefs.Navigation.Set(WorkspacePage.GatheringNotebook, true, 300);
                Check(writes == 0 && prefs.Navigation.ErrorKey == "preferences.readOnly");
            }
        });
        test("Shared name privacy immediately masks characters retainers and missing names", () =>
        {
            var writes = new List<bool>();
            var privacy = new NamePrivacy(save: writes.Add);
            var secondWindow = privacy;
            Check(privacy.Character("角色姓名", "当前角色") == "角色姓名" && privacy.Retainer("雇员姓名", "雇员1") == "雇员姓名");
            privacy.SetMaskNames(true);
            Check(secondWindow.Character("角色姓名", "当前角色") == "当前角色" && secondWindow.Retainer("雇员姓名", "雇员1") == "雇员1");
            privacy.SetMaskNames(false);
            Check(secondWindow.Retainer(null, "雇员2") == "雇员2" && secondWindow.Retainer(" ", "雇员3") == "雇员3" && writes.SequenceEqual([true, false]));
        });
        test("Privacy save and diagnostic failures keep masking effective and can recover", () =>
        {
            var failed = true;
            var reports = 0;
            var privacy = new NamePrivacy(save: _ =>
{
    if (failed)
        throw new IOException("private path");
},
                report: (_, _) =>
{
    reports++;
    throw new InvalidOperationException("diagnostic failure");
});
            privacy.SetMaskNames(true);
            Check(privacy.MaskNames && privacy.ErrorKey == "privacy.saveFailed" && reports == 1);
            failed = false;
            privacy.SetMaskNames(true);
            Check(privacy.MaskNames && privacy.ErrorKey is null);
        });
        test("Global preferences merge shortcut prefix and privacy saves and survive reload", () =>
        {
            PluginPreferences? disk = new()
            {
                CommandPrefix = "bag",
                MaskNames = true
            };
            var reads = 0;
            var state = new PluginPreferencesState(() =>
{
    reads++;
    return disk;
}, value => disk = value, (_, _) => { });
            state.SavePrefix("af");
            Check(disk.CommandPrefix == "af" && disk.MaskNames);
            state.Privacy.SetMaskNames(false);
            Check(disk.CommandPrefix == "af" && !disk.MaskNames && reads == 1);
            var loaded = new PluginPreferencesState(() => disk, _ => { }, (_, _) => { });
            Check(loaded.ReadPrefix() == "af" && !loaded.Privacy.MaskNames);
        });
        test("Failed prefix persistence cannot silently change later privacy writes", () =>
        {
            var fail = true;
            PluginPreferences? written = null;
            var state = new PluginPreferencesState(() => new() { CommandPrefix = "bag" }, value =>
            {
                if (fail)
                    throw new IOException("private path");
                written = value;
            }, (_, _) => { });
            Reject(() => state.SavePrefix("new"));
            Check(state.ReadPrefix() == "bag");
            fail = false;
            state.Privacy.SetMaskNames(true);
            Check(written is { CommandPrefix: "bag", MaskNames: true });
        });
        test("Future and unreadable preferences fail closed without overwriting original configuration", () =>
        {
            foreach (Func<PluginPreferences?> read in new Func<PluginPreferences?>[] {
                () => new() { Version = 2, CommandPrefix = "future" }, () => throw new IOException("private path") })
            {
                var writes = 0;
                var reports = 0;
                var state = new PluginPreferencesState(read, _ => writes++, (_, _) =>
{
    reports++;
    throw new Exception("logger");
});
                Check(state.Privacy.MaskNames && state.Privacy.ErrorKey == "privacy.readOnly" && reports == 1);
                Reject(() => state.ReadPrefix());
                Reject(() => state.SavePrefix("af"));
                state.Privacy.SetMaskNames(false);
                state.Privacy.SetMaskNames(true);
                Check(writes == 0 && state.Privacy.MaskNames && state.Privacy.ErrorKey == "privacy.readOnly");
            }
        });
        test("First load creates defaults and saving privacy does not change command prefix", () =>
        {
            PluginPreferences? saved = null;
            var state = new PluginPreferencesState(() => null, value => saved = value, (_, _) => { });
            Check(state.ReadPrefix() == "af" && !state.Privacy.MaskNames);
            Check(!state.ItemContextMenuActions.Value);
            state.Privacy.SetMaskNames(true);
            Check(saved is { Version: 1, CommandPrefix: "af", MaskNames: true, ItemContextMenuActions: false });
        });
        test("Catalog scope and double click preferences merge every global write and reload", () =>
        {
            PluginPreferences? disk = null;
            var state = new PluginPreferencesState(() => disk, value => disk = value, (_, _) => { });
            Check(state.CatalogOwnedOnly.Value && state.CopyItemNameOnDoubleClick.Value && !state.ItemContextMenuActions.Value);
            state.CatalogOwnedOnly.Set(false);
            state.CopyItemNameOnDoubleClick.Set(false);
            state.ItemContextMenuActions.Set(true);
            state.ShowIngredientPatchTooltip.Set(false);
            state.Privacy.SetMaskNames(true);
            state.SavePrefix("bag");
            Check(disk is
            {
                CatalogOwnedOnly: false, CopyItemNameOnDoubleClick: false, ItemContextMenuActions: true,
                ShowIngredientPatchTooltip: false, MaskNames: true, CommandPrefix: "bag"
            });
            var reloaded = new PluginPreferencesState(() => disk, value => disk = value, (_, _) => { });
            Check(!reloaded.CatalogOwnedOnly.Value && !reloaded.CopyItemNameOnDoubleClick.Value && reloaded.ItemContextMenuActions.Value
                && !reloaded.ShowIngredientPatchTooltip.Value);
            reloaded.CatalogOwnedOnly.Set(true);
            Check(disk is
            {
                CatalogOwnedOnly: true, CopyItemNameOnDoubleClick: false, ItemContextMenuActions: true,
                ShowIngredientPatchTooltip: false, MaskNames: true, CommandPrefix: "bag"
            });
        });
        test("Tooltip location row limit is bounded by the single-character source set", () =>
        {
            var state = new PluginPreferencesState(
                () => new() { ItemLocationTooltipMaxResults = 50 },
                _ => { }, (_, _) => { });
            Check(state.ItemLocationTooltipMaxResults.Value == 14);
            state.ItemLocationTooltipMaxResults.Set(99);
            Check(state.ItemLocationTooltipMaxResults.Value == 14);
            state.ItemLocationTooltipMaxResults.Set(0);
            Check(state.ItemLocationTooltipMaxResults.Value == 1);
            var saved = new PluginPreferencesState(
                () => new() { ItemLocationTooltipMaxResults = 13 },
                _ => { }, (_, _) => { });
            Check(saved.ItemLocationTooltipMaxResults.Value == 13);
        });
        test("New preference failures keep session state and protect future configuration", () =>
        {
            var reports = 0;
            var failed = new PluginPreferencesState(() => null, _ => throw new IOException("private path"),
                (_, _) =>
{
    reports++;
    throw new Exception("logger");
});
            failed.CatalogOwnedOnly.Set(false);
            failed.CopyItemNameOnDoubleClick.Set(false);
            failed.ItemContextMenuActions.Set(true);
            Check(!failed.CatalogOwnedOnly.Value && !failed.CopyItemNameOnDoubleClick.Value
                && failed.ItemContextMenuActions.Value && failed.CatalogOwnedOnly.ErrorKey == "preferences.saveFailed"
                && failed.ItemContextMenuActions.ErrorKey == "preferences.saveFailed" && reports == 3);
            var writes = 0;
            var future = new PluginPreferencesState(() => new() { Version = 2 }, _ => writes++, (_, _) => { });
            future.CatalogOwnedOnly.Set(false);
            future.CopyItemNameOnDoubleClick.Set(false);
            future.ItemContextMenuActions.Set(true);
            Check(writes == 0 && future.CatalogOwnedOnly.ErrorKey == "preferences.readOnly"
                && future.CopyItemNameOnDoubleClick.ErrorKey == "preferences.readOnly"
                && future.ItemContextMenuActions.ErrorKey == "preferences.readOnly");
        });
    }
    public sealed class TestHostConfiguration : PluginPreferences;
}
