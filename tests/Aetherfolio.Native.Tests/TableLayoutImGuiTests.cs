using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

internal static partial class LocalTableImGuiTests
{
    private static void RegisterLayoutTests(Action<string, Action> test)
    {
        test("Real ImGui checkboxes, headers, item icons and text share a center and an exact clipped row stride",
            () => WithContext(() =>
            {
                var state = new LocalTableState();
                foreach (var scale in new[] { 1f, 1.3f, 1.85f, 2f })
                {
                    LayoutFrame(scale, () => CheckRecipeRows(state));
                    LayoutFrame(scale, () => CheckRecipeRows(state, scroll: true));
                    LayoutFrame(scale, () => CheckRecipeRows(state, scrolled: true));
                }
            }));
        test("Real ImGui personal and retainer crystal grids keep all 18 slots and the final quantity inside the clip rect",
            () => WithContext(() =>
            {
                var text = new TextLocalizer(UiText.LoadAll());
                foreach (var locale in new[] { "zh-CN", "en-US" })
                {
                    text.SetLocale(locale);
                    foreach (var scale in new[] { 1f, 1.3f, 1.85f, 2f })
                        foreach (var mode in new[] { "personal", "retainer", "narrow" })
                            LayoutFrame(scale, () => CheckCrystalGrid(text, mode));
                }
            }));
        test("Real ImGui related recipes shrink after filtering and leave only overflowing material trees scrolling",
            () => WithContext(() =>
            {
                foreach (var scale in new[] { 1f, 1.85f })
                    foreach (var rows in new[] { 1, 3, 90, 1 })
                        foreach (var treeLines in new[] { 0, 8, 120, 8 })
                            for (var frame = 0; frame < 3; frame++)
                                LayoutFrame(scale, () => CheckRelatedLayout(rows, treeLines, frame == 2));
            }));
    }

    private static void LayoutFrame(float scale, Action draw)
    {
        var io = ImGui.GetIO();
        io.DisplaySize = new(2048, 1600);
        io.FontGlobalScale = scale;
        ImGui.NewFrame();
        ImGui.SetNextWindowPos(new(0, 0), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new(1800, 1450), ImGuiCond.Always);
        ImGui.Begin("layout verification", ImGuiWindowFlags.NoSavedSettings);
        try
        {
            using var theme = Theme.Content();
            draw();
        }
        finally
        {
            ImGui.End();
            ImGui.Render();
        }
    }

