using System.Numerics;

using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

static class FloatingLauncherTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Launcher assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Main window toggle closes expanded content and reveals a closed or collapsed window", () =>
        {
            var visibility = new MainWindowVisibility();
            Check(!visibility.ShouldClose(false));
            visibility.Reveal();
            Check(visibility.BeginDraw());
            visibility.ContentDrawn();
            Check(visibility.ShouldClose(true));
            visibility.Close();
            Check(!visibility.ShouldClose(false));
            visibility.Reveal();
            Check(visibility.BeginDraw());
            visibility.ContentDrawn();
            Check(visibility.ShouldClose(true));
            // 折叠时仍执行PreDraw，但不再调用内容Draw。
            Check(!visibility.BeginDraw());
            Check(!visibility.ShouldClose(true));
            visibility.Reveal();
            Check(visibility.BeginDraw());
            visibility.ContentDrawn();
            Check(visibility.ShouldClose(true));
        });
        test("Main window toggle handles repeated clicks before drawing and clears an abandoned reveal", () =>
        {
            var visibility = new MainWindowVisibility();
            visibility.Reveal();
            Check(visibility.ShouldClose(true));
            visibility.Close();
            Check(!visibility.BeginDraw());
            Check(!visibility.ShouldClose(true));
            visibility.ContentDrawn();
            Check(!visibility.ShouldClose(false));
        });
        test("Floating launcher opens on release but never after drag even when returning to the origin", () =>
        {
            var gesture = new FloatingLauncherGesture();
            gesture.Press(new(10, 10));
            Check(!gesture.Move(new(11, 11), 4));
            Check(gesture.Release(true));
            gesture.Press(new(10, 10));
            Check(gesture.Move(new(15, 10), 4));
            Check(gesture.Move(new(10, 10), 4));
            Check(!gesture.Release(true));
            Check(!gesture.Release(true));
            gesture.Press(Vector2.Zero);
            Check(!gesture.Release(false));
            gesture.Press(Vector2.Zero);
            gesture.Reset();
            Check(!gesture.Release(true));
        });
        test("Floating launcher preference persists with other settings and fails closed for unsupported config", () =>
        {
            PluginPreferences? disk = null;
            var writes = 0;
            var prefs = new PluginPreferencesState(() => disk, value =>
{
    disk = value;
    writes++;
}, (_, _) => { });
            Check(!prefs.ShowFloatingLauncher.Value);
            prefs.ShowFloatingLauncher.Set(true);
            prefs.Privacy.SetMaskNames(true);
            prefs.SavePrefix("bags");
            prefs.ShowIngredientPatchTooltip.Set(false);
            Check(disk is { ShowFloatingLauncher: true, MaskNames: true, CommandPrefix: "bags", ShowIngredientPatchTooltip: false });
            var restored = new PluginPreferencesState(() => disk, _ => { }, (_, _) => { });
            Check(restored.ShowFloatingLauncher.Value);
            var failed = new PluginPreferencesState(() => new() { Version = 99 }, _ => writes++, (_, _) => { });
            var before = writes;
            failed.ShowFloatingLauncher.Set(true);
            Check(writes == before && failed.ShowFloatingLauncher.ErrorKey == "preferences.readOnly");
        });
    }
}
