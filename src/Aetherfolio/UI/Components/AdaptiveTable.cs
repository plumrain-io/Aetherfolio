using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>Shared dense-table sizing and minimum-aware resize handles, separate from query and row state.</summary>
internal static class AdaptiveTable
{
    public const ImGuiTableFlags Flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY
        | ImGuiTableFlags.Resizable | ImGuiTableFlags.Reorderable | ImGuiTableFlags.Hideable
        | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate;

    public static unsafe void ResetColumns()
    {
        var table = ImGuiP.GetCurrentTable();
        if (!table.IsNull)
        {
            var state = GetSizingState(table.ID);
            state.Minimums.Clear();
            state.PendingWidths.Clear();
            state.UserResizedColumns.Clear();
            state.Initialized = false;
            if (activeResizeTable == table.ID)
                ClearActiveResize();
        }
        ImGuiP.TableResetSettings(ImGuiP.GetCurrentTable());
    }

    /// <summary>Returns the native width request for a column in the current table.</summary>
    public static unsafe float ColumnWidthRequest(int index)
        => ImGuiP.GetCurrentTable().Columns.Data[index].WidthRequest;

    /// <summary>Updates a native width request without changing the table's saved order or visibility.</summary>
    public static void SetColumnWidth(int index, float width) => ImGuiP.TableSetColumnWidth(index, width);

    private sealed class TableSizingState
    {
        public readonly Dictionary<uint, float> Minimums = [];
        public readonly Dictionary<uint, float> PendingWidths = [];
        public readonly HashSet<uint> UserResizedColumns = [];
        public bool Initialized;
    }

    private static readonly Dictionary<uint, TableSizingState> SizingStates = [];
    private static uint activeResizeTable;
    private static uint activeResizeColumn;
    private static float activeResizeMouseX;
    private static float activeResizeWidth;

    public static unsafe void SetupColumn(string label, uint id, float preferred, float minimum,
        bool enabled = true, ImGuiTableColumnFlags flags = ImGuiTableColumnFlags.None, bool resetWidth = false,
        float? stretchWeight = null)
    {
        var table = ImGuiP.GetCurrentTable();
        var index = table.DeclColumnsCount;
        var stretch = stretchWeight is not null;
        minimum = Math.Max(minimum, ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2 + AetherfolioTheme.Space(16));
        var defaultWidth = Math.Max(minimum, preferred);
        var setupWidth = stretch ? Math.Max(0.01f, stretchWeight!.Value) : defaultWidth;
        var sizing = stretch ? ImGuiTableColumnFlags.WidthStretch : ImGuiTableColumnFlags.WidthFixed;
        var sizingState = GetSizingState(table.ID);
        if (table.IsInitializing && !sizingState.Initialized)
        {
            sizingState.Minimums.Clear();
            sizingState.PendingWidths.Clear();
            sizingState.UserResizedColumns.Clear();
            sizingState.Initialized = true;
            if (activeResizeTable == table.ID)
                ClearActiveResize();
        }
        sizingState.Minimums[id] = minimum;
        // Native widths/order remain in the same table settings across all responsive modes.
        // Visibility belongs to the existing preference store; auto-fit must not persist a forced hide.
        // NoDirectResize suppresses ImGui's unconstrained border handler without disabling the table's
        // Resizable settings. DrawHeaders installs the equivalent user-facing handle with per-column minima.
        ImGui.TableSetupColumn(label, sizing | ImGuiTableColumnFlags.NoDirectResize | ImGuiTableColumnFlags.NoHide
            | (flags & ~(ImGuiTableColumnFlags.WidthFixed | ImGuiTableColumnFlags.WidthStretch))
            | (enabled ? ImGuiTableColumnFlags.None : ImGuiTableColumnFlags.Disabled), setupWidth, id);
        ImGui.TableSetColumnEnabled(index, enabled);
        if (stretch)
        {
            if (sizingState.PendingWidths.Remove(id, out var pendingStretchWidth))
            {
                ImGuiP.TableSetColumnWidth(index, Math.Max(minimum, pendingStretchWidth));
                sizingState.UserResizedColumns.Add(id);
            }
            return;
        }
        var current = table.Columns.Data[index].WidthRequest;
        if (resetWidth)
            ImGuiP.TableSetColumnWidth(index, defaultWidth);
        else if (sizingState.PendingWidths.Remove(id, out var pendingWidth))
        {
            ImGuiP.TableSetColumnWidth(index, Math.Max(minimum, pendingWidth));
            sizingState.UserResizedColumns.Add(id);
        }
        else if (current < minimum)
            ImGuiP.TableSetColumnWidth(index, minimum);
    }

