using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

internal static unsafe class SettingsAboutImGuiTests
{
    public static void Register(Action<string, Action> test)
        => test("About reflows with missing artwork and only explicit button clicks select the correct GitHub destination", Validate);

    private static void Validate()
    {
        var context = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.DisplaySize = new(1600, 900);
            io.DeltaTime = 1f / 60;
            io.Fonts.AddFontDefault();
            byte* pixels;
            int width, height;
            io.Fonts.GetTexDataAsRGBA32(0, &pixels, &width, &height);
            var text = new TextLocalizer(UiText.LoadAll());
            foreach (var locale in new[] { "en-US", "zh-CN" })
            {
                text.SetLocale(locale);
                foreach (var scale in new[] { 1f, 1.5f })
                {
                    io.FontGlobalScale = scale;
                    Frame(1000);
                    var wide = Frame(1000);
                    Frame(250);
                    var narrow = Frame(250);
                    Require(narrow.Top > wide.Top, $"Expected stacked logo at {locale}, scale {scale}.");
                    Frame(1000, ImGuiWindowFlags.HorizontalScrollbar);
                    Frame(250, ImGuiWindowFlags.HorizontalScrollbar);
                    Frame(250, ImGuiWindowFlags.HorizontalScrollbar);
                    Require(Frame(1000).Link is null, "Drawing alone must not open a link.");
                    Require(Click(new(50, 50)) is null, "Branding must not act as an unlabeled link.");
                    foreach (var (index, suffix) in new[] { (0, ""), (1, "/issues"), (2, "/releases") })
                        Require(Click(wide.Buttons[index])?.Url.AbsoluteUri == "https://github.com/plumrain-io/Aetherfolio" + suffix,
                            $"Unexpected destination for button {index}, {locale}, scale {scale}.");
                }
            }

            ProjectLink? Click(Vector2 point)
            {
                io.AddMousePosEvent(point.X, point.Y);
                Frame(1000);
                io.AddMouseButtonEvent(0, true);
                Require(Frame(1000).Link is null, "A press without a release must not open a link.");
                io.AddMouseButtonEvent(0, false);
                return Frame(1000).Link;
            }

            (ProjectLink? Link, float Top, Vector2[] Buttons) Frame(float pageWidth, ImGuiWindowFlags flags = ImGuiWindowFlags.None)
            {
                ImGui.NewFrame();
                ImGui.SetNextWindowPos(new(20, 20), ImGuiCond.Always);
                ImGui.SetNextWindowSize(new(pageWidth, 400), ImGuiCond.Always);
                ImGui.Begin("about", ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoTitleBar | flags);
                try
                {
                    using var theme = AetherfolioTheme.Content();
                    using var area = AetherfolioTheme.TooltipArea();
                    var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
                    var link = SettingsAbout.Draw(text, null);
                    Require(ImGui.GetItemRectMax().X <= right + 1,
                        $"Content overflows at {text.Locale}, scale {io.FontGlobalScale}, width {pageWidth}: {ImGui.GetItemRectMax().X} > {right}.");
                    var min = ImGui.GetItemRectMin();
                    var x = min.X;
                    var y = ImGui.GetItemRectMax().Y - ImGui.GetFrameHeight() / 2;
                    var buttons = new List<Vector2>();
                    foreach (var id in new[] { "repository", "issues", "releases" })
                    {
                        var size = ImGui.CalcTextSize(text.T("settings.about." + id)).X + ImGui.GetStyle().FramePadding.X * 2;
                        buttons.Add(new(x + size / 2, y));
                        x += size + ImGui.GetStyle().ItemSpacing.X;
                    }
                    return (link, min.Y, buttons.ToArray());
                }
                finally { ImGui.End(); ImGui.Render(); }
            }
        }
        finally { ImGui.DestroyContext(context); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
