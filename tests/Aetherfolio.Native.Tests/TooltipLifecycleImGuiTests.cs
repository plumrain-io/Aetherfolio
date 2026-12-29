using System.Numerics;

using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

internal static unsafe class TooltipLifecycleImGuiTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Real ImGui structured inventory preview rows fit root bounds at multiple font scales", () => WithContext(() =>
        {
            foreach (var scale in new[] { 1f, 1.5f })
                foreach (var size in new[] { new Vector2(500, 600), new Vector2(230, 240) })
                {
                    ImGui.GetIO().FontGlobalScale = scale;
                    void Preview()
                    {
                        ImGui.TextUnformatted("source patch label");
                        var rows = Enumerable.Range(0, 18).Select(i => new AetherfolioTheme.TooltipRow(
                            i == 0 ? "Known holding total" : "Retainer " + i + new string('W', 60), "12,345", i == 0)).ToArray();
                        AetherfolioTheme.Tooltip("Historical holdings", heading: new("Item name", "Equipment - Lv.100", Rows: rows));
                    }
                    Frame(new(25, 35), draw: Preview, windowSize: size);
                    Frame(new(25, 35), draw: Preview, windowSize: size);
                    var window = ImGuiP.FindWindowByName("###Aetherfolio.Hover");
                    Check(window.Handle != null && window.Active);
                    Check(window.Pos.X >= 0 && window.Pos.Y >= 0
                        && window.Pos.X + window.Size.X <= size.X + 1 && window.Pos.Y + window.Size.Y <= size.Y + 1);
                    Check(window.ScrollMax.Y <= 1 && window.ScrollMax.X <= 1);
                    Frame(new(700, 500), draw: Preview, windowSize: size);
                    Check(!TooltipVisible());
                }
        }));
        test("Real ImGui item preview heading stays within narrow and wide roots and clears on leave", () => WithContext(() =>
        {
            foreach (var size in new[] { new Vector2(230, 180), new Vector2(500, 400), new Vector2(90, 80) })
            {
                void Preview()
                {
                    ImGui.TextUnformatted("source patch label");
                    AetherfolioTheme.Tooltip(new string('W', 2000), heading:
                        new("Item##literal " + new string('W', 120), "Equipment - Lv.100 - ilvl 700", new ImTextureID((nint)1)));
                }
                Frame(new(25, 35), draw: Preview, windowSize: size);
                Frame(new(25, 35), draw: Preview, windowSize: size);
                var window = ImGuiP.FindWindowByName("###Aetherfolio.Hover");
                Check(window.Handle != null && window.Active);
                Check(window.Pos.X >= 0 && window.Pos.Y >= 0
                    && window.Pos.X + window.Size.X <= size.X + 1 && window.Pos.Y + window.Size.Y <= size.Y + 1);
                Check(window.ScrollMax.Y <= 1 && window.ScrollMax.X <= 1);
                Frame(new(700, 500), draw: Preview, windowSize: size);
                Check(!TooltipVisible());
            }
        }));
        test("Real ImGui rejects unconditional tooltip requests away from the source item", () => WithContext(() =>
        {
            Frame(new(300, 200));
            Frame(new(300, 200));
            Check(!TooltipVisible());
        }));
        test("Real ImGui tooltip disappears after leaving its text while remaining inside AF", () => WithContext(() =>
        {
            Frame(new(25, 35));
            Frame(new(25, 35));
            Check(TooltipVisible());
            Frame(new(350, 200));
            Frame(new(350, 200));
            Check(!TooltipVisible());
            Frame(new(25, 35));
            Frame(new(25, 35));
            Check(TooltipVisible());
        }));
        test("Real ImGui disabled controls retain explanations only while actually hovered", () => WithContext(() =>
        {
            Frame(new(25, 35), disabled: true);
            Frame(new(25, 35), disabled: true);
            Check(TooltipVisible());
            Frame(new(350, 200), disabled: true);
            Frame(new(350, 200), disabled: true);
            Check(!TooltipVisible());
        }));
        test("Real ImGui captured row hover survives overlaid text and cannot be reused next frame", () => WithContext(() =>
        {
            AetherfolioTheme.TooltipTarget previous = default;
            void Row()
            {
                var start = ImGui.GetCursorPos();
                ImGui.Selectable("###source row", false, ImGuiSelectableFlags.AllowItemOverlap, new(250, 40));
                previous = AetherfolioTheme.CaptureTooltipTarget();
                ImGui.SetCursorPos(start);
                ImGui.TextUnformatted("short");
                Check(!ImGui.IsItemHovered());
                AetherfolioTheme.Tooltip("Row explanation", target: previous);
            }
            Frame(new(200, 35), draw: Row);
            Frame(new(200, 35), draw: Row);
            Check(TooltipVisible());
            Frame(new(350, 200), afterItem: () => AetherfolioTheme.Tooltip("Old row", target: previous));
            Check(!TooltipVisible());
        }));
        test("Real ImGui captured hover does not show behind an open popup", () => WithContext(() =>
        {
            Frame(new(25, 35));
            Frame(new(25, 35));
            Check(TooltipVisible());
            void Popup()
            {
                ImGui.TextUnformatted("source patch label");
                var target = AetherfolioTheme.CaptureTooltipTarget();
                ImGui.OpenPopup("blocking popup");
                if (ImGui.BeginPopup("blocking popup"))
                {
                    ImGui.TextUnformatted("popup content");
                    ImGui.EndPopup();
                }
                AetherfolioTheme.Tooltip("Behind popup", target: target);
            }
            Frame(new(25, 35), draw: Popup);
            Frame(new(25, 35), draw: Popup);
            Check(!TooltipVisible());
        }));
        test("Real ImGui keyboard focus explanations require explicit opt in", () => WithContext(() =>
        {
            ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
            var allowFocused = true;
            var focused = false;
            void Button()
            {
                ImGui.SetKeyboardFocusHere();
                ImGui.Button("source button");
                focused = ImGui.IsItemFocused();
                AetherfolioTheme.Tooltip("Keyboard explanation", allowFocused: allowFocused);
            }
            for (var frame = 0; frame < 3; frame++)
                Frame(new(350, 200), draw: Button);
            Check(focused && TooltipVisible());
            allowFocused = false;
            Frame(new(350, 200), draw: Button);
            Check(focused && !TooltipVisible());
        }));
        test("Real ImGui tooltip drawing preserves table position and scroll", () => WithContext(() =>
        {
            Vector2? origin = null;
            for (var frame = 0; frame < 6; frame++)
            {
                Frame(frame % 2 == 0 ? new(25, 35) : new(350, 200), afterItem: () =>
                {
                    var before = ImGui.GetCursorScreenPos();
                    AetherfolioTheme.Tooltip("Another request with a different length.");
                    Check(ImGui.GetCursorScreenPos() == before);
                    origin ??= before;
                    Check(origin.Value == before);
                    Check(ImGui.BeginTable("stable table", 1, ImGuiTableFlags.ScrollY, new(250, 180)));
                    try
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted("table row");
                        Check(ImGui.GetScrollY() == 0);
                    }
                    finally
                    {
                        ImGui.EndTable();
                    }
                });
            }
        }));
    }

    private static bool TooltipVisible()
    {
        var window = ImGuiP.FindWindowByName("###Aetherfolio.Hover");
        return window.Handle != null && window.Active;
    }

    private static void Frame(Vector2 mouse, bool disabled = false, Action? afterItem = null, Action? draw = null,
        Vector2? windowSize = null)
    {
        ImGui.GetIO().AddMousePosEvent(mouse.X, mouse.Y);
        ImGui.NewFrame();
        ImGui.SetNextWindowPos(Vector2.Zero, ImGuiCond.Always);
        ImGui.SetNextWindowSize(windowSize ?? new(500, 400), ImGuiCond.Always);
        ImGui.Begin("tooltip lifecycle", ImGuiWindowFlags.NoSavedSettings);
        try
        {
            using var style = AetherfolioTheme.Content();
            using var area = AetherfolioTheme.TooltipArea();
            ImGui.SetCursorPos(new(20, 30));
            if (draw is not null)
            {
                draw();
            }
            else
            {
                ImGui.BeginDisabled(disabled);
                try
                {
                    ImGui.TextUnformatted("source patch label");
                }
                finally
                {
                    ImGui.EndDisabled();
                }
                // 故意无条件调用，验证公共入口而不是仅验证某一个调用方的if。
                AetherfolioTheme.Tooltip("A source explanation");
            }
            afterItem?.Invoke();
        }
        finally
        {
            ImGui.End();
            ImGui.Render();
        }
    }

    private static void WithContext(Action run)
    {
        var context = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.DisplaySize = new(800, 600);
            io.DeltaTime = 1f / 60;
            io.Fonts.AddFontDefault();
            byte* pixels;
            int width, height;
            io.Fonts.GetTexDataAsRGBA32(0, &pixels, &width, &height);
            run();
        }
        finally
        {
            ImGui.DestroyContext(context);
        }
    }

    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Tooltip lifecycle assertion failed.");
    }
}