    public static unsafe bool WasUserResized(uint columnId)
    {
        var table = ImGuiP.GetCurrentTable();
        return !table.IsNull && SizingStates.TryGetValue(table.ID, out var state)
            && state.UserResizedColumns.Contains(columnId);
    }

    public static unsafe void DrawResizeHandles()
    {
        var table = ImGuiP.GetCurrentTable();
        if (table.IsNull || !SizingStates.TryGetValue(table.ID, out var sizingState))
            return;

        var cursor = ImGui.GetCursorScreenPos();
        var rowTop = table.RowPosY1;
        var rowBottom = Math.Max(rowTop + ImGui.GetFrameHeight(), table.RowPosY2);
        // ImGui 结束单元格时仍会追加底部 padding，命中区不能再把表头向下撑高。
        var height = Math.Max(1, rowBottom - rowTop - ImGui.GetStyle().CellPadding.Y);
        var hitWidth = AetherfolioTheme.Space(10);
        for (var index = 0; index < table.ColumnsCount; index++)
        {
            var column = table.Columns.Data[index];
            if (column.IsEnabled == 0 || column.NextEnabledColumn < 0
                || (column.Flags & ImGuiTableColumnFlags.NoResize) != 0
                || !sizingState.Minimums.ContainsKey(column.UserID))
                continue;

            var boundaryX = column.MaxX;
            if (!ImGui.TableSetColumnIndex(index))
                continue;
            ImGui.SetCursorScreenPos(new(boundaryX - hitWidth * .5f, rowTop));
            ImGui.PushID(unchecked((int)table.ID));
            ImGui.PushID(unchecked((int)column.UserID));
            ImGui.InvisibleButton("###adaptive.column.resize", new(hitWidth, height),
                (ImGuiButtonFlags)ImGuiButtonFlagsPrivate.AllowItemOverlap);
            var hovered = ImGui.IsItemHovered();
            var active = ImGui.IsItemActive();
            var deactivated = ImGui.IsItemDeactivated();
            if (ImGui.IsItemActivated())
            {
                activeResizeTable = table.ID;
                activeResizeColumn = column.UserID;
                activeResizeMouseX = ImGui.GetMousePos().X;
                activeResizeWidth = column.WidthRequest;
            }
            if ((active || deactivated) && activeResizeTable == table.ID && activeResizeColumn == column.UserID)
            {
                var width = Math.Max(sizingState.Minimums[column.UserID],
                    activeResizeWidth + ImGui.GetMousePos().X - activeResizeMouseX);
                sizingState.PendingWidths[column.UserID] = width;
                if (Math.Abs(width - activeResizeWidth) > .5f)
                    sizingState.UserResizedColumns.Add(column.UserID);
            }
            if (deactivated && activeResizeTable == table.ID && activeResizeColumn == column.UserID)
                ClearActiveResize();
            if (hovered || active)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
                ImGui.GetWindowDrawList().AddLine(new(boundaryX, rowTop), new(boundaryX, rowTop + height),
                    ImGui.GetColorU32(active ? ImGuiCol.SeparatorActive : ImGuiCol.SeparatorHovered), 1);
            }
            ImGui.PopID();
            ImGui.PopID();
        }
        ImGui.SetCursorScreenPos(cursor);
    }

    private static TableSizingState GetSizingState(uint tableId)
    {
        if (SizingStates.TryGetValue(tableId, out var state))
            return state;
        if (SizingStates.Count >= 64)
        {
            SizingStates.Clear();
            ClearActiveResize();
        }
        state = new();
        SizingStates.Add(tableId, state);
        return state;
    }

    private static void ClearActiveResize()
    {
        activeResizeTable = 0;
        activeResizeColumn = 0;
        activeResizeMouseX = 0;
        activeResizeWidth = 0;
    }

    public static unsafe void FreezeIdentity(int columns, int rows, float available)
    {
        var table = ImGuiP.GetCurrentTable();
        var width = 0f;
        for (var i = 0; i < columns; i++)
            width += table.Columns.Data[i].WidthRequest + ImGui.GetStyle().CellPadding.X * 2;
        // An oversized user-resized identity column must not cover the entire scrolling area.
        ImGui.TableSetupScrollFreeze(width <= available - AetherfolioTheme.Space(90) ? columns : 0, rows);
    }
}