    private static unsafe void CheckRecipeRows(LocalTableState state, bool scroll = false, bool scrolled = false)
    {
        var flags = (AdaptiveTable.Flags & ~ImGuiTableFlags.SizingFixedFit) | ImGuiTableFlags.SizingStretchProp;
        Check(ImGui.BeginTable("recipe", 3, flags, new(720, 420), 1100));
        try
        {
            ImGui.SetScrollX(scroll ? 96 : 0);
            AdaptiveTable.SetupColumn("", 1, Theme.Space(34), Theme.Space(34), flags: ImGuiTableColumnFlags.NoSort);
            AdaptiveTable.SetupColumn("Recipe", 2, 220, 160);
            AdaptiveTable.SetupColumn("Status", 3, 90, 90, stretchWeight: 1);
            AdaptiveTable.FreezeIdentity(0, 2, ImGui.GetContentRegionAvail().X);
            var layout = new TableRowLayout(Theme.Space(24));
            var table = ImGuiP.GetCurrentTable();
            var selected = false;
            var checkCenter = 0f;
            var glyphY = 0f;
            state.DrawHeaders(new Dictionary<uint, string> { [1] = "select", [2] = "name", [3] = "status" }, () =>
            {
                ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
                ImGui.TableNextColumn();
                layout.FirstColumnCheckbox("###all", ref selected);
                checkCenter = (ImGui.GetItemRectMin().X + ImGui.GetItemRectMax().X) * .5f;
                var headerY = ImGui.GetItemRectMin().Y;
                Check(Math.Abs(headerY - table.RowPosY1 - ImGui.GetStyle().CellPadding.Y) < 1 || scrolled);
                ImGui.TableNextColumn();
                layout.AlignText();
                ImGui.TableHeader("Recipe");
                if (!scrolled)
                {
                    var vertices = ImGui.GetWindowDrawList().VtxBuffer;
                    Check(vertices.Size >= 4);
                    glyphY = vertices.Data[vertices.Size - 4].Pos.Y - headerY;
                }
                ImGui.TableNextColumn();
                layout.AlignText();
                ImGui.TableHeader("Status");
            });
            Check(table.FreezeRowsRequest == 2 && table.FreezeColumnsRequest == 0);
            var expected = ImGui.GetFrameHeight() + ImGui.GetStyle().CellPadding.Y * 2;
            Check(Math.Abs(table.RowPosY2 - table.RowPosY1 - expected) <= 1);
            if (scrolled)
            {
                Check(ImGui.GetScrollX() >= 95);
                return;
            }
            var first = table.Columns.Data[0];
            Check(Math.Abs(checkCenter - (table.OuterRect.Min.X + first.MaxX) * .5f) <= 1);
            LocalTableUi.DrawFilterRow(state, [new("select", false), new("name"), new("status")]);
            var filterBottom = ImGui.GetItemRectMax().Y;
            var lastTop = 0f;
            for (var i = 0; i < 4; i++)
            {
                ImGui.TableNextRow(ImGuiTableRowFlags.None, layout.Height);
                ImGui.TableSetColumnIndex(1);
                var top = ImGui.GetCursorScreenPos().Y;
                var center = top + layout.ContentHeight * .5f;
                if (i == 0)
                    Check(top - filterBottom >= ImGui.GetStyle().ItemSpacing.Y + ImGui.GetStyle().CellPadding.Y);
                else
                    Check(Math.Abs(top - lastTop - layout.Height) < .5f);
                lastTop = top;
                var origin = ImGui.GetCursorPos();
                ImGui.Selectable("###hit" + i, false, ImGuiSelectableFlags.AllowDoubleClick, new(0, layout.ContentHeight));
                ImGui.SetCursorPos(origin);
                layout.Align(Theme.Space(20));
                ImGui.Dummy(new(Theme.Space(20)));
                Check(Math.Abs(ImGui.GetItemRectMin().Y + ImGui.GetItemRectSize().Y * .5f - center) <= 1);
                layout.SameLineText(origin.Y);
                ImGui.TextUnformatted("Recipe");
                Check(Math.Abs(ImGui.GetItemRectMin().Y + ImGui.GetItemRectSize().Y * .5f - center) <= 1);
                var vertices = ImGui.GetWindowDrawList().VtxBuffer;
                Check(vertices.Size >= 4);
                Check(Math.Abs(vertices.Data[vertices.Size - 4].Pos.Y - top - glyphY) <= 1);
                ImGui.TableNextColumn();
                origin = ImGui.GetCursorPos();
                ImGui.Selectable("###status" + i, false, ImGuiSelectableFlags.AllowDoubleClick, new(0, layout.ContentHeight));
                ImGui.SetCursorPos(origin);
                layout.AlignText();
                ImGui.TextUnformatted("Status");
                Check(Math.Abs(ImGui.GetItemRectMin().Y + ImGui.GetItemRectSize().Y * .5f - center) <= 1);
                Check(ImGui.TableSetColumnIndex(0));
                layout.FirstColumnCheckbox("###row" + i, ref selected);
                Check(Math.Abs(checkCenter - (ImGui.GetItemRectMin().X + ImGui.GetItemRectMax().X) * .5f) <= 1);
                Check(Math.Abs(center - ImGui.GetItemRectMin().Y - ImGui.GetItemRectSize().Y * .5f) <= 1);
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private static void CheckRelatedLayout(int rows, int treeLines, bool settled)
    {
        var area = Theme.Space(320);
        Check(ImGui.BeginChild("results", new(Theme.Space(710), area)));
        try
        {
            var start = ImGui.GetCursorPosY();
            var line = ImGui.GetTextLineHeight() + ImGui.GetStyle().CellPadding.Y * 2;
            Check(RelatedRecipeLayout.BeginTable(rows, treeLines > 0));
            try
            {
                for (var i = 0; i < 5; i++)
                    ImGui.TableSetupColumn("column" + i);
                ImGui.TableHeadersRow();
                var clipper = ImGui.ImGuiListClipper();
                try
                {
                    clipper.Begin(rows);
                    while (clipper.Step())
                        for (var row = clipper.DisplayStart; row < clipper.DisplayEnd; row++)
                        {
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();
                            TextChoice.Draw("item" + row, "Recipe", false);
                            ImGui.TableSetColumnIndex(4);
                            ImGui.SmallButton("Materials###tree" + row);
                        }
                }
                finally
                {
                    clipper.End();
                    clipper.Destroy();
                }
                if (settled && rows == 90)
                    Check(ImGui.GetScrollMaxY() > 0);
            }
            finally
            {
                ImGui.EndTable();
            }
            var used = ImGui.GetCursorPosY() - start - ImGui.GetStyle().ItemSpacing.Y;
            if (rows <= 3)
                Check(Math.Abs(used - (rows + 1) * line) <= rows + 2);
            if (treeLines > 0)
            {
                Check(used <= area * .5f);
                Check(RelatedRecipeLayout.BeginTree(5));
                try
                {
                    var branches = Enumerable.Range(1, treeLines - 1)
                        .Select(i => new RecipeTreeNode((uint)i, 1, 1, null, RecipeTreeStop.None, [])).ToArray();
                    var root = new RecipeTreeNode(200, 1, 1, null, RecipeTreeStop.None, branches);
                    RecipeTreeRenderer.Draw("related.selected.tree", root, true, true, _ => "branch", _ => "1",
                        (key, _) => key, (_, _) => { });
                    if (settled && rows == 1)
                        Check((ImGui.GetScrollMaxY() > 0) == (treeLines == 120));
                }
                finally
                {
                    ImGui.EndChild();
                }
            }
            if (settled)
                Check(ImGui.GetScrollMaxY() == 0);
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    private static void CheckCrystalGrid(TextLocalizer text, string mode)
    {
        using var spacing = new StyleScope().Var(ImGuiStyleVar.CellPadding, new Vector2(Theme.Space(3), Theme.Space(2)));
        var grid = new CrystalGrid(text, Theme.Space(42));
        var bag = 5 * (Theme.Space(42) + ImGui.GetStyle().CellPadding.X * 2);
        var gap = Theme.Space(18);
        var left = 2 * bag + gap;
        var threshold = left + gap + grid.Width;
        Check(StoragePageArrangement.Choose(threshold + 1, bag, gap, 4, grid.Width).CrystalsBeside);
        Check(!StoragePageArrangement.Choose(threshold - 1, bag, gap, 4, grid.Width).CrystalsBeside);
        var width = mode switch
        {
            "retainer" => Math.Max(grid.Width, bag),
            "narrow" => MathF.Ceiling(grid.Width * .72f),
            _ => grid.Width
        };
        using var outer = new StyleScope();
        if (mode == "retainer")
            outer.Var(ImGuiStyleVar.CellPadding, new Vector2(Theme.Space(6)));
        Check(ImGui.BeginTable(mode, 2, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoHostExtendX));
        try
        {
            ImGui.TableSetupColumn("bags", ImGuiTableColumnFlags.WidthFixed, left);
            ImGui.TableSetupColumn("crystals", ImGuiTableColumnFlags.WidthFixed, width);
            ImGui.TableNextColumn();
            ImGui.Dummy(new(left, 20));
            ImGui.TableNextColumn();
            var positions = new Dictionary<int, Vector2>();
            var quantity = ImGui.CalcTextSize(9999.ToString("N0", text.Culture)).X;
            grid.Draw(index =>
            {
                ImGui.Button("###slot", grid.SlotSize);
                var min = ImGui.GetItemRectMin();
                var max = ImGui.GetItemRectMax();
                var draw = ImGui.GetWindowDrawList();
                Check(min.X >= draw.GetClipRectMin().X - .5f && max.X <= draw.GetClipRectMax().X + .5f);
                Check(max.X - quantity - 2 >= min.X);
                positions.Add(index, min);
            });
            Check(positions.Count == 18);
            for (var i = 0; i < 6; i++)
            {
                if (mode != "narrow")
                {
                    Check(positions[i].X < positions[i + 6].X && positions[i + 6].X < positions[i + 12].X);
                    Check(positions[i].Y == positions[i + 6].Y && positions[i].Y == positions[i + 12].Y);
                }
                else
                    Check(positions[i].Y < positions[i + 12].Y);
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }
}
