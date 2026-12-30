using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

internal static class AdaptiveWorkspaceTests
{
    public static unsafe void Register(Action<string, Action> test)
    {
        test("Workspace budgets preserve measured minima and restore preferred widths after temporary constraints", () =>
        {
            foreach (var scale in new[] { .8f, 1f, 1.5f, 2f })
            {
                var nav = WorkspaceLayout.NavigationWidth(960 * scale, 290 * scale, 700 * scale, scale);
                Check(nav <= 252 * scale + .1f && nav >= 128 * scale);
                Check(WorkspaceLayout.NavigationWidth(960 * scale, 164 * scale, 700 * scale, scale, 164 * scale) == 164 * scale);
                Check(WorkspaceLayout.NavigationWidth(960 * scale, 140 * scale, 700 * scale, scale, 230 * scale) == 230 * scale);
                var narrow = WorkspaceLayout.Calculate(700 * scale, true, 450 * scale, 360 * scale, 330 * scale, 8 * scale);
                Check(narrow.SideBySide && narrow.BodyWidth >= 360 * scale && narrow.DetailWidth >= 330 * scale);
                var wide = WorkspaceLayout.Calculate(1100 * scale, true, 450 * scale, 360 * scale, 330 * scale, 8 * scale);
                Check(wide.DetailWidth == 450 * scale);
                var stacked = WorkspaceLayout.Calculate(680 * scale, true, 450 * scale, 360 * scale, 330 * scale, 8 * scale);
                Check(!stacked.SideBySide && stacked.BodyWidth == 680 * scale);
                Check(WorkspaceLayout.NavigationWidth(1500 * scale, 290 * scale, 700 * scale, scale) == 290 * scale);
            }
        });
        test("Recipe notebook tree arrows expand without changing selection; names select the exact scope", () => WithContext(() =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            var tree = new RecipeNotebookPicker();
            var furniture = new RecipeSpecialSection(new(2, 1045), "Housing", "Furniture", 2);
            tree.SetSections([null, furniture, furniture, RecipeSpecialSection.Cosmic]);
            var io = ImGui.GetIO();
            var start = System.Numerics.Vector2.Zero;
            float line = 0, indent = 0;
            (RecipeNotebookFilter Notebook, RecipeSpecialFilter? Section)? Frame()
            {
                ImGui.NewFrame();
                ImGui.SetNextWindowSize(new(440, 420), ImGuiCond.Always);
                ImGui.Begin("notebook options", ImGuiWindowFlags.NoSavedSettings);
                try
                {
                    start = ImGui.GetCursorScreenPos();
                    line = ImGui.GetTextLineHeightWithSpacing();
                    indent = ImGui.GetStyle().IndentSpacing;
                    return tree.DrawOptions(text, RecipeNotebookFilter.All, null);
                }
                finally
                {
                    ImGui.End();
                    ImGui.Render();
                }
            }
            (RecipeNotebookFilter Notebook, RecipeSpecialFilter? Section)? Click(int row, float offset)
            {
                io.AddMousePosEvent(start.X + offset, start.Y + line * row + 5);
                Frame();
                io.AddMouseButtonEvent(0, true);
                var result = Frame();
                io.AddMouseButtonEvent(0, false);
                Frame();
                return result;
            }
            Frame();
            Check(Click(3, 5) is null);
            Check(Click(4, indent + 5) is null);
            Check(Click(5, 120) == (RecipeNotebookFilter.Special, furniture.Key));
            Check(Click(4, 120) == (RecipeNotebookFilter.Special, new RecipeSpecialFilter(2)));
            Check(Click(3, 120) is { Notebook: RecipeNotebookFilter.Special, Section: null });
            Check(Click(6, 120) == (RecipeNotebookFilter.Special, RecipeSpecialSection.Cosmic.Key));
            Check(Click(7, 120) is { Notebook: RecipeNotebookFilter.Master, Section: null });
            Check(tree.Preview(text, RecipeNotebookFilter.Special, furniture.Key) == "Housing / Furniture");
            Check(tree.Preview(text, RecipeNotebookFilter.Special, new(2)) == "Housing");
            Check(text.SetLocale("en-US"));
            Check(tree.Preview(text, RecipeNotebookFilter.Special, RecipeSpecialSection.Cosmic.Key) == "Cosmic Exploration");
        }));
        test("Item quantity presentation distinguishes HQ applicability unknown and confirmed zero", () =>
        {
            var nq = Row(false, false, 8812);
            var onlyNq = nq with
            {
                CatalogQualities = new(nq, null, true, false)
            };
            Check(ItemTablePresentation.Quantity(onlyNq, x => x.Current.Quantity, x => x.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)) == "8,812");
            var hqCapable = Row(true, false, 20);
            var hq = Row(true, true, 0);
            var merged = hqCapable with
            {
                CatalogQualities = new(hqCapable, hq, true, true)
            };
            Check(ItemTablePresentation.Quantity(merged, x => x.Current.Quantity, x => x.ToString()) == "20 / 0 HQ");
            Check(ItemTablePresentation.Quantity(merged with
            {
                CatalogQualities = new(hqCapable, null, true, false)
            },
                x => x.Current.Quantity, x => x.ToString()) == "20 / ? HQ");
            Check(ItemTablePresentation.Retain(merged, _ => "unset") == "—");
            Check(ItemTablePresentation.Retain(hqCapable with
            {
                HasPolicy = true,
                Tags = ["keep"]
            }, _ => "unset") == "—");
            var policy = hq with
            {
                HasPolicy = true,
                RetainQuantity = 9
            };
            Check(ItemTablePresentation.Retain(merged with
            {
                CatalogQualities = new(hqCapable, policy, true, true)
            }, x => x.RetainQuantity.ToString()) == "HQ: 9");
        });
        test("Real ImGui adaptive columns retain identity filters multi-sort width and preferences across width changes", () => WithContext(() =>
        {
            var state = new LocalTableState();
            state.SetFilter("tag", "keep");
            state.AcceptSortSpecs([new("tag", 0, true), new("count", 1, false)], true);
            uint tableId = 0;
            var cleared = false;
            var keys = new Dictionary<uint, string> { [3] = "item", [5] = "count", [9] = "tag" };
            void Frame(float width, bool tag, Action? after = null, bool reset = false, Action? beforeLayout = null)
            {
                ImGui.NewFrame();
                ImGui.SetNextWindowPos(new(0, 0), ImGuiCond.Always);
                ImGui.SetNextWindowSize(new(width, 450), ImGuiCond.Always);
                ImGui.Begin("adaptive test", ImGuiWindowFlags.NoSavedSettings);
                try
                {
                    Check(ImGui.BeginTable("stable", 3, AdaptiveTable.Flags, new(0, 300), Math.Max(width - 16, 580)));
                    try
                    {
                        if (reset)
                            AdaptiveTable.ResetColumns();
                        beforeLayout?.Invoke();
                        AdaptiveTable.SetupColumn("Item", 3, 200, 170, flags: ImGuiTableColumnFlags.NoReorder, resetWidth: reset);
                        AdaptiveTable.SetupColumn("Count", 5, 130, 90, resetWidth: reset);
                        AdaptiveTable.SetupColumn("Tags", 9, 220, 120, tag, resetWidth: reset);
                        AdaptiveTable.FreezeIdentity(1, 1, width - 16);
                        state.DrawHeaders(keys, preserveHiddenSorts: true);
                        LocalTableUi.DrawFilterRow(state, [new("item"), new("count"), new("tag")]);
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted("A long readable name");
                        var table = ImGuiP.GetCurrentTable();
                        if (tableId == 0)
                            tableId = table.ID;
                        Check(table.ID == tableId && state.Filter("tag") == "keep");
                        Check(table.Columns.Data[0].WidthGiven >= 170 && table.Columns.Data[1].WidthGiven >= 90,
                            $"width={width}, item={table.Columns.Data[0].WidthGiven}, count={table.Columns.Data[1].WidthGiven}, requested={table.Columns.Data[1].WidthRequest}");
                        Check(cleared ? state.Sorts.Count == 0
                            : state.Sorts.SequenceEqual([new LocalTableSort("tag", 0, true), new("count", 1, false)]));
                        after?.Invoke();
                    }
                    finally
                    {
                        ImGui.EndTable();
                    }
                }
                finally
                {
                    ImGui.End();
                    ImGui.Render();
                }
            }
            Frame(1000, true);
            Frame(1000, true, beforeLayout: () => ImGuiP.TableSetColumnWidth(1, 168));
            Frame(1000, true);
            Frame(380, false);
            Frame(380, false, () =>
            {
                var table = ImGuiP.GetCurrentTable();
                Check(table.Columns.Data[1].WidthRequest >= 167);
                Check(table.Columns.Data[2].IsEnabled == 0 && ImGui.GetScrollMaxX() > 0);
                Check(table.Columns.Data[2].UserID == 9);
            });
            Frame(380, false, beforeLayout: () => ImGuiP.TableSetColumnWidth(1, 2));
            Frame(1000, true);
            Frame(1000, true, () =>
            {
                var table = ImGuiP.GetCurrentTable();
                Check(table.Columns.Data[2].IsEnabled != 0 && table.Columns.Data[1].WidthGiven >= 90);
                Check(table.Columns.Data[2].SortOrder == 0);
            });
            Frame(1000, true, beforeLayout: () => ImGuiP.TableSetColumnWidth(0, 700));
            Frame(380, false, () => Check(ImGuiP.GetCurrentTable().FreezeColumnsRequest == 0));
            state.AcceptSortSpecs([], true);
            cleared = true;
            Frame(1000, true, reset: true);
            Frame(1000, true, () =>
            {
                var width = ImGuiP.GetCurrentTable().Columns.Data[1].WidthRequest;
                Check(Math.Abs(width - 130) < 1, "reset count width=" + width);
            });
        }));
        test("Adaptive columns keep automatic widths separate from a user's larger width", () => WithContext(() =>
        {
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(new(0, 0), ImGuiCond.Always);
            ImGui.SetNextWindowSize(new(900, 300), ImGuiCond.Always);
            ImGui.Begin("bounded columns", ImGuiWindowFlags.NoSavedSettings);
            try
            {
                Check(ImGui.BeginTable("bounded.columns", 2, AdaptiveTable.Flags, new(0, 220), 900));
                try
                {
                    AdaptiveTable.SetupColumn("Recipe", 1, 220, 180);
                    AdaptiveTable.SetupColumn("Class", 2, 170, 70);
                    ImGuiP.TableSetColumnWidth(1, 420);
                    var table = ImGuiP.GetCurrentTable();
                    ImGui.TableNextRow();
                    Check(table.Columns.Data[1].WidthGiven >= 419,
                        "manual class column width=" + table.Columns.Data[1].WidthGiven);
                }
                finally
                {
                    ImGui.EndTable();
                }
            }
            finally
            {
                ImGui.End();
                ImGui.Render();
            }
        }));
        test("Adaptive tables let an explicit stretch column absorb remaining recipe-list width", () => WithContext(() =>
        {
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(new(0, 0), ImGuiCond.Always);
            ImGui.SetNextWindowSize(new(900, 300), ImGuiCond.Always);
            ImGui.Begin("stretch columns", ImGuiWindowFlags.NoSavedSettings);
            try
            {
                var flags = (AdaptiveTable.Flags & ~ImGuiTableFlags.SizingFixedFit) | ImGuiTableFlags.SizingStretchProp;
                Check(ImGui.BeginTable("stretch.columns", 2, flags, new(0, 220), 900));
                try
                {
                    AdaptiveTable.SetupColumn("Recipe", 1, 220, 180,
                        flags: ImGuiTableColumnFlags.WidthStretch, stretchWeight: 1f);
                    AdaptiveTable.SetupColumn("Class", 2, 70, 60);
                    // ImGui computes WidthGiven when the table starts laying out a row,
                    // not while columns are only being declared.
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var table = ImGuiP.GetCurrentTable();
                    Check(table.Columns.Data[0].WidthGiven > table.Columns.Data[1].WidthGiven * 3,
                        $"stretch recipe={table.Columns.Data[0].WidthGiven}; class={table.Columns.Data[1].WidthGiven}");
                }
                finally
                {
                    ImGui.EndTable();
                }
            }
            finally
            {
                ImGui.End();
                ImGui.Render();
            }
        }));
        test("Adaptive tables retain an explicit resize on a stretch column", () => WithContext(() =>
        {
            var widths = new List<float>();
            var flags = (AdaptiveTable.Flags & ~ImGuiTableFlags.SizingFixedFit) | ImGuiTableFlags.SizingStretchProp;
            void Frame(bool resize)
            {
                ImGui.NewFrame();
                ImGui.SetNextWindowPos(new(0, 0), ImGuiCond.Always);
                ImGui.SetNextWindowSize(new(900, 300), ImGuiCond.Always);
                ImGui.Begin("stretch resize", ImGuiWindowFlags.NoSavedSettings);
                try
                {
                    Check(ImGui.BeginTable("stretch.resize", 2, flags, new(0, 220), 900));
                    try
                    {
                        AdaptiveTable.SetupColumn("Recipe", 1, 220, 180,
                            flags: ImGuiTableColumnFlags.WidthStretch, stretchWeight: 1f);
                        AdaptiveTable.SetupColumn("Class", 2, 70, 60);
                        if (resize)
                            ImGuiP.TableSetColumnWidth(0, 180);
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        var table = ImGuiP.GetCurrentTable();
                        widths.Add(table.Columns.Data[0].WidthGiven);
                    }
                    finally
                    {
                        ImGui.EndTable();
                    }
                }
                finally
                {
                    ImGui.End();
                    ImGui.Render();
                }
            }
            Frame(false);
            Frame(true);
            Frame(false);
            Check(widths.Count == 3 && widths[1] <= widths[0] - 50 && widths[2] <= widths[1] + 1,
                $"stretch widths={string.Join(',', widths)}");
        }));
        test("Adaptive column drag stops at the real minimum and preserves manual expansion", () => WithContext(() =>
        {
            var io = ImGui.GetIO();
            var widths = new List<float>();
            var border = default(System.Numerics.Vector2);
            var tableState = new LocalTableState();
            var flags = AdaptiveTable.Flags;
            void Frame()
            {
                ImGui.NewFrame();
                ImGui.SetNextWindowPos(new(0, 0), ImGuiCond.Always);
                ImGui.SetNextWindowSize(new(900, 300), ImGuiCond.Always);
                ImGui.Begin("stretch mouse resize", ImGuiWindowFlags.NoSavedSettings);
                try
                {
                    Check(ImGui.BeginTable("stretch.mouse.resize", 2, flags, new(0, 220), 900));
                    try
                    {
                        AdaptiveTable.SetupColumn("Recipe", 1, 220, 180);
                        AdaptiveTable.SetupColumn("Class", 2, 70, 60);
                        tableState.DrawHeaders(new Dictionary<uint, string> { [1] = "recipe", [2] = "class" });
                        var headerY = ImGuiP.GetCurrentTable().RowPosY1 + ImGui.GetFrameHeight() * .5f;
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted("Recipe");
                        var table = ImGuiP.GetCurrentTable();
                        widths.Add(table.Columns.Data[0].WidthGiven);
                        border = new(table.Columns.Data[0].MaxX, headerY);
                    }
                    finally
                    {
                        ImGui.EndTable();
                    }
                }
                finally
                {
                    ImGui.End();
                    ImGui.Render();
                }
            }
            Frame();
            io.AddMousePosEvent(border.X - 1, border.Y);
            Frame();
            io.AddMouseButtonEvent(0, true);
            Frame();
            io.AddMousePosEvent(border.X - 151, border.Y);
            Frame();
            Frame();
            Check(Math.Abs(widths[^1] - 180) < 1,
                $"shrinking below the declared minimum should stop at 180: {string.Join(',', widths)}");
            io.AddMouseButtonEvent(0, false);
            Frame();
            Check(Math.Abs(widths[^1] - widths[^2]) < 1,
                $"minimum width bounced on release: {string.Join(',', widths)}");

            var expandedBorder = border;
            io.AddMousePosEvent(expandedBorder.X - 1, expandedBorder.Y);
            Frame();
            io.AddMouseButtonEvent(0, true);
            Frame();
            io.AddMousePosEvent(expandedBorder.X + 229, expandedBorder.Y);
            Frame();
            Frame();
            Check(widths[^1] > 340,
                $"manual width should exceed the 340 automatic suggestion: {string.Join(',', widths)}");
            io.AddMouseButtonEvent(0, false);
            Frame();
            var expanded = widths[^1];
            Frame();
            Check(Math.Abs(widths[^1] - expanded) < 1,
                $"manual expansion did not persist: {string.Join(',', widths)}");
        }));
        test("Adaptive table header freeze does not pin identity columns", () => WithContext(() =>
        {
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(new(0, 0), ImGuiCond.Always);
            ImGui.SetNextWindowSize(new(900, 300), ImGuiCond.Always);
            ImGui.Begin("header freeze", ImGuiWindowFlags.NoSavedSettings);
            try
            {
                Check(ImGui.BeginTable("header.freeze", 3, AdaptiveTable.Flags, new(0, 220), 900));
                try
                {
                    AdaptiveTable.SetupColumn("Select", 1, 54, 54);
                    AdaptiveTable.SetupColumn("Recipe", 2, 220, 180);
                    AdaptiveTable.SetupColumn("Job", 3, 70, 60);
                    AdaptiveTable.FreezeIdentity(0, 2, 900);
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var table = ImGuiP.GetCurrentTable();
                    Check(table.FreezeColumnsRequest == 0 && table.FreezeRowsRequest == 2,
                        $"freeze columns={table.FreezeColumnsRequest}, rows={table.FreezeRowsRequest}");
                }
                finally
                {
                    ImGui.EndTable();
                }
            }
            finally
            {
                ImGui.End();
                ImGui.Render();
            }
        }));
    }

    private static ItemBrowseRow Row(bool canHq, bool hq, long quantity)
    {
        var count = new InventoryCount(quantity, DataQuality.Fresh);
        return new(new(1, "Sample", "Material", canHq), new(1, hq), count, 1, [], false, 0, false);
    }
    private static unsafe void WithContext(Action run)
    {
        var context = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.DisplaySize = new(1600, 1000);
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
    private static void Check(bool value, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? expression = null)
    {
        if (!value)
            throw new Exception("Adaptive workspace assertion: " + expression);
    }
}
