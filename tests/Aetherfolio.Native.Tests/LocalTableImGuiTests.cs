using Aetherfolio.Core;
using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

internal static partial class LocalTableImGuiTests
{
    private static readonly Dictionary<uint, string> Columns = new() { [10] = "map", [20] = "level", [30] = "action" };

    public static void Register(Action<string, Action> test)
    {
        RegisterLayoutTests(test);
        test("Real ImGui item name opens one row menu and dispatches once to the original quality after sorting",
            () => WithContext(() => CheckItemRowMenu("name")));
        test("Real ImGui item quantity opens the same single row menu without selecting the cell",
            () => WithContext(() => CheckItemRowMenu("armory")));
        test("Real ImGui item quantity keeps one menu with frozen name, horizontal scrolling and hidden last column",
            () => WithContext(() => CheckItemRowMenu("saddlebag", narrow: true)));
        test("Real ImGui scrolling tables restore distinct nonzero page offsets after reentry", () => WithContext(() =>
        {
            var saved = new[] { 372f, 113f };
            float current = 0;
            void ScrollFrame(int page, bool restore)
            {
                ImGui.NewFrame();
                ImGui.SetNextWindowPos(System.Numerics.Vector2.Zero, ImGuiCond.Always);
                ImGui.SetNextWindowSize(new(800, 600), ImGuiCond.Always);
                ImGui.Begin("page scroll test", ImGuiWindowFlags.NoSavedSettings);
                try
                {
                    Check(ImGui.BeginTable("page." + page, 2, ImGuiTableFlags.ScrollY, new(0, 200)));
                    try
                    {
                        if (restore)
                            ImGui.SetScrollY(saved[page]);
                        ImGui.TableSetupColumn("Name");
                        ImGui.TableSetupColumn("Count");
                        ImGui.TableSetupScrollFreeze(0, 1);
                        ImGui.TableHeadersRow();
                        for (var row = 0; row < 100; row++)
                        {
                            ImGui.TableNextRow(ImGuiTableRowFlags.None, 24);
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted("Item " + row);
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted("1");
                        }
                        current = ImGui.GetScrollY();
                        if (!restore)
                            saved[page] = current;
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
            ScrollFrame(0, false);
            saved[0] = 372;
            ScrollFrame(0, true);
            ScrollFrame(0, false);
            Check(Math.Abs(current - 372) < 1);
            ScrollFrame(1, true);
            ScrollFrame(1, false);
            Check(Math.Abs(current - 113) < 1 && Math.Abs(saved[0] - 372) < 1);
            ScrollFrame(0, true);
            ScrollFrame(0, false);
            Check(Math.Abs(current - 372) < 1 && Math.Abs(saved[1] - 113) < 1);
        }));
        test("Real ImGui venture layouts preserve readable item columns across narrow compact and full transitions", () =>
            WithContext(() =>
            {
                var ids = new Dictionary<int, uint>();
                foreach (var logicalWidth in new[] { 930f, 700f, 410f, 930f, 410f, 700f })
                    for (var frame = 0; frame < 3; frame++)
                        VentureLayoutFrame(logicalWidth, ids);
                Check(ids.Count == 3 && ids.Values.Distinct().Count() == 3);
            }));

        test("Retainer venture filters remain stored and active through full compact narrow and expanded layouts", () =>
            WithContext(() =>
            {
                var rows = new[]
                {
                    (Id: 1, Item: "Maple", Task: "Carpenter", Quantities: "10 / 15", Duration: "60", ItemLevel: "700", Gathering: "900"),
                    (Id: 2, Item: "Oak", Task: "Miner", Quantities: "5 / 10", Duration: "60", ItemLevel: "700", Gathering: "600")
                };
                var table = new LocalTableStateModel();
                table.SetFilter("gathering", "900");
                var projection = new LocalTableProjection<(int Id, string Item, string Task, string Quantities,
                    string Duration, string ItemLevel, string Gathering)>();
                IReadOnlyList<LocalTableColumn<(int Id, string Item, string Task, string Quantities,
                    string Duration, string ItemLevel, string Gathering)>> Columns()
                    =>
                    [
                        new("item", x => x.Item, (a, b) => StringComparer.Ordinal.Compare(a.Item, b.Item)),
                        new("task", x => x.Task, (a, b) => StringComparer.Ordinal.Compare(a.Task, b.Task)),
                        new("quantities", x => x.Quantities, (a, b) => StringComparer.Ordinal.Compare(a.Quantities, b.Quantities)),
                        new("duration", x => x.Duration, (a, b) => StringComparer.Ordinal.Compare(a.Duration, b.Duration)),
                        new("itemLevel", x => x.ItemLevel, (a, b) => StringComparer.Ordinal.Compare(a.ItemLevel, b.ItemLevel)),
                        new("gathering", x => x.Gathering, (a, b) => StringComparer.Ordinal.Compare(a.Gathering, b.Gathering))
                    ];

                foreach (var width in new[] { 930f, 700f, 410f, 700f, 930f })
                {
                    var layout = RetainerVentureLayout.ForWidth(width);
                    table.ReconcileFilters(RetainerVentureLayout.FilterKeys);
                    var visibleKeys = layout.Narrow ? new[] { "item", "task" }
                        : layout.Compact ? new[] { "item", "task", "quantities", "duration" }
                        : RetainerVentureLayout.FilterKeys;
                    var hidden = RetainerVentureLayout.FilterKeys.Count(key => !visibleKeys.Contains(key, StringComparer.Ordinal)
                        && !string.IsNullOrWhiteSpace(table.Filter(key)));
                    Check(hidden == (layout.Mode == 0 ? 0 : 1));
                    Check(table.Filter("gathering") == "900");
                    var matches = projection.Get(rows, table, Columns, context: layout.Mode.ToString());
                    Check(matches.Select(x => x.Id).SequenceEqual([1]));
                }
            }));

        test("Real ImGui privacy toggles preserve active filters without editing or dropping hidden conditions", () =>
            WithContext(() =>
            {
                var state = new LocalTableState();
                state.SetFilter("map", "name##literal");
                state.SetFilter("hidden", "900");
                foreach (var masked in new[] { false, true, false })
                {
                    Frame(state, () =>
                    {
                        Check(!LocalTableUi.DrawFilterRow(state,
                            [new("map", Sensitive: masked), new("level"), new("action", false)],
                            allFilterableColumns: ["map", "level", "hidden"]));
                    });
                    Check(state.Filter("map") == "name##literal");
                    Check(state.Filter("hidden") == "900");
                }
            }));
        test("User tag names with ImGui separators render literally without changing checkbox identity", () =>
            WithContext(() =>
            {
                var names = new[] { "prefix##suffix", "##leading" };
                var checkboxIds = new List<uint>();
                var labelSizes = new List<System.Numerics.Vector2>();
                var firstLabelCenter = System.Numerics.Vector2.Zero;
                ImGui.NewFrame();
                ImGui.SetNextWindowSize(new(500, 300), ImGuiCond.Always);
                ImGui.Begin("literal tag labels", ImGuiWindowFlags.NoSavedSettings);
                try
                {
                    for (var index = 0; index < names.Length; index++)
                    {
                        Check(TagRegistry.IsValidName(names[index]));
                        ImGui.PushID(index);
                        try
                        {
                            checkboxIds.Add(ImGui.GetID("###assigned"));
                            var assigned = false;
                            ImGui.Checkbox("###assigned", ref assigned);
                            ImGui.SameLine();
                            var labelSize = ImGui.CalcTextSize(names[index], false);
                            labelSizes.Add(labelSize);
                            TextChoice.ClickableLabel("assigned.label", names[index]);
                            Check(Math.Abs(ImGui.GetItemRectSize().X - labelSize.X) < 1);
                            if (index == 0)
                                firstLabelCenter = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
                        }
                        finally
                        {
                            ImGui.PopID();
                        }
                    }
                }
                finally
                {
                    ImGui.End();
                    ImGui.Render();
                }
                Check(checkboxIds.Count == 2 && checkboxIds[0] != checkboxIds[1]
                    && labelSizes[0].X > 0 && labelSizes[1].X > 0);

                ImGui.GetIO().AddMousePosEvent(firstLabelCenter.X, firstLabelCenter.Y);
                var activated = false;
                void ClickFrame()
                {
                    ImGui.NewFrame();
                    ImGui.Begin("literal tag labels", ImGuiWindowFlags.NoSavedSettings);
                    try
                    {
                        ImGui.PushID(0);
                        try
                        {
                            var assigned = false;
                            ImGui.Checkbox("###assigned", ref assigned);
                            ImGui.SameLine();
                            activated |= TextChoice.ClickableLabel("assigned.label", names[0]);
                        }
                        finally
                        {
                            ImGui.PopID();
                        }
                    }
                    finally
                    {
                        ImGui.End();
                        ImGui.Render();
                    }
                }
                ClickFrame();
                ImGui.GetIO().AddMouseButtonEvent(0, true);
                ClickFrame();
                ImGui.GetIO().AddMouseButtonEvent(0, false);
                ClickFrame();
                Check(activated, "Literal tag text is no longer clickable.");
            }));

        test("Real ImGui table restores both sort arrows before headers and keeps them across clean frames", () =>
            WithPreferences((state, _) => WithContext(() =>
            {
                for (var frame = 0; frame < 8; frame++)
                    Frame(state, () =>
                    {
                        var specs = ImGui.TableGetSortSpecs();
                        Check(specs.SpecsCount == 2);
                        Check(specs.Specs[0].ColumnUserID == 20 && specs.Specs[0].SortDirection == ImGuiSortDirection.Descending);
                        Check(specs.Specs[1].ColumnUserID == 10 && specs.Specs[1].SortDirection == ImGuiSortDirection.Ascending);
                        CheckArrowFields();
                        // IsSorted 输出标志在下一次布局更新；箭头本帧读取列的方向和顺序。
                        if (frame > 0)
                        {
                            Check((ImGui.TableGetColumnFlags(0) & ImGuiTableColumnFlags.IsSorted) != 0);
                            Check((ImGui.TableGetColumnFlags(1) & ImGuiTableColumnFlags.IsSorted) != 0);
                        }
                    });
            })));

        test("Real ImGui user sort changes and explicit unsort replace restored preferences", () =>
            WithPreferences((state, store) => WithContext(() =>
            {
                Frame(state, () => { });
                Frame(state, () => Check(state.Sorts.Single() == new LocalTableSort("map", 0, true)),
                    beforeHeaders: () => ImGuiP.TableSetColumnSortDirection(0, ImGuiSortDirection.Descending, false));
                Frame(state, () => Check(state.Sorts.Count == 0 && ImGui.TableGetSortSpecs().SpecsCount == 0),
                    beforeHeaders: () => ImGuiP.TableSetColumnSortDirection(0, ImGuiSortDirection.None, false));
                Check(store.Flush());
                Check(new LocalTableState("items", new LocalTableStateStore(store.FilePath)).Sorts.Count == 0);
            })));

        test("Real ImGui header mouse clicks update ascending descending and unsorted managed state", () =>
            WithPreferences((state, _) => WithContext(() =>
            {
                System.Numerics.Vector2 position = default;
                Frame(state, () => position = HeaderPosition());
                ImGui.GetIO().AddMousePosEvent(position.X, position.Y);
                Frame(state, () => { });
                foreach (var expected in new[]
                {
                    new LocalTableSort("map", 0, true),
                    null,
                    new LocalTableSort("map", 0, false)
                })
                {
                    ImGui.GetIO().AddMouseButtonEvent(0, true);
                    Frame(state, () => { });
                    ImGui.GetIO().AddMouseButtonEvent(0, false);
                    Frame(state, () => { });
                    Check(expected is null ? state.Sorts.Count == 0 : state.Sorts.SequenceEqual([expected]));
                }
            })));

        test("Real ImGui context recreation restores retained managed state even with identical table ID", () =>
            WithPreferences((state, _) =>
            {
                WithContext(() => Frame(state, () => Check(ImGui.TableGetSortSpecs().SpecsCount == 2)));
                WithContext(() => Frame(state, () => Check(ImGui.TableGetSortSpecs().SpecsCount == 2)));
            }));

        test("Real ImGui column reordering restores stable keys and prunes only absent sorts", () =>
            WithPreferences((state, _) => WithContext(() =>
            {
                Frame(state, () => { });
                Frame(state, () =>
                {
                    var specs = ImGui.TableGetSortSpecs();
                    Check(specs.SpecsCount == 2 && specs.Specs[0].ColumnIndex == 0 && specs.Specs[1].ColumnIndex == 1);
                }, columns: new()
                {
                    [20] = "level",
                    [10] = "map",
                    [30] = "action"
                });
                Frame(state, () =>
                {
                    Check(state.Sorts.Single() == new LocalTableSort("map", 0, false));
                    Check(ImGui.TableGetSortSpecs().SpecsCount == 1);
                }, columns: new()
                {
                    [10] = "map",
                    [30] = "action"
                });
            })));

        test("Real ImGui custom checkbox header shares the same restoration and sort capture", () =>
            WithPreferences((state, _) => WithContext(() =>
            {
                var headers = 0;
                Frame(state, () => Check(headers == 1 && ImGui.TableGetSortSpecs().SpecsCount == 2),
                    customHeaders: () =>
                    {
                        headers++;
                        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
                        ImGui.TableNextColumn();
                        ImGui.TableHeader("Map");
                        ImGui.TableNextColumn();
                        ImGui.TableHeader("Level");
                        ImGui.TableNextColumn();
                        var selected = false;
                        ImGui.Checkbox("##selected", ref selected);
                    });
            })));

        test("Real ImGui headers update the current page in the same frame without rescanning stable frames", () =>
            WithPreferences((state, _) => WithContext(() =>
            {
                var source = new[] { (Map: "A", Level: 1), (Map: "B", Level: 2), (Map: "C", Level: 3) };
                var projection = new LocalTableProjection<(string Map, int Level)>();
                var factories = 0;
                IReadOnlyList<LocalTableColumn<(string Map, int Level)>> Factory()
                {
                    factories++;
                    return [
                        new("map", x => x.Map, (a, b) => StringComparer.Ordinal.Compare(a.Map, b.Map)),
                        new("level", x => x.Level.ToString(), (a, b) => a.Level.CompareTo(b.Level))
                    ];
                }
                LocalTablePage<(string Map, int Level)>? first = null;
                Frame(state, () =>
                {
                    first = projection.GetPage(source, state, Factory, 0, 2);
                    Check(first.Rows.Select(x => x.Map).SequenceEqual(["C", "B"]));
                });
                Frame(state, () => Check(ReferenceEquals(first, projection.GetPage(source, state, Factory, 0, 2))));
                Check(factories == 1);
                Frame(state, () =>
                {
                    var changed = projection.GetPage(source, state, Factory, 0, 2);
                    Check(!ReferenceEquals(first, changed));
                    Check(changed.Rows.Select(x => x.Map).SequenceEqual(["A", "B"]));
                    // 过滤输入也位于表头之后，投影必须在本帧读取更新后的状态。
                    state.SetFilter("map", "-B");
                    var filtered = projection.GetPage(source, state, Factory, 0, 2);
                    Check(filtered.Rows.Select(x => x.Map).SequenceEqual(["A", "C"]));
                    Check(filtered.Total == 2);
                }, beforeHeaders: () => ImGuiP.TableSetColumnSortDirection(0, ImGuiSortDirection.Ascending, false));
                Check(factories == 3);
            })));
    }

    private static void CheckItemRowMenu(string targetCell, bool narrow = false)
    {
        var state = new LocalTableState();
        var columns = new Dictionary<uint, string>
        {
            [3] = "name",
            [5] = "current",
            [13] = "equipped",
            [12] = "armory",
            [6] = "retainer",
            [7] = "saddlebag",
            [8] = "retain",
            [9] = "tag"
        };
        var target = new ItemKey(42, true);
        ItemKey[] rows = [new(42, false), target, new(43, true)];
        var menus = new List<ItemKey>();
        var actions = new List<ItemKey>();
        System.Numerics.Vector2 cellPos = default, actionPos = default;

        void Draw()
        {
            menus.Clear();
            ImGui.NewFrame();
            ImGui.SetNextWindowPos(new(0, 0), ImGuiCond.Always);
            ImGui.SetNextWindowSize(new(800, 600), ImGuiCond.Always);
            ImGui.Begin("item row menu", ImGuiWindowFlags.NoSavedSettings);
            try
            {
                Check(ImGui.BeginTable("items.rows", columns.Count, AdaptiveTable.Flags, new(narrow ? 420 : 770, 220)));
                try
                {
                    foreach (var (id, cell) in columns)
                        AdaptiveTable.SetupColumn(cell, id, narrow ? 130 : 80, 60, enabled: !narrow || cell != "tag");
                    ImGui.TableSetupScrollFreeze(1, 1);
                    state.DrawHeaders(columns);
                    if (narrow)
                        ImGui.SetScrollX(480);
                    DrawRows();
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

        void DrawRows()
        {
            foreach (var key in rows)
            {
                ImGui.PushID($"item.{key.ItemId}.{key.IsHQ}");
                try
                {
                    ImGui.TableNextRow();
                    foreach (var cell in columns.Values)
                    {
                        if (!ImGui.TableNextColumn())
                            continue;
                        Check(!ImGui.Selectable("###select." + cell, false, ImGuiSelectableFlags.AllowDoubleClick, new(0, 24)));
                        if (cell == targetCell && key == target)
                        {
                            cellPos = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
                            if (narrow && ImGui.IsItemHovered())
                                Check(ImGui.GetScrollX() > 0 && !ImGui.TableGetColumnFlags(7).HasFlag(ImGuiTableColumnFlags.IsEnabled));
                        }
                        LocalTableUi.OpenRowMenuOnItemClick();
                    }
                    if (LocalTableUi.BeginRowMenu())
                    {
                        try
                        {
                            menus.Add(key);
                            if (ImGui.MenuItem("Inspect"))
                                actions.Add(key);
                            actionPos = (ImGui.GetItemRectMin() + ImGui.GetItemRectMax()) / 2;
                        }
                        finally
                        {
                            ImGui.EndPopup();
                        }
                    }
                }
                finally
                {
                    ImGui.PopID();
                }
            }
        }

        Draw();
        Draw();
        Draw();
        Check(cellPos.X > 0 && cellPos.X < (narrow ? 420 : 780));
        ImGui.GetIO().AddMousePosEvent(cellPos.X, cellPos.Y);
        Draw();
        ImGui.GetIO().AddMouseButtonEvent(1, true);
        Draw();
        Check(menus.Count == 0);
        ImGui.GetIO().AddMouseButtonEvent(1, false);
        Draw();
        // 模拟后台刷新改变行顺序，弹窗仍应只属于原物品和品质。
        (rows[0], rows[1]) = (rows[1], rows[0]);
        Draw();
        if (!menus.SequenceEqual([target]))
            throw new Exception($"{targetCell}: expected one HQ menu, got {menus.Count} menus.");
        Draw();
        ImGui.GetIO().AddMousePosEvent(actionPos.X, actionPos.Y);
        Draw();
        ImGui.GetIO().AddMouseButtonEvent(0, true);
        Draw();
        ImGui.GetIO().AddMouseButtonEvent(0, false);
        Draw();
        Draw();
        Check(actions.SequenceEqual([target]) && menus.Count == 0);
    }

    private static unsafe void WithContext(Action run)
    {
        // 完全独立的测试进程/上下文；不注入、不连接游戏或宿主渲染器。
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

    private static unsafe void VentureLayoutFrame(float logicalWidth, Dictionary<int, uint> ids)
    {
        ImGui.NewFrame();
        var width = AetherfolioTheme.Space(logicalWidth);
        ImGui.SetNextWindowPos(new(0, 0), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new(width, 520), ImGuiCond.Always);
        ImGui.Begin("retainer responsive layout", ImGuiWindowFlags.NoSavedSettings);
        try
        {
            var available = ImGui.GetContentRegionAvail();
            var layout = RetainerVentureLayout.ForWidth(available.X);
            Check(ImGui.BeginTable(layout.TableId, layout.ColumnCount,
                ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable,
                new(0, available.Y)));
            try
            {
                for (uint column = 1; column <= layout.ColumnCount; column++)
                    layout.SetupColumn(column == 1 ? "Item" : "Requirement", column);
                ImGui.TableSetupScrollFreeze(0, 2);
                ImGui.TableHeadersRow();
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("Filter");
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted("A readable item name");
                var table = ImGuiP.GetCurrentTable();
                Check(table.ColumnsCount == layout.ColumnCount);
                Check(table.Columns.Data[0].WidthGiven >= available.X * 0.28f);
                for (var index = 0; index < layout.ColumnCount; index++)
                    Check(table.Columns.Data[index].WidthGiven > AetherfolioTheme.Space(55));
                if (ids.TryGetValue(layout.Mode, out var previous))
                    Check(previous == table.ID);
                else
                    ids.Add(layout.Mode, table.ID);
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

    private static unsafe void CheckArrowFields()
    {
        var table = ImGuiP.GetCurrentTable();
        Check(table.Columns.Data[1].SortOrder == 0
            && table.Columns.Data[1].SortDirection == (byte)ImGuiSortDirection.Descending);
        Check(table.Columns.Data[0].SortOrder == 1
            && table.Columns.Data[0].SortDirection == (byte)ImGuiSortDirection.Ascending);
    }

    private static unsafe System.Numerics.Vector2 HeaderPosition()
    {
        var table = ImGuiP.GetCurrentTable();
        return new(table.Columns.Data[0].MinX + 20, table.RowPosY1 + 8);
    }

    private static void Frame(LocalTableState state, Action afterHeaders, Action? beforeHeaders = null,
        Dictionary<uint, string>? columns = null, Action? customHeaders = null)
    {
        columns ??= Columns;
        ImGui.NewFrame();
        ImGui.SetNextWindowSize(new(800, 600), ImGuiCond.Always);
        ImGui.Begin("table test", ImGuiWindowFlags.NoSavedSettings);
        try
        {
            Check(ImGui.BeginTable("table", columns.Count,
                ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate | ImGuiTableFlags.NoSavedSettings));
            try
            {
                foreach (var (id, key) in columns)
                    ImGui.TableSetupColumn(key, key == "action" ? ImGuiTableColumnFlags.NoSort : ImGuiTableColumnFlags.None, 0, id);
                ImGui.TableGetSortSpecs();
                beforeHeaders?.Invoke();
                state.DrawHeaders(columns, customHeaders);
                afterHeaders();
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

    private static void WithPreferences(Action<LocalTableState, LocalTableStateStore> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-imgui-table-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new LocalTableStateStore(Path.Combine(root, "tables.json"));
            store.Capture(new("items", new Dictionary<string, string>(), [new("level", 0, true), new("map", 1, false)]));
            store.Flush();
            var reloaded = new LocalTableStateStore(store.FilePath);
            run(new("items", reloaded), reloaded);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
    private static void Check(bool condition,
        [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string? expression = null)
    {
        if (condition)
            return;
        Console.Error.WriteLine("ImGui table assertion: " + expression);
        throw new Exception("ImGui table state assertion failed.");
    }
}
