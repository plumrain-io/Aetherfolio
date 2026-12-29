using System.Numerics;

using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

internal static class ItemNameGestureImGuiTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Real ImGui name double click is captured before active row blocks overlaid text", () => WithRow(row =>
        {
            Click(row);
            Check(row.Selected == 0 && row.Gesture.PendingSelectionId == 42);
            Click(row);
            Check(row.Copies == 1 && row.BlockedTextDoubleClicks == 1);
            Advance(row);
            Check(row.Selected == 0 && row.Gesture.PendingSelectionId == 0 && row.Copies == 1);
        }));

        test("Real ImGui narrow name single click stays highlighted then opens detail once", () => WithRow(row =>
        {
            Click(row);
            Check(row.Selected == 0 && row.Gesture.PendingSelectionId == 42);
            Advance(row);
            Check(row.Selected == 42 && row.DetailSelections == 1 && row.Copies == 0);
            Advance(row);
            Check(row.DetailSelections == 1);
        }));

        test("Real ImGui copy setting off and wide rows keep immediate single click selection", () =>
        {
            WithRow(row =>
            {
                row.CopyEnabled = false;
                Click(row);
                Check(row.Selected == 42 && row.Copies == 0 && row.Gesture.PendingSelectionId == 0);
            });
            WithRow(row =>
            {
                row.Narrow = false;
                Click(row);
                Check(row.Selected == 42 && row.Gesture.PendingSelectionId == 0);
                Click(row);
                Check(row.Copies == 1 && row.DetailSelections == 1);
            });
        });

        test("Real ImGui copy excludes tree arrow and other column hit targets", () =>
        {
            WithRow(row =>
            {
                row.LabelStart = row.NamePosition.X + 100;
                Click(row);
                Click(row);
                Check(row.Copies == 0);
            });
            WithRow(row =>
            {
                ImGui.GetIO().AddMousePosEvent(row.OtherPosition.X, row.OtherPosition.Y);
                Frame(row);
                Click(row);
                Click(row);
                Check(row.Copies == 0 && row.Gesture.PendingSelectionId == 0);
            });
        });

        test("Real ImGui name copy excludes blank space after the actual label", () => WithRow(row =>
        {
            row.LabelEnd = row.NamePosition.X - 1;
            Click(row);
            Click(row);
            Check(row.Copies == 0);
        }));

        test("Real ImGui checkbox clicks do not activate the adjacent item name or detail", () => WithRow(row =>
        {
            row.Narrow = false;
            ImGui.GetIO().AddMousePosEvent(row.OtherPosition.X, row.OtherPosition.Y);
            Frame(row);
            Click(row);
            Click(row);
            Check(row.Selected == 0 && row.DetailSelections == 0 && row.Copies == 0);
        }));

        test("Real ImGui pending name selection is cancellable without retaining or replaying rows", () => WithRow(row =>
        {
            Click(row);
            row.Gesture.CancelSelection();
            Advance(row);
            Check(row.Selected == 0 && row.Gesture.PendingSelectionId == 0);
            Click(row);
            ImGui.GetIO().AddMousePosEvent(row.OtherPosition.X, row.OtherPosition.Y);
            Frame(row);
            Click(row);
            Advance(row);
            Check(row.Selected == 0 && row.Gesture.PendingSelectionId == 0);
        }));
    }

    private static void Click(Row row)
    {
        ImGui.GetIO().AddMouseButtonEvent(0, true);
        Frame(row);
        ImGui.GetIO().AddMouseButtonEvent(0, false);
        Frame(row);
    }

    private static void Advance(Row row)
    {
        for (var frame = 0; frame < 24; frame++)
        {
            Frame(row);
        }
    }

    private static void Frame(Row row)
    {
        ImGui.NewFrame();
        ImGui.SetNextWindowPos(Vector2.Zero, ImGuiCond.Always);
        ImGui.SetNextWindowSize(new(800, 600), ImGuiCond.Always);
        ImGui.Begin("name gesture", ImGuiWindowFlags.NoSavedSettings);
        try
        {
            row.Draw();
        }
        finally
        {
            ImGui.End();
            ImGui.Render();
        }
    }

    private static unsafe void WithRow(Action<Row> run)
    {
        // 独立进程的真实 ImGui 输入；不连接游戏、不读取或更改系统剪贴板。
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
            var row = new Row();
            Frame(row);
            Frame(row);
            io.AddMousePosEvent(row.NamePosition.X, row.NamePosition.Y);
            Frame(row);
            run(row);
        }
        finally
        {
            ImGui.DestroyContext(context);
        }
    }

    private sealed class Row
    {
        public ItemNameGesture Gesture { get; } = new();
        public bool CopyEnabled = true;
        public bool Narrow = true;
        public uint Selected;
        public int Copies;
        public int DetailSelections;
        public int BlockedTextDoubleClicks;
        public float? LabelStart;
        public float? LabelEnd;
        public Vector2 NamePosition;
        public Vector2 OtherPosition;
        private bool otherSelected;

        public void Draw()
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                Gesture.CancelSelection();
            }
            if (Selected != 0 && Narrow)
            {
                ImGui.TextUnformatted("Detail");
                return;
            }

            Check(ImGui.BeginTable("rows", 2, ImGuiTableFlags.SizingFixedFit));
            try
            {
                ImGui.TableSetupColumn("Name", ImGuiTableColumnFlags.WidthFixed, 250);
                ImGui.TableSetupColumn("Other", ImGuiTableColumnFlags.WidthFixed, 150);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var position = ImGui.GetCursorPos();
                var clicked = ImGui.Selectable("###name", Selected == 42 || Gesture.PendingSelectionId == 42,
                    ImGuiSelectableFlags.AllowDoubleClick, new(0, 24));
                NamePosition = ImGui.GetItemRectMin() + new Vector2(40, 12);
                if (ItemNameGesture.IsCopyRequested(CopyEnabled, LabelStart, LabelEnd))
                {
                    Copies++;
                    Gesture.CancelSelection();
                }
                else if (clicked)
                {
                    if (Narrow && CopyEnabled)
                    {
                        Gesture.SelectAfterDoubleClick(42);
                    }
                    else
                    {
                        Select();
                    }
                }
                ImGui.SetCursorPos(position);
                ImGui.TextUnformatted("Recipe output");
                if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left)
                    && !ItemNameGesture.IsCopyRequested(true))
                {
                    BlockedTextDoubleClicks++;
                }
                ImGui.TableNextColumn();
                ImGui.Checkbox("###other", ref otherSelected);
                OtherPosition = ImGui.GetItemRectMin() + new Vector2(5, 5);
            }
            finally
            {
                ImGui.EndTable();
            }
            if (Gesture.TakeSelection() == 42)
            {
                Select();
            }
        }

        private void Select()
        {
            Selected = 42;
            DetailSelections++;
        }
    }

    private static void Check(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Item name input assertion failed.");
        }
    }
}
