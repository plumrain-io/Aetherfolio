using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

internal static class ShortcutCommandTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Shortcut startup preflights the whole group without alternate aliases", () =>
        {
            var registry = new Registry();
            registry.Foreign.Add("/afitem");
            using var commands = Create(registry);
            Check(commands.ActiveBindings.Count == 0 && registry.Registered.Count == 0 && registry.Adds == 0);
            Check(commands.Conflicts == "/afitem" && commands.HasError && commands.CanConfigure);
            Check(commands.Apply("bag") && commands.ActiveBindings.Count == 3);
            Check(registry.Foreign.SetEquals(["/afitem"]) && !registry.Registered.ContainsKey("/aef"));
        });
        test("Locale changes update active and registered help in place, preserving prefix, routes and errors", () =>
        {
            var registry = new Registry();
            var text = new TextLocalizer(UiText.LoadAll());
            var saves = 0;
            using var commands = new ShortcutCommands(registry, text, () => "bag9", _ => saves++, (_, _) => { });
            var original = commands.ActiveBindings;
            Check(original.Count == 3 && original[0].Help.Contains("以太手札"));
            registry.Foreign.Add("/taken");
            Check(!commands.Apply("taken") && text.SetLocale("en-US"));
            Check(commands.Conflicts == "/taken" && commands.FeedbackKey == "command.settings.collision");
            Check(commands.ActiveBindings[0].Help.Contains("/bag9 settings") && commands.ActiveBindings[0].Help.Contains("Settings and Diagnostics"));
            Check(commands.ActiveBindings[1].Help.Contains("Item Search") && commands.ActiveBindings[2].Help.Contains("Inventory Search"));
            Check(commands.ActiveBindings.All(x => x == registry.Registered[x.Command]));
            Check(saves == 0 && registry.Adds == 3 && registry.Removes == 0 && registry.Updates == 3);
            Check(commands.Apply("bag9") && saves == 1 && registry.Adds == 3 && registry.Removes == 0);
            Check(text.SetLocale("zh-CN") && commands.ActiveBindings.SequenceEqual(original));
            Check(registry.Updates == 6 && original.All(x => x == registry.Registered[x.Command]));
            registry.ThrowRemove = "/bag9";
            commands.Dispose();
            Check(text.SetLocale("en-US") && registry.Updates == 6);
        });
        test("Locale refresh keeps partial registrations partial and isolates a failed host help update", () =>
        {
            var registry = new Registry();
            var text = new TextLocalizer(UiText.LoadAll());
            var errors = new List<string>();
            using var commands = new ShortcutCommands(registry, text, () => "af", _ => throw new IOException(),
                (operation, _) => errors.Add(operation));
            registry.BeforeAdd = b => { if (b.Command == "/bagsearch") registry.Foreign.Add("/af"); };
            Check(!commands.Apply("bag") && commands.ActiveBindings.Count == 2);
            registry.ThrowUpdate = "/afitem";
            Check(text.SetLocale("en-US"));
            Check(registry.Updates == 2 && errors.Contains("command.help.update"));
            Check(!registry.Registered.ContainsKey("/af") && registry.Registered["/afsearch"].Help.Contains("Inventory Search"));
            Check(commands.ActiveBindings[0].Help.Contains("Item Search") && commands.FeedbackKey == "command.settings.restoreFailed");
        });
        test("Shortcut custom prefix persists and help uses only the active command group", () =>
        {
            var registry = new Registry();
            var saved = "af";
            using (var commands = Create(registry, save: prefix => saved = prefix))
            {
                Check(commands.Apply(" /BAG9 ") && commands.Prefix == "bag9" && saved == "bag9");
                Check(commands.ActiveBindings.Select(x => x.Command).SequenceEqual(["/bag9", "/bag9item", "/bag9search"]));
                var help = commands.ActiveBindings.Single(x => x.Route == ShortcutRoute.Main).Help;
                foreach (var subcommand in new[] { "help", "item", "search", "goals", "retainers", "settings", "clearcache" })
                    Check(help.Contains("/bag9 " + subcommand, StringComparison.Ordinal));
                Check(!help.Contains("/af", StringComparison.Ordinal));
            }
            Check(registry.Registered.Count == 0);
            using var reloaded = Create(registry, load: () => saved);
            Check(reloaded.ActiveBindings[0].Command == "/bag9");
        });
        test("Shortcut preflight collision keeps the original registration and saved prefix", () =>
        {
            var registry = new Registry();
            var saves = 0;
            using var commands = Create(registry, save: _ => saves++);
            registry.Foreign.UnionWith(["/bag", "/bagsearch"]);
            Check(!commands.Apply("bag") && saves == 0 && registry.Removes == 0 && registry.Adds == 3);
            Check(commands.Prefix == "af" && commands.ActiveBindings.Count == 3);
            Check(commands.Conflicts == "/bag、/bagsearch");
        });
        test("Shortcut registration race restores the old group and never removes a foreign winner", () =>
        {
            var registry = new Registry();
            var saves = 0;
            using var commands = Create(registry, save: _ => saves++);
            registry.BeforeAdd = binding =>
{
    if (binding.Command == "/bagitem")
        registry.Foreign.Add(binding.Command);
};
            Check(!commands.Apply("bag") && saves == 0 && commands.Prefix == "af");
            Check(registry.Registered.Keys.Order().SequenceEqual(new[] { "/af", "/afitem", "/afsearch" }.Order()));
            Check(registry.Foreign.Contains("/bagitem") && !registry.Removed.Contains("/bagitem"));
        });
        test("Shortcut save failure restores old routes and allows a later retry", () =>
        {
            var registry = new Registry();
            var fail = true;
            using var commands = Create(registry, save: _ =>
{
    if (fail)
        throw new IOException("private path must not be shown");
});
            Check(!commands.Apply("bag") && commands.FeedbackKey == "command.settings.saveFailed");
            Check(commands.Prefix == "af" && commands.ActiveBindings.All(x => x.Command.StartsWith("/af", StringComparison.Ordinal)));
            fail = false;
            Check(commands.Apply("bag") && registry.Registered.Count == 3 && !registry.Registered.ContainsKey("/af"));
        });
        test("Shortcut overlapping old and new names rebuilds the correct route and help", () =>
        {
            var registry = new Registry();
            using var commands = Create(registry);
            Check(commands.Apply("afitem"));
            Check(registry.Registered["/afitem"].Route == ShortcutRoute.Main);
            Check(registry.Registered["/afitemitem"].Route == ShortcutRoute.Item);
            Check(registry.Registered["/afitem"].Help.Contains("/afitem help", StringComparison.Ordinal));
            Check(commands.Apply("af") && registry.Registered["/afitem"].Route == ShortcutRoute.Item);
        });
        test("Shortcut malformed input cannot alter registration or save settings", () =>
        {
            var registry = new Registry();
            var saves = 0;
            using var commands = Create(registry, save: _ => saves++);
            foreach (var input in new[] { "", "/", "//af", "a b", "a/b", "a\nb", "物品", "1af", "a;quit", new string('a', 17) })
                Check(!commands.Apply(input));
            Check(saves == 0 && registry.Adds == 3 && registry.Removes == 0 && commands.Prefix == "af");
        });
        test("Shortcut precheck and reporting exceptions stay isolated with button access", () =>
        {
            var registry = new Registry { ThrowPrecheck = true };
            using var commands = new ShortcutCommands(registry, Text(), () => "af", _ => { }, (_, _) => throw new Exception("logger"));
            Check(commands.ActiveBindings.Count == 0 && commands.HasError && commands.CanConfigure);
            registry.ThrowPrecheck = false;
            Check(commands.Apply("bag"));
        });
        test("Shortcut failed precheck leaves all original handlers untouched", () =>
        {
            var registry = new Registry();
            using var commands = Create(registry);
            registry.ThrowPrecheck = true;
            Check(!commands.Apply("bag") && registry.Removes == 0 && registry.Adds == 3);
            Check(commands.Prefix == "af" && commands.ActiveBindings.Count == 3);
        });
        test("Shortcut registration exception rolls back without escaping a failed logger", () =>
        {
            var registry = new Registry();
            using var commands = new ShortcutCommands(registry, Text(), () => "af", _ => { }, (_, _) => throw new IOException());
            registry.BeforeAdd = binding =>
{
    if (binding.Command == "/bagitem")
        throw new IOException();
};
            Check(!commands.Apply("bag") && commands.Prefix == "af");
            Check(commands.ActiveBindings.Count == 3 && registry.Registered.Count == 3 && !registry.Registered.ContainsKey("/bag"));
        });
        test("Shortcut applying the same normalized prefix saves without re-registering handlers", () =>
        {
            var registry = new Registry();
            var saves = 0;
            using var commands = Create(registry, save: _ => saves++);
            Check(commands.Apply("/AF") && registry.Adds == 3 && registry.Removes == 0 && saves == 1);
        });
        test("Shortcut unsupported configuration is preserved without registering a guessed prefix", () =>
        {
            var registry = new Registry();
            var saves = 0;
            using var commands = Create(registry, load: () => throw new InvalidDataException("future schema"), save: _ => saves++);
            Check(!commands.CanConfigure && commands.ActiveBindings.Count == 0 && !commands.Apply("af"));
            Check(saves == 0 && registry.Adds == 0);
        });
        test("Shortcut removal failures do not prevent independent cleanup and are reported accurately", () =>
        {
            var registry = new Registry();
            var commands = Create(registry);
            registry.ThrowRemove = "/af";
            commands.Dispose();
            Check(registry.Removes == 3 && registry.Registered.Keys.SequenceEqual(["/af"]));
            Check(commands.ActiveBindings.Count == 1 && commands.FeedbackKey == "command.settings.removeFailed");
            commands.Dispose();
            Check(registry.Removes == 3 && !commands.Apply("bag"));
        });
        test("Shortcut failed rollback lists actual commands rather than claiming restoration", () =>
        {
            var registry = new Registry();
            using var commands = Create(registry, save: _ => throw new IOException());
            registry.BeforeAdd = binding =>
{
    if (binding.Command == "/bagsearch")
        registry.Foreign.Add("/af");
};
            Check(!commands.Apply("bag") && commands.FeedbackKey == "command.settings.restoreFailed");
            Check(commands.ActiveBindings.Select(x => x.Command).SequenceEqual(["/afitem", "/afsearch"]));
            Check(registry.Foreign.Contains("/af") && !registry.Registered.ContainsKey("/af"));
        });
    }

    private static TextLocalizer Text() => new(UiText.Resources);
    private static ShortcutCommands Create(Registry registry, Func<string>? load = null, Action<string>? save = null)
        => new(registry, Text(), load ?? (() => "af"), save ?? (_ => { }), (_, _) => { });
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Shortcut assertion failed.");
    }

    private sealed class Registry : IShortcutRegistry
    {
        public readonly HashSet<string> Foreign = new(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, ShortcutBinding> Registered = new();
        public readonly List<string> Removed = [];
        public Action<ShortcutBinding>? BeforeAdd;
        public int Adds, Removes, Updates;
        public string? ThrowUpdate;
        public bool ThrowPrecheck;
        public string? ThrowRemove;
        public bool IsOccupied(string command)
        {
            if (ThrowPrecheck)
                throw new IOException("catalog");
            return Foreign.Contains(command) || Registered.ContainsKey(command);
        }
        public bool Add(ShortcutBinding binding)
        {
            Adds++;
            BeforeAdd?.Invoke(binding);
            return !Foreign.Contains(binding.Command) && Registered.TryAdd(binding.Command, binding);
        }
        public void UpdateHelp(ShortcutBinding binding)
        {
            Updates++;
            if (binding.Command == ThrowUpdate)
                throw new IOException("update");
            Registered[binding.Command] = Registered[binding.Command] with
            {
                Help = binding.Help
            };
        }
        public bool Remove(string command)
        {
            Removes++;
            Removed.Add(command);
            if (command == ThrowRemove)
                throw new IOException("cleanup");
            return Registered.Remove(command);
        }
    }
}
