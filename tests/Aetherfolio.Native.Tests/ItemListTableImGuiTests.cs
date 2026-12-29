using Aetherfolio.Core;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

using Dalamud.Bindings.ImGui;

internal static unsafe class ItemListTableImGuiTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Real crafting list columns recover from legacy widths and remain readable across width scale and locale changes",
            () => Validate("craftingList.rows", ItemListTable.Crafting));
        test("Real material list columns keep item identity readable and source resizing accessible",
            () => Validate("craftingList.materials.table", ItemListTable.Materials));
        test("Real withdrawal list columns constrain quantity editors and preserve local state",
            () => Validate("withdrawal.rows.full", ItemListTable.Withdrawal));
    }

    private static void Validate(string tableId, IReadOnlyList<ItemListTable.Column> columns)
    {
        var saved = WithContext(() =>
        {
            Frame(tableId, columns, new LocalTableState(), new TextLocalizer(UiText.LoadAll()), 770, legacy: true);
            return ImGui.SaveIniSettingsToMemory();
        });
        WithContext(() =>
        {
            ImGui.LoadIniSettingsFromMemory(saved);
            var text = new TextLocalizer(UiText.LoadAll());
            var state = new LocalTableState();
            state.SetFilter("item", "sample");
            state.AcceptSortSpecs([new("item", 0, true)], true);
            foreach (var locale in new[] { "zh-CN", "en-US" })
            {
                Require(text.SetLocale(locale) || text.Locale == locale, "Locale was not loaded.");
                foreach (var scale in new[] { .8f, 1f, 1.5f, 2f })
                {
                    ImGui.GetIO().FontGlobalScale = scale;
                    foreach (var width in new[] { 360f, 770f, 1200f, 770f })
                    {
                        Frame(tableId, columns, state, text, width);
                        Frame(tableId, columns, state, text, width, verifyLayout: true);
                    }
                }
            }
            ImGui.GetIO().FontGlobalScale = 1;
            var resizable = columns.Select((x, i) => (x, i)).FirstOrDefault(x => x.i > 0 && !x.x.Compact);
            if (resizable.i > 0)
            {
                Frame(tableId, columns, state, text, 770, resizeColumn: resizable.i);
                Frame(tableId, columns, state, text, 770, expectedWideColumn: resizable.i);
            }
            Require(state.Filter("item") == "sample" && state.Sorts.SequenceEqual([new LocalTableSort("item", 0, true)]),
                "Sizing changed the local filter or sort state.");
            return 0;
        });
    }

    private static void Frame(string tableId, IReadOnlyList<ItemListTable.Column> columns, LocalTableState state,
        TextLocalizer text, float width, bool legacy = false, int resizeColumn = -1, int expectedWideColumn = -1,
        bool verifyLayout = false)
    {
        ImGui.NewFrame();
        ImGui.SetNextWindowPos(new(0, 0), ImGuiCond.Always);
        ImGui.SetNextWindowSize(new(width, 500), ImGuiCond.Always);
        ImGui.Begin("item list layout", ImGuiWindowFlags.NoSavedSettings);
        try
        {
            using var theme = AetherfolioTheme.Content();
            var available = ImGui.GetContentRegionAvail().X;
            Require(ImGui.BeginTable(tableId, columns.Count, legacy
                ? ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.ScrollY
                : ItemListTable.Flags, new(0, 340)), "Cannot begin table.");
            try
            {
                if (legacy)
                {
                    foreach (var column in columns)
                        ImGui.TableSetupColumn(text.T(column.HeaderKey), column.Key is "item" or "notebook" or "source"
                            ? ImGuiTableColumnFlags.WidthStretch : ImGuiTableColumnFlags.WidthFixed,
                            column.Key == "item" ? .01f : column.Compact ? 400 : 1, column.Id);
                    ImGui.TableHeadersRow();
                    return;
                }
                if (resizeColumn >= 0)
                    ImGuiP.TableSetColumnWidth(resizeColumn, 430);
                ItemListTable.SetupColumns(columns, key => text.T(key), available);
                ItemListTable.DrawHeaders(columns, state);
                var table = ImGuiP.GetCurrentTable();
                var nameWidth = table.Columns.Data[0].WidthGiven;
                Require(nameWidth >= AetherfolioTheme.Space(240) - 1,
                    $"{tableId}: name collapsed to {nameWidth}, width={width}, scale={AetherfolioTheme.Scale}, inner={table.InnerWidth}.");
                for (var i = 0; i < columns.Count; i++)
                {
                    Require(table.Columns.Data[i].UserID == columns[i].Id, "Column identity changed.");
                    if (i == 0)
                        continue;
                    var minimum = Math.Max(AetherfolioTheme.Space(columns[i].Width),
                        ImGui.CalcTextSize(text.T(columns[i].HeaderKey)).X + ImGui.GetStyle().FramePadding.X * 2 + AetherfolioTheme.Space(16));
                    if (columns[i].EditorMaximum is { } editorMaximum)
                        minimum = Math.Max(minimum, NumberInput.Width(editorMaximum));
                    Require(table.Columns.Data[i].WidthGiven >= minimum - 1,
                        $"{tableId}: {columns[i].Key} width={table.Columns.Data[i].WidthGiven}, declared={table.Columns.Data[i].InitStretchWeightOrWidth}, auto={table.Columns.Data[i].WidthAuto}, minimum={minimum}, scale={AetherfolioTheme.Scale}, window={width}, locale={text.Locale}.");
                    if (columns[i].Compact)
                        Require(table.Columns.Data[i].WidthGiven <= minimum + 1, "A compact column retained an oversized legacy width.");
                }
                if (expectedWideColumn >= 0)
                    Require(table.Columns.Data[expectedWideColumn].WidthRequest >= 429, "A deliberate notebook/source width was discarded.");
                ImGui.TableNextRow();
                for (var i = 0; i < columns.Count; i++)
                {
                    ImGui.TableNextColumn();
                    if (columns[i].EditorMaximum is { } maximum)
                    {
                        var count = maximum;
                        NumberInput.DrawInt("###quantity", ref count, 1, maximum);
                        Require(ImGui.GetItemRectSize().X <= NumberInput.Width(maximum) + 1,
                            "Quantity editor expanded beyond its content budget.");
                    }
                    else
                        ImGui.TextUnformatted(i == 0 ? "Sample material name / 白钢锭" : "50");
                }
                if (verifyLayout && width == 360)
                    Require(ImGui.GetScrollMaxX() > 0, "The narrow table needs local horizontal access.");
                if (verifyLayout && width == 1200 && AetherfolioTheme.Scale <= 1.5f)
                {
                    Require(ImGui.GetScrollMaxX() <= 1, "A wide table has unnecessary horizontal scrolling.");
                    if (AetherfolioTheme.Scale <= 1)
                        Require(nameWidth > AetherfolioTheme.Space(240) + 30,
                            $"{tableId}: wide name={nameWidth}, request={table.Columns.Data[0].WidthRequest}, scale={AetherfolioTheme.Scale}, available={available}.");
                }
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

    private static T WithContext<T>(Func<T> run)
    {
        var context = ImGui.CreateContext();
        try
        {
            var io = ImGui.GetIO();
            io.IniFilename = null;
            io.DisplaySize = new(2400, 1800);
            io.DeltaTime = 1f / 60;
            var chineseFont = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyh.ttc");
            if (File.Exists(chineseFont))
                io.Fonts.AddFontFromFileTTF(chineseFont, 17, glyphRanges: io.Fonts.GetGlyphRangesChineseFull());
            else
                io.Fonts.AddFontDefault();
            byte* pixels;
            int width, height;
            io.Fonts.GetTexDataAsRGBA32(0, &pixels, &width, &height);
            return run();
        }
        finally
        {
            ImGui.DestroyContext(context);
        }
    }

    private static void Require(bool value, string message)
    {
        if (!value)
            throw new InvalidOperationException(message);
    }
}
