using System.Numerics;

using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

internal static unsafe class TextChoiceImGuiTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Real ImGui map text buttons keep stable identity during label changes", () => WithContext(() =>
        {
            var label = "Region##kept (12.3, 45.6)";
            var position = Vector2.Zero;
            var other = Vector2.Zero;
            var hits = new List<int>();
            void Buttons()
            {
                if (TextChoice.Button("location1", label, new(250, 0)))
                    hits.Add(1);
                position = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
                if (TextChoice.Button("location2", label, new(250, 0)))
                    hits.Add(2);
                other = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
            }
            Frame(Buttons);
            Frame(Buttons);
            Mouse(position, true, Buttons);
            label = "Changed###literal (24.5, 31.7)";
            Mouse(position, false, Buttons);
            Mouse(other, true, Buttons);
            Mouse(other, false, Buttons);
            Check(hits.SequenceEqual([1, 2]), "Business IDs must survive dynamic text and duplicate labels.");
        }));
        test("Real ImGui literal buttons clip long map labels to available width", () => WithContext(() =>
        {
            Frame(() =>
            {
                var available = ImGui.GetContentRegionAvail().X;
                TextChoice.Button("long", new string('W', 300) + "##kept");
                Check(ImGui.GetItemRectSize().X <= available, "Long labels must not push controls out of the page.");
                ImGui.BeginDisabled();
                var clicked = TextChoice.Button("disabled", "Disabled map");
                ImGui.EndDisabled();
                Check(!clicked, "A disabled map action must not activate.");
            });
        }));
        test("Real ImGui text choices draw hash suffixes literally and preserve the hit item", () => WithContext(() =>
        {
            const string name = "Name##kept###also kept";
            Frame(() =>
            {
                var draw = ImGui.GetWindowDrawList();
                var available = ImGui.GetContentRegionAvail().X;
                var before = draw.VtxBuffer.Size;
                TextChoice.Draw("stable", name, false);
                var rendered = draw.VtxBuffer.Size - before;
                var size = ImGui.GetItemRectSize();
                before = draw.VtxBuffer.Size;
                draw.AddText(ImGui.GetItemRectMin(), ImGui.GetColorU32(ImGuiCol.Text), name);
                Check(rendered == draw.VtxBuffer.Size - before, "The full name must render as literal text.");
                Check(size.X >= available, "Drawing a name must preserve the full selectable hit area.");
                Check(size.X >= ImGui.CalcTextSize(name, false).X, "The full name must participate in sizing.");
            });
        }));

        test("Real ImGui checkboxes display and click literal hash suffixes", () => WithContext(() =>
        {
            const string name = "abc##one";
            var selected = false;
            var textPosition = Vector2.Zero;
            void Choice()
            {
                var draw = ImGui.GetWindowDrawList();
                var before = draw.VtxBuffer.Size;
                TextChoice.Checkbox("literal", name, ref selected);
                var literalVertices = draw.VtxBuffer.Size - before;
                var rect = ImGui.GetItemRectSize();
                Check(rect.X >= ImGui.CalcTextSize(name, false).X,
                    "The hash suffix must participate in the label width.");
                textPosition = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
                Check(literalVertices > 0, "The complete checkbox label must render.");
            }
            Frame(Choice);
            Frame(Choice);
            Mouse(textPosition, true, Choice);
            Mouse(textPosition, false, Choice);
            Check(selected, "Clicking the literal label must toggle its checkbox.");
        }));

        test("Real ImGui text choice IDs survive renaming and duplicate names stay separate", () => WithContext(() =>
        {
            var name = "Same##name";
            var first = Vector2.Zero;
            var second = Vector2.Zero;
            var hits = new List<int>();
            void Rows()
            {
                if (TextChoice.Draw("first", name, false))
                    hits.Add(1);
                first = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
                if (TextChoice.Draw("second", name, false))
                    hits.Add(2);
                second = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
            }
            Frame(Rows);
            Frame(Rows);
            Mouse(first, true, Rows);
            name = "Renamed###kept";
            Mouse(first, false, Rows);
            Check(hits.SequenceEqual([1]), "A name change must not redirect the active click.");
            Mouse(second, true, Rows);
            Mouse(second, false, Rows);
            Check(hits.SequenceEqual([1, 2]), "Identical names must retain independent business IDs.");
        }));

        test("Real ImGui disabled text choices cannot activate and keep their full hover target", () => WithContext(() =>
        {
            var position = Vector2.Zero;
            var activated = false;
            var hovered = false;
            void Row()
            {
                ImGui.BeginDisabled();
                try
                {
                    activated |= TextChoice.Draw("disabled", "Read only##name", false, showCheckmark: true);
                    position = ImGui.GetItemRectMax() - new Vector2(8, 8);
                    hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
                }
                finally
                {
                    ImGui.EndDisabled();
                }
            }
            Frame(Row);
            Frame(Row);
            Mouse(position, true, Row);
            Mouse(position, false, Row);
            Check(!activated && hovered, "Disabled text must keep an explainable hit area without accepting input.");
        }));

        test("Real ImGui text choices preserve keyboard focus after drawing the name", () => WithContext(() =>
        {
            ImGui.GetIO().ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard;
            var focused = false;
            for (var index = 0; index < 4; index++)
                Frame(() =>
                {
                    ImGui.SetKeyboardFocusHere();
                    TextChoice.Draw("keyboard", "Focused##name", false);
                    focused = ImGui.IsItemFocused();
                });
            Check(focused, "The submitted selectable must remain the focus target.");
        }));

        test("Real ImGui literal combo previews retain hash suffixes and keep arrow hit testing", () => WithContext(() =>
        {
            var combo = Vector2.Zero;
            var opened = false;
            void Choices()
            {
                var draw = ImGui.GetWindowDrawList();
                var before = draw.VtxBuffer.Size;
                ImGui.SetNextItemWidth(300);
                if (ImGui.BeginCombo("###native", "Prefix##suffix"))
                    ImGui.EndCombo();
                var nativeVertices = draw.VtxBuffer.Size - before;
                before = draw.VtxBuffer.Size;
                ImGui.SetNextItemWidth(300);
                if (TextChoice.BeginCombo("literal", "Prefix##suffix"))
                {
                    opened = true;
                    TextChoice.Draw("option", "Option##suffix", true);
                    ImGui.EndCombo();
                }
                var literalVertices = draw.VtxBuffer.Size - before;
                if (!opened)
                    Check(literalVertices > nativeVertices, "The hash suffix must be rendered in the preview.");
                combo = ImGui.GetItemRectMax() - new Vector2(8, ImGui.GetFrameHeight() * 0.5f);
            }
            Frame(Choices);
            Frame(Choices);
            Mouse(combo, true, Choices);
            Mouse(combo, false, Choices);
            Check(opened, "The preview must preserve the original combo arrow action.");
        }));

        test("Real ImGui long text options size the popup and allow repeated checked selections", () => WithContext(() =>
        {
            const string name = "LongName##WWWWWWWWWWWWWWWWWWWWWWWWWWWW";
            var first = Vector2.Zero;
            var second = Vector2.Zero;
            var selected = new HashSet<int>();
            var popupOpen = false;
            var open = true;
            var popupWidth = 0f;
            var requiredWidth = 0f;
            void Choices()
            {
                if (open)
                {
                    ImGui.OpenPopup("choices");
                    open = false;
                }
                if (ImGui.BeginPopup("choices"))
                {
                    if (TextChoice.Draw("first", name, selected.Contains(1),
                        ImGuiSelectableFlags.DontClosePopups, showCheckmark: true))
                        selected.Add(1);
                    first = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
                    if (TextChoice.Draw("second", name, selected.Contains(2),
                        ImGuiSelectableFlags.DontClosePopups, showCheckmark: true))
                        selected.Add(2);
                    second = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) * 0.5f;
                    popupWidth = ImGui.GetWindowSize().X;
                    requiredWidth = ImGui.CalcTextSize(name, false).X + ImGui.GetFrameHeight()
                        + ImGui.GetStyle().WindowPadding.X * 2;
                    ImGui.EndPopup();
                }
                popupOpen = ImGui.IsPopupOpen("choices");
            }
            Frame(Choices);
            Frame(Choices);
            Check(popupWidth >= requiredWidth, "The popup must size itself using the complete name.");
            Mouse(first, true, Choices);
            Mouse(first, false, Choices);
            Mouse(second, true, Choices);
            Mouse(second, false, Choices);
            Check(popupOpen && selected.SetEquals([1, 2]), "Both options must be clickable without closing the popup.");
        }));
    }

    private static void Mouse(Vector2 position, bool down, Action draw)
    {
        var io = ImGui.GetIO();
        io.AddMousePosEvent(position.X, position.Y);
        io.AddMouseButtonEvent(0, down);
        Frame(draw);
    }

    private static void Frame(Action draw)
    {
        ImGui.NewFrame();
        ImGui.SetNextWindowPos(new(20, 20), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new(360, 520), ImGuiCond.Always);
        ImGui.Begin("text choice tests", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoSavedSettings);
        try
        {
            draw();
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
            io.AddMousePosEvent(-100, -100);
            run();
        }
        finally
        {
            ImGui.DestroyContext(context);
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
