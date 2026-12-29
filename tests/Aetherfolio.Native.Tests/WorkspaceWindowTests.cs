using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

internal static unsafe class WorkspaceWindowTests
{
    private sealed class TestWindow(TextLocalizer? text = null) : WorkspaceWindow(
        text ?? new TextLocalizer(UiText.LoadAll()), "app.title", "test.workspace")
    {
        public int Closed;
        public string Draft = "unsaved";
        public override void OnClose() => Closed++;
        public override void Draw() => RepairRestoredBounds();
    }

    public static void Register(Action<string, Action> test)
    {
        test("Workspace updates the visible title before Begin without changing its ID or closing minimized drafts", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var window = new TestWindow(text) { IsOpen = true };
            Require(window.WindowName == "以太手札###test.workspace");
            Require(text.SetLocale("en-US") && window.DrawConditions());
            Require(window.WindowName == "Aetherfolio###test.workspace");
            window.Minimize();
            Require(text.SetLocale("zh-CN") && window.RecoveryTitle == "以太手札");
            Require(!window.DrawConditions() && window.IsMinimized);
            window.Restore();
            Require(window.DrawConditions() && window.WindowName == "以太手札###test.workspace");
            Require(window.Closed == 0 && window.Draft == "unsaved");
        });
        test("Workspace minimizes without closing and restores only the requested window and draft", () =>
        {
            var first = new TestWindow();
            var second = new TestWindow();
            first.Restore();
            second.Restore();
            first.TitleBarButtons.Single().Click(ImGuiMouseButton.Right);
            Require(!first.IsMinimized);
            first.TitleBarButtons.Single().Click(ImGuiMouseButton.Left);
            second.Minimize();
            Require(first.IsOpen && first.IsMinimized && !first.DrawConditions());
            Require(first.Closed == 0 && first.Draft == "unsaved");
            first.Restore();
            Require(first.IsOpen && !first.IsMinimized && first.DrawConditions());
            Require(first.Draft == "unsaved" && second.IsMinimized && first.ForceMainWindow);
            Require(first.Flags.HasFlag(ImGuiWindowFlags.NoCollapse) && first.Collapsed == false);
            first.IsOpen = false;
            first.Minimize();
            Require(!first.IsMinimized);
        });
        test("Viewport clamp handles translated work areas stale positions and growing recovery rectangles", () =>
        {
            var origin = new Vector2(-900, 80);
            var available = new Vector2(700, 500);
            Require(ViewportBounds.Clamp(new(-400, 500), new(48), origin, available) == new Vector2(-400, 500));
            Require(ViewportBounds.Clamp(new(2000, -2000), new(48), origin, available) == new Vector2(-248, 80));
            Require(ViewportBounds.Clamp(new(-248, 532), new(280, 300), origin, available) == new Vector2(-480, 280));
            Require(ViewportBounds.Clamp(new(float.NaN, float.PositiveInfinity), new(48), origin, available) == origin);
            Require(ViewportBounds.Clamp(new(2000), new(1000), origin, available) == origin);
            Require(ViewportBounds.Popup(new(-248, 532), new(48), new(280, 300), origin, available) == new Vector2(-480, 232));
            Require(ViewportBounds.Popup(origin, new(90, 30), new(280, 300), origin, available) == origin + new Vector2(0, 30));
        });
        test("Real ImGui restored workspace uses actual rectangle and current main viewport after resize", () =>
        {
            var context = ImGui.CreateContext();
            try
            {
                var io = ImGui.GetIO();
                io.IniFilename = null;
                io.DeltaTime = 1f / 60;
                io.Fonts.AddFontDefault();
                byte* pixels;
                int width, height;
                io.Fonts.GetTexDataAsRGBA32(0, &pixels, &width, &height);
                var window = new TestWindow();
                foreach (var viewportSize in new[] { new Vector2(1200, 900), new Vector2(700, 500), new Vector2(420, 320) })
                {
                    io.DisplaySize = viewportSize;
                    ImGui.NewFrame();
                    window.Restore();
                    Require(window.DrawConditions());
                    if (window.SizeConstraints is { } constraints)
                        ImGui.SetNextWindowSizeConstraints(constraints.MinimumSize, constraints.MaximumSize);
                    ImGui.SetNextWindowPos(new(4000, 3000), ImGuiCond.Always);
                    ImGui.SetNextWindowSize(new(900, 700), ImGuiCond.Always);
                    ImGui.Begin(window.WindowName, ImGuiWindowFlags.NoSavedSettings);
                    window.Draw();
                    var position = ImGui.GetWindowPos();
                    var size = ImGui.GetWindowSize();
                    var viewport = ImGui.GetMainViewport();
                    if (position.X < viewport.WorkPos.X || position.Y < viewport.WorkPos.Y
                        || position.X + size.X > viewport.WorkPos.X + viewport.WorkSize.X + 1
                        || position.Y + size.Y > viewport.WorkPos.Y + viewport.WorkSize.Y + 1)
                        throw new InvalidOperationException($"position={position};size={size};work={viewport.WorkPos}/{viewport.WorkSize};display={viewportSize}");
                    ImGui.End();
                    ImGui.Render();
                }
            }
            finally { ImGui.DestroyContext(context); }
        });
    }

    private static void Require(bool condition)
    {
        if (!condition)
            throw new InvalidOperationException("Workspace visibility or viewport boundary assertion failed.");
    }
}
