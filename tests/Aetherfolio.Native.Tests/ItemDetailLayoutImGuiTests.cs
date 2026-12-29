using System.Numerics;

using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

internal static unsafe class ItemDetailLayoutImGuiTests
{
    public static void Register(Action<string, Action> test)
    {
        foreach (var scale in new[] { 1f, 1.5f })
            foreach (var width in new[] { 420f, 760f, 1100f })
            {
                var testScale = scale;
                var testWidth = width;
                test($"Real ImGui detail components fit width {width} at font scale {scale}",
                    () => Validate(testWidth, testScale));
            }
    }

    private static void Validate(float width, float scale)
    {
        var context = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.DisplaySize = new(1800, 1600);
            io.DeltaTime = 1f / 60;
            io.Fonts.AddFontDefault();
            byte* pixels;
            int pixelWidth, pixelHeight;
            io.Fonts.GetTexDataAsRGBA32(0, &pixels, &pixelWidth, &pixelHeight);
            io.FontGlobalScale = scale;
            for (var frame = 0; frame < 3; frame++)
            {
                ImGui.NewFrame();
                ImGui.SetNextWindowSize(new(width, 1200), ImGuiCond.Always);
                ImGui.Begin("detail layout", ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.HorizontalScrollbar);
                try
                {
                    using var theme = AetherfolioTheme.Content();
                    var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
                    Vector2 previousMax = default;
                    var wrapped = false;
                    foreach (var label in new[] { "Copy name", "Link item", "Crafting sources", "Achievement reward", "Gathering log" })
                    {
                        if (previousMax != default)
                            ActionFlow.Next(label);
                        ImGui.Button(label);
                        var min = ImGui.GetItemRectMin();
                        var max = ImGui.GetItemRectMax();
                        Require(max.X <= right + 1, "An action extends beyond the content area.");
                        if (previousMax != default)
                        {
                            wrapped |= min.Y >= previousMax.Y;
                            Require(min.X >= previousMax.X || min.Y >= previousMax.Y, "Actions overlap.");
                        }
                        previousMax = max;
                    }
                    if (width <= 420)
                        Require(wrapped, "Narrow toolbars must wrap.");
                    ItemPropertyRow.Draw("Long equipment restriction with multiple supported jobs",
                        "Lv.100 / item level 750 / two dye channels");
                    for (var index = 0; index < 12; index++)
                        ItemPropertyRow.Draw("Attribute " + index, "12345");
                    if (frame > 0)
                        Require(ImGui.GetScrollMaxX() <= 1, "Properties caused unexpected horizontal scrolling.");
                }
                finally
                {
                    ImGui.End();
                    ImGui.Render();
                }
            }
        }
        finally
        {
            ImGui.DestroyContext(context);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
