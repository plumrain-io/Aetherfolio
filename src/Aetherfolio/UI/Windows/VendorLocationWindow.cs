using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>用户主动打开的购买/兑换表；只保留当前物品的有界投影，关闭即释放。</summary>
public sealed class VendorLocationWindow : WorkspaceWindow, IDisposable
{
    private readonly Workspace state;
    private readonly ExceptionCircuitBreaker drawing = new();
    private StyleScope? windowStyle;
    private ItemKey? item;
    private string itemName = "";
    private string filter = "", cachedFilter = "", cachedLocale = "";
    private long scopeRevision;
    private WeakReference<ItemKnowledgeIndex>? cachedKnowledge;
    private VendorLocationResult? result;
    private readonly LocalTableState tableState;
    private readonly LocalTableProjection<VendorLocationRow> tableProjection = new();
    private readonly Dictionary<GameMapLocation, string> coordinates = [];
    private string T(string key, object? arguments = null) => state.Text.T(key, arguments);
    public override string RecoveryTitle => itemName + " · " + T("info.vendorLocationsTitle");
    public override FontAwesomeIcon RecoveryIcon => FontAwesomeIcon.MapMarkerAlt;

    public VendorLocationWindow(Workspace state) : base(state.Text, "info.vendorLocationsTitle", "Aetherfolio.VendorLocations")
    {
        this.state = state;
        tableState = new("vendor-locations", state.LocalTableStates);
        Size = new(680, 380);
        SizeCondition = ImGuiCond.Appearing;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new(420, 220),
            MaximumSize = new(float.MaxValue, float.MaxValue)
        };
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
    }

    public void Open(ItemFact target, ItemKey identity)
    {
        if (target.Id != identity.ItemId)
            throw new ArgumentException("Vendor location identity mismatch.", nameof(identity));
        if (IsOpen && item == identity && scopeRevision == state.PersonalScopeRevision)
        {
            Restore();
            return;
        }
        Close();
        item = identity;
        itemName = target.Name;
        scopeRevision = state.PersonalScopeRevision;
        drawing.Reset();
        state.UseKnowledge();
        // 无记录或尚在加载时紧凑打开，避免一个空表占据大半屏幕。
        Size = state.HasKnownVendorSource(identity) ? new(820, 440) : new(480, 240);
        Restore();
    }

    public override void OnClose() => ExceptionBoundary.Run("ui.vendor.close", Close, Report);
    public void Synchronize()
    {
        if (item.HasValue && scopeRevision != state.PersonalScopeRevision)
            Close();
    }
    private void Close()
    {
        state.LocalTableStates.Flush();
        IsOpen = false;
        item = null;
        itemName = filter = cachedFilter = cachedLocale = "";
        ReleaseRows();
    }
    private void ReleaseRows()
    {
        result = null;
        cachedKnowledge = null;
        coordinates.Clear();
        tableProjection.Release();
    }
    private void Report(string operation, Exception error) => state.Trace.Fault(operation, error);
    public override void PreDraw()
        => drawing.Run("ui.vendor.preDraw", () => windowStyle = Theme.Window(), Report, Close);
    public override void PostDraw()
    {
        var style = windowStyle;
        windowStyle = null;
        ExceptionBoundary.Run("ui.vendor.postDraw", () => style?.Dispose(), Report, Close);
    }
    public override void Draw() => drawing.Run("ui.vendor.draw", DrawCore, Report, Close);

    private void DrawCore()
    {
        RepairRestoredBounds();
        using var style = Theme.Content();
        using var tooltipArea = Theme.TooltipArea();
        if (scopeRevision != state.PersonalScopeRevision)
        {
            Close();
            return;
        }
        if (item is not { } identity)
            return;
        state.UseKnowledge();
        Theme.Wrapped(itemName + (identity.IsHQ ? " · HQ" : " · NQ"), color: Theme.Accent);
        ImGui.SetNextItemWidth(-1);
        TextInput.WithHint("###vendor.filter", T("info.vendorFilter"), ref filter, UserInputLimits.SourceQuery);

        var index = state.Knowledge;
        if (index is null)
        {
            ReleaseRows();
            var failed = state.KnowledgeFailed;
            Theme.StatusLine(T(failed ? "info.vendorFailed" : "info.loading"), T("info.vendorCoverage"),
                failed ? Theme.Warning : Theme.Muted, spinning: !failed);
            if (failed)
                RetryButton();
            return;
        }
        if (result is null || cachedKnowledge?.TryGetTarget(out var previous) != true
            || !ReferenceEquals(previous, index) || cachedFilter != filter || cachedLocale != state.Text.Locale)
        {
            result = VendorLocationRows.Build(index, identity, state.Text, id => state.Game.FindItem(id)?.Name, filter);
            cachedKnowledge = new(index);
            cachedFilter = filter;
            cachedLocale = state.Text.Locale;
            coordinates.Clear();
            tableProjection.Release();
            state.Trace.Event("ui.vendor.rows", $"itemId={identity.ItemId};hq={identity.IsHQ};rows={result.Rows.Count};more={result.HasMore}");
        }
        var partial = !index.VendorDataAvailable || !identity.IsHQ && !index.CollectableRewardDataAvailable;
        var statusKey = result.HasMore ? "info.vendorRowsLimited" : partial ? "info.vendorRowsPartial" : "info.vendorRows";
        Theme.StatusLine(T(statusKey, new
        {
            count = result.Rows.Count
        }), CoverageTooltip(result.Coverage),
            partial || result.HasMore ? Theme.Warning : Theme.Muted, showIndicator: false);
        if (partial && RetryButton())
            return;
        if (result.Rows.Count == 0)
        {
            Theme.Wrapped(T(partial ? "info.vendorFailed" : string.IsNullOrWhiteSpace(filter)
                ? "info.noVendor" : "info.noVendorMatch"), color: Theme.Warning);
            return;
        }
        DrawRows(result.Rows);
    }

    private bool RetryButton()
    {
        using var button = Theme.Button(false);
        if (!ImGui.Button(T("browse.retry") + "###vendor.retry"))
            return false;
        ReleaseRows();
        state.RetryKnowledge();
        return true;
    }

    private IReadOnlyList<LocalTableColumn<VendorLocationRow>> TableColumns()
        =>
        [
            new("npc", x => x.Npc + " " + x.Shop,
                (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Npc + a.Shop, b.Npc + b.Shop)),
            new("location", x => x.Location is { } location
                ? location.Place + (location.IsReference ? " " + T("info.vendorLocationReference") : "")
                : T("info.vendorLocationUnknown"),
                (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Location?.Place, b.Location?.Place)),
            new("quantity", x => x.Quantity.ToString(state.Text.Culture),
                (a, b) => a.Quantity.CompareTo(b.Quantity)),
            new("cost", x => x.Cost,
                (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Cost, b.Cost)),
            new("condition", x => x.Condition,
                (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Condition, b.Condition)),
        ];

    private void DrawRows(IReadOnlyList<VendorLocationRow> source)
    {
        var height = Math.Max(1, ImGui.GetContentRegionAvail().Y);
        if (!ImGui.BeginTable("vendor.locations.rows", 5,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.BordersOuter
            | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp
            | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate, new(0, height)))
            return;
        try
        {
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableSetupColumn(T("info.vendorColumnNpc"), ImGuiTableColumnFlags.WidthStretch, 1.4f, 1);
            ImGui.TableSetupColumn(T("info.vendorColumnLocation"), ImGuiTableColumnFlags.WidthStretch, 1.6f, 2);
            ImGui.TableSetupColumn(T("info.vendorColumnQuantity"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(52), 3);
            ImGui.TableSetupColumn(T("info.vendorColumnCost"), ImGuiTableColumnFlags.WidthStretch, 1.4f, 4);
            ImGui.TableSetupColumn(T("info.vendorColumnCondition"), ImGuiTableColumnFlags.WidthStretch, 1.5f, 5);
            tableState.DrawHeaders(new Dictionary<uint, string>
            {
                [1] = "npc",
                [2] = "location",
                [3] = "quantity",
                [4] = "cost",
                [5] = "condition"
            });
            LocalTableUi.DrawFilterRow(tableState,
                [new("npc"), new("location"), new("quantity"), new("cost"), new("condition")]);
            var rows = tableProjection.Get(source, tableState, TableColumns, context: state.Text.Locale);
            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                ImGui.PushID(i);
                try
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    Theme.Wrapped(row.Npc);
                    if (row.Shop.Length > 0)
                        Theme.Wrapped(row.Shop, true);
                    Theme.Wrapped(T("info.vendorKind." + VendorKindKey(row.Kind)), true);
                    ImGui.TableNextColumn();
                    if (row.Location is { } location)
                    {
                        var mapLabel = MapLabel(location);
                        using var button = Theme.Button(true);
                        if (TextChoice.Button("map", mapLabel, new(-1, 0)))
                            state.RequestMap(location, row.NpcId);
                        if (ImGui.IsItemHovered())
                            Theme.Tooltip(location.IsReference
                                ? T("info.openMap") + " · " + T("info.vendorLocationReference")
                                : T("info.openMap"));
                    }
                    else
                        Theme.Wrapped(T("info.vendorLocationUnknown"), true);
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(state.FormatCount(row.Quantity));
                    ImGui.TableNextColumn();
                    Theme.Wrapped(row.Cost);
                    ImGui.TableNextColumn();
                    Theme.Wrapped(row.Condition, color: row.HasCondition ? Theme.Warning : Theme.Muted);
                }
                finally
                {
                    ImGui.PopID();
                }
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private string CoverageTooltip(VendorLocationCoverage coverage)
    {
        var kinds = string.Join(" / ", coverage.KindRows
            .OrderBy(x => x.Key)
            .Select(x => T("info.vendorKind." + VendorKindKey(x.Key)) + " " + x.Value.ToString("N0", state.Text.Culture)));
        return T("info.vendorCoverage") + "\n" + T("info.vendorCoverageDetails", new
        {
            kinds = kinds.Length == 0 ? T("common.unknown") : kinds,
            unknownLocations = coverage.UnknownLocationRows,
            conditional = coverage.ConditionalRows
        });
    }

    private static string VendorKindKey(VendorKind kind) => kind switch
    {
        VendorKind.Gil => "gil",
        VendorKind.Exchange => "exchange",
        VendorKind.CompanySeals => "companySeals",
        VendorKind.CompanyCredits => "companyCredits",
        _ => "exchange"
    };

    private string MapLabel(GameMapLocation location)
    {
        if (coordinates.TryGetValue(location, out var label))
            return label;
        label = location.Place;
        ExceptionBoundary.Run("ui.vendor.map.label", () =>
        {
            label += " " + new MapLinkPayload(location.TerritoryId, location.MapId,
                (int)(location.X * 1000), (int)(location.Z * 1000)).CoordinateString;
            if (location.IsReference)
                label += " · " + T("info.vendorLocationReference");
        }, Report);
        coordinates[location] = label;
        return label;
    }

    public void Dispose() => Close();
}
