using System.Numerics;

using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

internal static unsafe class FloatingLauncherImGuiTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Real launcher keeps workspace and menu clicks independent and never activates after a drag", () => WithContext(() =>
        {
            var bar = new FloatingLauncherBar();
            var workspace = new Vector2(48, 48);
            foreach (var count in new[] { 0, 3 })
            {
                var result = Frame(bar, count);
                var menu = new Vector2(32 + result.Size.X - 8, 48);
                Require(Click(bar, count, workspace) == FloatingLauncherAction.OpenWorkspace, "Workspace click changed meaning after minimization.");
                Require(Click(bar, count, menu) == FloatingLauncherAction.OpenMenu, "Menu control did not activate independently.");
                ImGui.GetIO().AddMousePosEvent(workspace.X, workspace.Y);
                Frame(bar, count);
                ImGui.GetIO().AddMouseButtonEvent(0, true);
                Frame(bar, count);
                ImGui.GetIO().AddMousePosEvent(workspace.X + 40, workspace.Y + 20);
                Require(Frame(bar, count).Drag != Vector2.Zero, "Drag did not start.");
                ImGui.GetIO().AddMousePosEvent(workspace.X, workspace.Y);
                Frame(bar, count);
                ImGui.GetIO().AddMouseButtonEvent(0, false);
                Require(Frame(bar, count).Action == FloatingLauncherAction.None, "Returning a drag to its origin caused a click.");
            }
        }));
        test("Real launcher exact input rectangle stays compact across font scales and small viewports", () => WithContext(() =>
        {
            foreach (var scale in new[] { .8f, 1f, 1.5f, 2f })
            {
                ImGui.GetIO().FontGlobalScale = scale;
                foreach (var available in new[] { new Vector2(800, 600), new Vector2(120, 90) })
                {
                    foreach (var count in new[] { 0, 1, 12 })
                    {
                        var result = Frame(new(), count, available);
                        Require(result.Size.X <= available.X && result.Size.Y <= available.Y, "Launcher exceeds its viewport.");
                        Require(result.Right <= 32 + result.Size.X + 1 && result.Bottom <= 32 + result.Size.Y + 1,
                            "The launcher added a hidden input strip outside its visible rectangle.");
                        Require(result.Size.Y <= 34 * scale, "Launcher gained unnecessary height.");
                    }
                }
            }
        }));
        test("Recovery rows keep full clickable targets stable ids and bounded long titles in an edge popup", () => WithContext(() =>
        {
            var ids = new Dictionary<int, uint>();
            foreach (var size in new[] { new Vector2(900, 600), new Vector2(300, 200), new Vector2(900, 600) })
                for (var iteration = 0; iteration < 3; iteration++)
                {
                    ImGui.GetIO().DisplaySize = size;
                    ImGui.NewFrame();
                    ImGui.Begin("recovery host", ImGuiWindowFlags.NoSavedSettings);
                    if (iteration == 0)
                        ImGui.OpenPopup("recovery");
                    var viewport = ImGui.GetMainViewport();
                    var maximum = Vector2.Min(new Vector2(240, 180), viewport.WorkSize);
                    ImGui.SetNextWindowSizeConstraints(Vector2.One, maximum);
                    ImGui.SetNextWindowPos(ViewportBounds.Popup(viewport.WorkPos + viewport.WorkSize - new Vector2(80, 32),
                        new(80, 32), maximum, viewport.WorkPos, viewport.WorkSize));
                    if (ImGui.BeginPopup("recovery"))
                    {
                        for (var index = 0; index < 12; index++)
                        {
                            var id = "window." + index;
                            var stable = ImGui.GetID("###restore." + id);
                            if (ids.TryGetValue(index, out var old))
                                Require(old == stable, "Recovery identity changed after resizing.");
                            ids[index] = stable;
                            FloatingLauncherBar.RecoveryEntry(id, new string('W', 160) + "##literal", "*", ImGui.GetFont(), 200);
                            Require(Math.Abs(ImGui.GetItemRectSize().X - 200) <= 10, "Long titles expanded their click area.");
                        }
                        var bounded = ViewportBounds.Clamp(ImGui.GetWindowPos(), ImGui.GetWindowSize(), viewport.WorkPos, viewport.WorkSize);
                        ImGui.SetWindowPos(bounded);
                        if (iteration > 0)
                        {
                            Require(ImGui.GetWindowSize().X <= maximum.X && ImGui.GetWindowSize().Y <= maximum.Y, "Recovery popup escaped constraints.");
                            Require(ImGui.GetScrollMaxY() > 0, "Many recovery entries did not remain scrollable.");
                        }
                        ImGui.EndPopup();
                    }
                    ImGui.End();
                    ImGui.Render();
                }
            Require(ids.Count == 12 && ids.Values.Distinct().Count() == 12, "Recovery entries lost stable independent ids.");
        }));
        test("Workspace height budget retains useful list and detail areas or a compact detach row", () =>
        {
            foreach (var height in new[] { 200f, 400f, 800f, 400f, 800f })
            {
                var body = WorkspaceLayout.StackedBodyHeight(height, 250, 220, 8);
                Require(height < 478 ? body == 0 : body >= 250 && height - body - 8 >= 220,
                    "A short workspace created an unusable stacked detail area.");
            }
            Require(WorkspaceLayout.NavigationWidth(900, 210, 360, 1, 230) == 230, "Measured navigation labels were clipped.");
            var preferred = 300f;
            Require(WorkspaceLayout.NavigationWidth(700, preferred, 500, 1) == 192 && preferred == 300,
                "A temporary navigation constraint changed its preferred width.");
        });
    }

    private static FloatingLauncherAction Click(FloatingLauncherBar bar, int count, Vector2 point)
    {
        ImGui.GetIO().AddMousePosEvent(point.X, point.Y);
        Frame(bar, count);
        ImGui.GetIO().AddMouseButtonEvent(0, true);
        Frame(bar, count);
        ImGui.GetIO().AddMouseButtonEvent(0, false);
        return Frame(bar, count).Action;
    }

    private static (FloatingLauncherAction Action, Vector2 Drag, Vector2 Size, float Right, float Bottom) Frame(
        FloatingLauncherBar bar, int count, Vector2? available = null)
    {
        ImGui.NewFrame();
        var size = FloatingLauncherBar.Measure(count, available ?? new Vector2(800, 600));
        ImGui.SetNextWindowPos(new(32, 32), ImGuiCond.Always);
        ImGui.SetNextWindowSize(size, ImGuiCond.Always);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowMinSize, Vector2.One);
        ImGui.Begin("launcher", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove);
        var action = bar.Draw(size, count, null, false, false, "Workspace", "Windows", out var drag);
        var right = ImGui.GetItemRectMax().X;
        var bottom = ImGui.GetItemRectMax().Y;
        ImGui.End();
        ImGui.PopStyleVar(2);
        ImGui.Render();
        return (action, drag, size, right, bottom);
    }

    private static void WithContext(Action action)
    {
        var context = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.DisplaySize = new(1000, 800);
            io.DeltaTime = 1f / 60;
            io.Fonts.AddFontDefault();
            byte* pixels;
            int width, height;
            io.Fonts.GetTexDataAsRGBA32(0, &pixels, &width, &height);
            action();
        }
        finally { ImGui.DestroyContext(context); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
