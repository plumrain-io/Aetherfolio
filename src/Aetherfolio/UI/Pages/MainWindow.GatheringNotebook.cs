using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private string gatheringNotebookQuery = "";
    private GatheringMapKey? gatheringNotebookMap;
    private string gatheringNotebookMapLabel = "";
    private int gatheringNotebookStateFilter;
    private int gatheringNotebookMinLevel = 1, gatheringNotebookMaxLevel = 100;
    private readonly IntegerRangeDraft gatheringNotebookLevelDraft = new();
    private readonly HashSet<uint> gatheringNotebookJobs = [];
    private bool gatheringNotebookIncludeSpecialSources;
    private JobFilterSelection gatheringNotebookJobOptions = JobFilterSelection.Create(JobFilterScope.Gathering, []);
    private readonly GatheringNotebookBrowser gatheringNotebookBrowser = new();
    private GatheringJobMask? gatheringNotebookAvailableJobs;
    private bool gatheringNotebookSelectionRestored;
    private GatheringNotebookQuery? gatheringNotebookFilter;
    private string? gatheringNotebookQueryError;
    private readonly LocalTableState gatheringNotebookTable;
    private readonly LocalTableProjection<GatheringNotebookFact> gatheringNotebookProjection = new();

    private void DrawGatheringNotebook()
    {
        state.EnsureGatheringNotebook();
        RefreshGatheringNotebookFilters();
        DrawGatheringNotebookFilters();
        if (state.GatheringNotebookFacts.Count == 0)
        {
            var failed = state.GatheringNotebookDataFailed;
            var status = T(failed ? "gatheringNotebook.dataFailed" : "gatheringNotebook.loading");
            Theme.StatusLine(status, status, failed ? Theme.Warning : Theme.Accent,
                spinning: state.GatheringNotebookDataLoading);
            return;
        }

        if (state.GatheringNotebookSourcesLoading)
            Theme.StatusLine(T("gatheringNotebook.sourcesLoading"),
                T("gatheringNotebook.sourcesLoading"), Theme.Muted, spinning: true);
        else if (state.GatheringNotebookSourcesFailed)
            Callout(T("gatheringNotebook.sourcesFailed"), Theme.Warning);

        var candidates = FilterGatheringNotebookRows();
        // Stable schema across window sizes keeps node filters and sorting intact.
        var rows = ApplyGatheringNotebookTable(candidates);
        // 查询只负责页面条件；表头排序和局部文本过滤只作用于当前已加载行。
        var stateText = state.GatheringNotebookProgressInProgress
            ? T("gatheringNotebook.progress", new
            {
                count = state.GatheringNotebookProgressProcessed,
                total = state.GatheringNotebookFacts.Count
            })
            : state.GatheringNotebookProgressReady ? T("gatheringNotebook.progressReady")
            : state.GatheringNotebookProgressFailed ? T("gatheringNotebook.progressUnavailable")
            : T("gatheringNotebook.progressPending");
        if (gatheringNotebookQueryError is { } error)
            Callout(error, Theme.Warning);
        var summary = T("gatheringNotebook.resultCount", new
        {
            count = rows.Count
        });
        Theme.StatusLine(summary + " · " + stateText, stateText, Theme.Muted,
            spinning: state.GatheringNotebookProgressInProgress);

        // All columns keep their identity; narrow workspaces browse the readable columns horizontally.
        const int columns = 7;
        if (!ImGui.BeginTable("gatheringNotebook.table", columns,
            AdaptiveTable.Flags, new(0, -1), Math.Max(ImGui.GetContentRegionAvail().X, Theme.Space(1110))))
            return;
        try
        {
            var tableColumns = GatheringTableColumns();
            foreach (var column in tableColumns)
            {
                var minimum = column.Key switch
                {
                    "item" => Theme.Space(200),
                    "map" => Theme.Space(220),
                    "node" => Theme.Space(150),
                    _ => column.Width
                };
                AdaptiveTable.SetupColumn(column.Header, column.UserId, minimum, minimum,
                    flags: column.Flags | (column.Key == "item" ? ImGuiTableColumnFlags.NoReorder : ImGuiTableColumnFlags.None));
            }
            AdaptiveTable.FreezeIdentity(1, 2, ImGui.GetContentRegionAvail().X);
            gatheringNotebookTable.DrawHeaders(tableColumns.ToDictionary(x => x.UserId, x => x.Key));
            LocalTableUi.DrawFilterRow(gatheringNotebookTable,
                tableColumns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable,
                    x.Key == "time" ? T("gatheringNotebook.timeFilterPlaceholder") : null,
                    x.Key == "time" ? T("gatheringNotebook.timeFilterHint") : null)).ToArray());
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("gatheringNotebook.localFilterHint"));

            // 先读本帧表头控件，再应用本地筛选与排序；不触发新的数据源查询。
            rows = ApplyGatheringNotebookTable(candidates);
            if (rows.Count == 0)
                LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
            var layout = new TableRowLayout(NotebookActions.IconSize);
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(rows.Count, layout.Height);
                while (clipper.Step())
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                        DrawGatheringNotebookRow(rows[i], layout);
            }
            finally
            {
                try
                {
                    clipper.End();
                }
                finally
                {
                    clipper.Destroy();
                }
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private void DrawGatheringNotebookFilters()
    {
        ImGui.SetNextItemWidth(-1);
        if (TextInput.WithHint("###gatheringNotebook.query", T("gatheringNotebook.search"), ref gatheringNotebookQuery, UserInputLimits.SourceQuery))
        {
            gatheringNotebookQueryError = null;
            gatheringNotebookFilter = null;
        }
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("gatheringNotebook.searchHint"));

        if (ImGui.BeginTable("gatheringNotebook.filters", ImGui.GetContentRegionAvail().X >= Theme.Space(720) ? 3 : 1,
            ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
        {
            try
            {
                if (ImGui.TableGetColumnCount() == 3)
                {
                    ImGui.TableSetupColumn("###gatheringNotebook.status", ImGuiTableColumnFlags.WidthStretch, 1.0f);
                    ImGui.TableSetupColumn("###gatheringNotebook.level", ImGuiTableColumnFlags.WidthStretch, 1.25f);
                    ImGui.TableSetupColumn("###gatheringNotebook.map", ImGuiTableColumnFlags.WidthStretch, 1.0f);
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(T("gatheringNotebook.statusLabel"));
                ImGui.SetNextItemWidth(-1);
                ReadOnlySpan<string> statusLabels = ["gatheringNotebook.status.all", "gatheringNotebook.status.incomplete",
                    "gatheringNotebook.status.complete", "gatheringNotebook.status.unknown", "gatheringNotebook.status.nottracked"];
                var status = Math.Clamp(gatheringNotebookStateFilter, 0, statusLabels.Length - 1);
                if (ImGui.BeginCombo("###gatheringNotebook.status", T(statusLabels[status])))
                {
                    for (var i = 0; i < statusLabels.Length; i++)
                        if (ImGui.Selectable(T(statusLabels[i]), status == i))
                        {
                            gatheringNotebookStateFilter = i;
                            gatheringNotebookFilter = null;
                        }
                    ImGui.EndCombo();
                }
                ImGui.TableNextColumn();
                var levelChanged = IntegerRangeInput.Draw("gatheringNotebook.levelRange",
                    T("gatheringNotebook.level"), T("filter.range.minimum"), T("filter.range.maximum"),
                    gatheringNotebookLevelDraft, ref gatheringNotebookMinLevel, ref gatheringNotebookMaxLevel, 1, 100);
                if (levelChanged)
                {
                    gatheringNotebookQueryError = null;
                    gatheringNotebookFilter = null;
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(T("gatheringNotebook.map"));
                DrawGatheringNotebookMapFilter();
            }
            finally
            {
                ImGui.EndTable();
            }
        }

        if (ImGui.Checkbox(T("gatheringNotebook.includeSpecialSources"), ref gatheringNotebookIncludeSpecialSources))
        {
            gatheringNotebookQueryError = null;
            gatheringNotebookFilter = null;
            if (gatheringNotebookMap is { } selectedMap
                && !gatheringNotebookBrowser.Maps(state.GatheringNotebookFacts, gatheringNotebookIncludeSpecialSources)
                    .Any(x => x.Key == selectedMap))
            {
                gatheringNotebookMap = null;
                gatheringNotebookMapLabel = "";
            }
        }
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("gatheringNotebook.includeSpecialSourcesHelp"));

        Theme.Wrapped(T("gatheringNotebook.jobs"), true);
        if (jobFilters.Draw("gatheringNotebook.jobs", gatheringNotebookJobOptions, gatheringNotebookJobs, state.Text))
        {
            gatheringNotebookQueryError = null;
            gatheringNotebookFilter = null;
        }
    }

    private void DrawGatheringNotebookMapFilter()
    {
        var available = gatheringNotebookBrowser.Maps(state.GatheringNotebookFacts, gatheringNotebookIncludeSpecialSources);
        if (gatheringNotebookMap is { } key)
            gatheringNotebookMapLabel = available.FirstOrDefault(x => x.Key == key)?.DisplayName ?? T("common.unknown");
        var label = gatheringNotebookMap is null ? T("gatheringNotebook.mapAll") : gatheringNotebookMapLabel;
        ImGui.SetNextItemWidth(-1);
        if (!TextChoice.BeginCombo("gatheringNotebook.map", label))
            return;
        try
        {
            if (ImGui.Selectable(T("gatheringNotebook.mapAll"), gatheringNotebookMap is null))
            {
                gatheringNotebookMap = null;
                gatheringNotebookMapLabel = "";
                gatheringNotebookFilter = null;
            }
            string? region = null;
            foreach (var place in available)
            {
                if (region != place.Region)
                {
                    region = place.Region;
                    if (region.Length > 0)
                    {
                        ImGui.Separator();
                        ImGui.TextColored(Theme.Accent, region);
                    }
                }
                ImGui.PushID((int)place.TerritoryId);
                ImGui.PushID((int)place.MapId);
                try
                {
                    if (place.MapId != 0)
                        ImGui.Indent();
                    try
                    {
                        if (TextChoice.Draw("gatheringNotebook.map." + place.TerritoryId + "." + place.MapId,
                                place.MapId == 0 ? place.Territory : place.Detail,
                                gatheringNotebookMap == place.Key))
                        {
                            gatheringNotebookMap = place.Key;
                            gatheringNotebookMapLabel = place.DisplayName;
                            gatheringNotebookFilter = null;
                        }
                        if (ImGui.IsItemHovered())
                            Theme.Tooltip(place.Hierarchy);
                    }
                    finally
                    {
                        if (place.MapId != 0)
                            ImGui.Unindent();
                    }
                }
                finally
                {
                    ImGui.PopID();
                    ImGui.PopID();
                }
            }
        }
        finally
        {
            ImGui.EndCombo();
        }
    }

    private IReadOnlyList<GatheringNotebookFact> FilterGatheringNotebookRows()
    {
        if (gatheringNotebookFilter is null)
        {
            var selected = GatheringJobMask.None;
            foreach (var id in gatheringNotebookJobOptions.GetSelected(gatheringNotebookJobs))
                selected |= GatheringNotebookBrowser.Profession(id + 16);
            if (selected == gatheringNotebookAvailableJobs
                && (selected != GatheringJobMask.None || gatheringNotebookJobOptions.Entries.Count == 0))
                selected = GatheringJobMask.All;
            GatheringCompletion? completion = gatheringNotebookStateFilter switch
            {
                1 => GatheringCompletion.Incomplete,
                2 => GatheringCompletion.Complete,
                3 => GatheringCompletion.Unknown,
                4 => GatheringCompletion.NotTracked,
                _ => null
            };
            gatheringNotebookFilter = new(gatheringNotebookQuery, gatheringNotebookMap, completion,
                gatheringNotebookMinLevel, gatheringNotebookMaxLevel, selected)
            {
                IncludeSpecialSources = gatheringNotebookIncludeSpecialSources
            };
            state.CaptureGatheringView(gatheringNotebookFilter);
        }
        var result = gatheringNotebookBrowser.Query(state.GatheringNotebookFacts, gatheringNotebookFilter,
            state.ItemCatalog, state.ItemNamesRevision);
        gatheringNotebookQueryError = result.ErrorCode;
        return result.Rows;
    }

    private IReadOnlyList<GatheringNotebookFact> ApplyGatheringNotebookTable(
        IReadOnlyList<GatheringNotebookFact> rows)
        => gatheringNotebookProjection.Get(rows, gatheringNotebookTable,
            () => GatheringTableColumns()
                .Select(column => new LocalTableColumn<GatheringNotebookFact>(
                    column.Key, column.FilterValue, column.Comparer)).ToArray(),
            context: state.Text.Locale);

    private string GatheringStatusText(GatheringNotebookFact row)
        => T("gatheringNotebook.status." + row.Completion.ToString().ToLowerInvariant());

    private IReadOnlyList<GatheringTableColumn> GatheringTableColumns()
    {
        var columns = new List<GatheringTableColumn>
        {
        new GatheringTableColumn("item", 1, T("ui.table.item"), ImGuiTableColumnFlags.WidthStretch, 1.6f,
            true, row => row.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name)),
        new GatheringTableColumn("status", 2, T("ui.table.state"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(76),
            // 旧版持久化表头过滤使用枚举名；同时支持按实际显示的状态文字检索。
            true, row => GatheringStatusText(row) + " " + row.Completion, (a, b) => a.Completion.CompareTo(b.Completion)),
        new GatheringTableColumn("jobLevel", 3, T("gatheringNotebook.jobLevel"), ImGuiTableColumnFlags.WidthFixed,
            Theme.Space(132), true, GatheringJobLevelText,
            (a, b) => CompareJobLevel(a, b)),
        new GatheringTableColumn("map", 4, T("gatheringNotebook.map"), ImGuiTableColumnFlags.WidthStretch,
            1.3f, true, GatheringMapText, (a, b) => CompareMap(a, b)),
        };
        columns.Add(new GatheringTableColumn("node", 5, T("gatheringNotebook.node"),
                ImGuiTableColumnFlags.WidthStretch, 1.2f, true, GatheringNodeText,
                (a, b) => StringComparer.OrdinalIgnoreCase.Compare(GatheringNodeText(a), GatheringNodeText(b))));
        columns.Add(new GatheringTableColumn("time", 6, T("gatheringNotebook.timeET"), ImGuiTableColumnFlags.WidthFixed,
            Theme.Space(180), true, row => Infrastructure.GatheringScheduleText.FilterText(row.Sources, state.Text),
            (a, b) => StringComparer.Ordinal.Compare(GatheringScheduleKey(a), GatheringScheduleKey(b))));
        columns.Add(new GatheringTableColumn("action", 7, T("gatheringNotebook.action"),
            ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.NoSort,
            Theme.Space(118), false, _ => "", (_, _) => 0));
        return columns;
    }

    private string GatheringJobLevelText(GatheringNotebookFact row)
    {
        if (row.Sources.Count == 0)
            return "";
        var jobs = GatheringJobs(row);
        var levels = row.Sources.Min(x => x.NodeLevel) + "–" + row.Sources.Max(x => x.NodeLevel);
        var visible = string.Join(" · ", jobs.Select(job => GatheringJobName(job, compact: true)));
        // 兼容原有 Miner/Botanist/Fisher 过滤值，也接受实际显示的职业名和缩写。
        return visible + " " + levels + " " + string.Join(" ", jobs);
    }

    private static string GatheringMapText(GatheringNotebookFact row)
        => string.Join(", ", row.Sources.Select(x => x.Area?.Hierarchy ?? x.Location?.Place)
            .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal));

    private static string GatheringNodeText(GatheringNotebookFact row)
        => string.Join(", ", row.Sources.Select(x => x.Node).Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    private static string GatheringScheduleKey(GatheringNotebookFact row)
        => Infrastructure.GatheringScheduleText.StableFilterKey(row.Sources);

    private static GatheringArea? FirstGatheringArea(GatheringNotebookFact row)
    {
        GatheringArea? first = null;
        foreach (var area in row.Sources.Select(x => x.Area).Where(x => x is not null).Cast<GatheringArea>())
            if (first is null || CompareArea(area, first) < 0)
                first = area;
        return first;
    }

    private static int CompareMap(GatheringNotebookFact left, GatheringNotebookFact right)
    {
        var a = FirstGatheringArea(left);
        var b = FirstGatheringArea(right);
        if (a is null)
            return b is null ? 0 : 1;
        if (b is null)
            return -1;
        return CompareArea(a, b);
    }

    private static int CompareArea(GatheringArea left, GatheringArea right)
    {
        var comparison = string.CompareOrdinal(left.Region, right.Region);
        if (comparison != 0)
            return comparison;
        comparison = string.CompareOrdinal(left.Territory, right.Territory);
        if (comparison != 0)
            return comparison;
        comparison = left.TerritoryId.CompareTo(right.TerritoryId);
        if (comparison != 0)
            return comparison;
        comparison = string.CompareOrdinal(left.Detail, right.Detail);
        return comparison != 0 ? comparison : left.MapId.CompareTo(right.MapId);
    }

    private static int CompareJobLevel(GatheringNotebookFact left, GatheringNotebookFact right)
    {
        var comparison = (left.Sources.Count == 0 ? int.MaxValue : left.Sources.Min(x => x.NodeLevel))
            .CompareTo(right.Sources.Count == 0 ? int.MaxValue : right.Sources.Min(x => x.NodeLevel));
        return comparison != 0
            ? comparison
            : (left.Sources.Count == 0 ? int.MaxValue : left.Sources.Max(x => x.NodeLevel))
                .CompareTo(right.Sources.Count == 0 ? int.MaxValue : right.Sources.Max(x => x.NodeLevel));
    }

    private sealed record GatheringTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Width,
        bool Filterable, Func<GatheringNotebookFact, string?> FilterValue,
        Comparison<GatheringNotebookFact> Comparer);

    private void DrawGatheringNotebookRow(GatheringNotebookFact row, TableRowLayout layout)
    {
        ImGui.PushID((int)row.ItemId);
        try
        {
            ImGui.TableNextRow(ImGuiTableRowFlags.None, layout.Height);
            ImGui.TableNextColumn();
            var name = row.Name;
            bool selectable;
            ImGui.PushStyleVar(ImGuiStyleVar.SelectableTextAlign, new System.Numerics.Vector2(0, .5f));
            try
            {
                selectable = ImGui.Selectable(name + "###gatheringNotebook.item",
                    false, ImGuiSelectableFlags.AllowDoubleClick, new(0, layout.ContentHeight));
            }
            finally
            {
                ImGui.PopStyleVar();
            }
            ItemNameInteraction.Draw(state, name, row.ItemId);
            if (ImGui.IsItemHovered())
                ItemTooltip.Show(state, textures, state.Game.FindItem(row.ItemId), name);
            if (selectable && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left) && row.ItemId <= ushort.MaxValue)
                state.RequestNotebook(NotebookKind.Gathering, row.ItemId);
            DrawItemContextMenu(null, new(row.ItemId), includeInspect: true);

            ImGui.TableNextColumn();
            layout.AlignText();
            ImGui.TextColored(row.Completion switch
            {
                GatheringCompletion.Complete => Theme.Success,
                GatheringCompletion.Incomplete => Theme.Warning,
                _ => Theme.Muted
            }, GatheringStatusText(row));
            if (row.Completion is GatheringCompletion.NotTracked or GatheringCompletion.Unknown && ImGui.IsItemHovered())
                Theme.Tooltip(T(row.Completion == GatheringCompletion.NotTracked
                    ? "gatheringNotebook.notTrackedHint" : "gatheringNotebook.unknownHint"));
            ImGui.TableNextColumn();
            var jobs = GatheringJobs(row);
            layout.AlignText();
            ImGui.TextUnformatted(jobs.Length == 0 ? "—" : string.Join(" · ", jobs.Select(job => GatheringJobName(job, compact: true))));
            if (jobs.Length > 0 && ImGui.IsItemHovered())
                Theme.Tooltip(string.Join(" · ", jobs.Select(job => GatheringJobName(job, compact: false))));
            if (row.Sources.Count > 0)
            {
                ImGui.SameLine();
                ImGui.TextDisabled(row.Sources.Min(x => x.NodeLevel).ToString(state.Text.Culture)
                    + "–" + row.Sources.Max(x => x.NodeLevel).ToString(state.Text.Culture));
            }
            ImGui.TableSetColumnIndex(4);
            layout.AlignText();
            var nodes = row.Sources.Select(x => x.Node).Where(x => !string.IsNullOrWhiteSpace(x))
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            ImGui.TextUnformatted(nodes.Length == 0 ? "—" : string.Join(", ", nodes));
            if (ImGui.IsItemHovered())
                Theme.Tooltip(GatheringSourceTooltip(row.Sources));
            ImGui.TableNextColumn();
            layout.AlignText();
            var time = Infrastructure.GatheringScheduleText.Summary(row.Sources, state.Text);
            ImGui.TextColored(time.Restricted ? Theme.Warning : Theme.Muted, time.Text);
            if (ImGui.IsItemHovered())
                Theme.Tooltip(GatheringSourceTooltip(row.Sources));

            // 最后提交按钮，避免按钮的文本基线影响后续纯文本列。
            ImGui.TableSetColumnIndex(3);
            if (!DrawGatheringMapAction(row, layout))
            {
                var places = row.Sources.Select(x => x.Area?.DisplayName ?? x.Location?.Place).Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                layout.AlignText();
                ImGui.TextUnformatted(places.Length == 0 ? T("gatheringNotebook.locationUnknown") : string.Join(", ", places));
            }
            if (ImGui.IsItemHovered())
                Theme.Tooltip(GatheringSourceTooltip(row.Sources));
            ImGui.TableSetColumnIndex(6);
            layout.Align(NotebookActions.IconSize);
            NotebookActions.IconButton(state, NotebookKind.Gathering, row.ItemId,
                FontAwesomeIcon.BookOpen, "gatheringNotebook.open");
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private bool DrawGatheringMapAction(GatheringNotebookFact row, TableRowLayout layout)
    {
        var first = row.Sources.FirstOrDefault(IsMapOpenable);
        if (first?.Location is not { } firstLocation)
            return false;

        bool clicked;
        using (Theme.Button(false))
        {
            var label = MapLocationButton.Label(firstLocation, first.LocationKind == GatheringLocationKind.AreaReference);
            if (first.LocationKind == GatheringLocationKind.AreaReference)
                label += " · " + T(Infrastructure.GatheringLocationText.Key(first.LocationKind));
            layout.Align(ImGui.GetFrameHeight());
            clicked = TextChoice.Button("gathering.map", label);
        }

        var hovered = ImGui.IsItemHovered() || ImGui.IsItemFocused();
        if (hovered)
        {
            var locationKind = T(Infrastructure.GatheringLocationText.Key(first.LocationKind));
            Theme.Tooltip(T("gatheringNotebook.openMap") + " · " + locationKind, allowFocused: true);
        }

        const string popup = "gatheringNotebook.mapLocations";
        if (clicked)
        {
            var choices = GatheringMapChoices(row);
            if (choices.Length == 1)
                state.RequestMap(choices[0].Location!, 0);
            else if (choices.Length > 1)
                ImGui.OpenPopup(popup);
        }
        if (ImGui.BeginPopup(popup))
        {
            ImGui.TextDisabled(T("gatheringNotebook.selectMapLocation"));
            var choices = GatheringMapChoices(row);
            for (var index = 0; index < choices.Length; index++)
            {
                ImGui.PushID(index);
                try
                {
                    if (TextChoice.Draw("gatheringNotebook.location." + index,
                            GatheringMapChoiceLabel(choices[index]), false))
                        state.RequestMap(choices[index].Location!, 0);
                }
                finally
                {
                    ImGui.PopID();
                }
            }
            ImGui.EndPopup();
        }
        return true;
    }

    private string GatheringMapChoiceLabel(ItemGatheringSource source)
    {
        var location = source.Location!;
        var place = source.Area?.Hierarchy ?? location.Place;
        var kindKey = Infrastructure.GatheringLocationText.Key(source.LocationKind);
        if (source.LocationKind == GatheringLocationKind.AreaReference)
            return place + " · " + T(kindKey);
        return MapLocationButton.Label(location) + " · " + T(kindKey) + " · " + source.Node + " · "
            + T("gatheringNotebook.nodeLevel", new
            {
                level = source.NodeLevel
            });
    }

    private static ItemGatheringSource[] GatheringMapChoices(GatheringNotebookFact row)
        => row.Sources.Where(IsMapOpenable)
            .GroupBy(source =>
            {
                var location = source.Location!;
                return (location.TerritoryId, location.MapId, location.X, location.Z);
            })
            .Select(group => group.OrderBy(source => source.LocationKind switch
                {
                    GatheringLocationKind.Node => 0,
                    GatheringLocationKind.CommunityNodeReference => 1,
                    _ => 2
                })
                .ThenBy(source => source.Node, StringComparer.Ordinal).First())
            .OrderBy(source => source.Area?.Hierarchy ?? source.Location!.Place, StringComparer.Ordinal)
            .ThenBy(source => source.Node, StringComparer.Ordinal)
            .ToArray();

    private static bool IsMapOpenable(ItemGatheringSource source)
    {
        if (source.LocationKind is not (GatheringLocationKind.Node or GatheringLocationKind.AreaReference or GatheringLocationKind.CommunityNodeReference)
            || source.Location is not { } location)
            return false;
        return location.TerritoryId > 0 && location.MapId > 0
            && float.IsFinite(location.X) && Math.Abs(location.X) <= 100000
            && float.IsFinite(location.Z) && Math.Abs(location.Z) <= 100000;
    }

    private string GatheringSourceTooltip(IReadOnlyList<ItemGatheringSource> sources)
    {
        if (sources.Count == 0)
            return T("gatheringNotebook.noKnownLocation");
        return string.Join("\n\n", sources.OrderByDescending(source =>
            source.Schedule.Kind is GatheringScheduleKind.Timed or GatheringScheduleKind.Ephemeral).Take(8).Select(source =>
        {
            var place = source.Area?.Hierarchy ?? source.Location?.Place ?? T("gatheringNotebook.locationUnknown");
            var coordinateKind = Infrastructure.GatheringLocationText.Key(source.LocationKind);
            var schedule = source.Schedule.Kind == GatheringScheduleKind.NoTimeRestriction ? ""
                : Infrastructure.GatheringScheduleText.Format(source.Schedule, state.Text);
            var perception = source.PerceptionRequired is { } required ? T("info.gatheringPerception", new
            {
                perception = required
            }) : "";
            var stars = source.Stars > 0 ? T("info.gatheringStars", new
            {
                count = source.Stars
            }) : "";
            return string.Join("\n", new[]
            {
                source.Node + " · " + source.GatheringType + " · " + T("gatheringNotebook.nodeLevel", new { level = source.NodeLevel }),
                place + " · " + T(coordinateKind),
                schedule,
                string.Join(" · ", new[] { perception, stars }.Where(x => x.Length > 0))
            }.Where(x => x.Length > 0));
        }));
    }

    private static GatheringJobMask[] GatheringJobs(GatheringNotebookFact row)
        => row.Sources.Select(source => GatheringNotebookBrowser.Job(source.GatheringTypeId)).Distinct().ToArray();

    private string GatheringJobName(GatheringJobMask job, bool compact) => job switch
    {
        GatheringJobMask.Miner => JobFilterSelection.JobLabel(state.Text, 16, "", compact),
        GatheringJobMask.Botanist => JobFilterSelection.JobLabel(state.Text, 17, "", compact),
        GatheringJobMask.Fisher => JobFilterSelection.JobLabel(state.Text, 18, "", compact),
        _ => T("gatheringNotebook.jobUnknown")
    };

    private void RefreshGatheringNotebookFilters()
    {
        // 快照暂不可用时保留用户选择的子集及主动清空状态。
        if (state.GatheringNotebookFacts.Count == 0)
            return;
        var jobs = gatheringNotebookBrowser.Jobs(state.GatheringNotebookFacts, gatheringNotebookIncludeSpecialSources);
        ApplyGatheringJobOptions(jobs);
    }

    private void ReleaseGatheringNotebookCaches()
    {
        gatheringNotebookProjection.Release();
        gatheringNotebookBrowser.Clear();
        gatheringNotebookFilter = null;
        gatheringNotebookQueryError = null;
    }

    private void ResetGatheringNotebookUi()
    {
        ReleaseGatheringNotebookCaches();
        gatheringNotebookQuery = gatheringNotebookMapLabel = "";
        gatheringNotebookMap = null;
        gatheringNotebookStateFilter = 0;
        gatheringNotebookMinLevel = 1;
        gatheringNotebookMaxLevel = 100;
        gatheringNotebookLevelDraft.Reset();
        gatheringNotebookJobs.Clear();
        gatheringNotebookIncludeSpecialSources = false;
        gatheringNotebookAvailableJobs = null;
        gatheringNotebookSelectionRestored = false;
        gatheringNotebookJobOptions = JobFilterSelection.Create(JobFilterScope.Gathering, []);
    }
}
