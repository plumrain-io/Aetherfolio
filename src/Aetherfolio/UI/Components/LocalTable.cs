using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>当前表格布局中的排序投影，关闭/切页只释放行，保留此轻量状态。</summary>
public sealed class LocalTableState(string key = "", LocalTableStateStore? store = null)
    : LocalTableStateModel(key, store)
{
    private uint? restoredTableId;
    private readonly record struct ColumnBinding(uint UserId, string? Key, bool Sortable, bool Enabled);
    private ColumnBinding[] restoredColumns = [];
    private IReadOnlyList<LocalTableSort>? restoredSorts;

    public unsafe void DrawHeaders(IReadOnlyDictionary<uint, string> columns, Action? drawHeaders = null, bool preserveHiddenSorts = false)
    {
        void Draw()
        {
            if (drawHeaders is null)
                ImGui.TableHeadersRow();
            else
                drawHeaders();
        }
        var table = ImGuiP.GetCurrentTable();
        if (table.IsNull)
            return;
        var initializing = table.IsInitializing;
        // 先完成本帧列布局，才能给表头恢复方向；不能只改行排序而让箭头留在旧状态。
        var specs = ImGui.TableGetSortSpecs();
        if (specs.IsNull)
        {
            Draw();
            return;
        }
        var restore = restoredTableId != table.ID || initializing || restoredColumns.Length != table.ColumnsCount
            || !ReferenceEquals(restoredSorts, Sorts);
        for (var index = 0; !restore && index < table.ColumnsCount; index++)
        {
            var column = table.Columns.Data[index];
            columns.TryGetValue(column.UserID, out var name);
            restore = restoredColumns[index] != new ColumnBinding(column.UserID, name,
                (column.Flags & ImGuiTableColumnFlags.NoSort) == 0, column.IsEnabled != 0);
        }
        if (restore)
        {
            // 列布局不变的普通帧不创建集合；仅初始化或动态列变化时投影一次。
            var bindings = new ColumnBinding[table.ColumnsCount];
            var available = new List<(int Index, string Key)>();
            for (var index = 0; index < table.ColumnsCount; index++)
            {
                var column = table.Columns.Data[index];
                columns.TryGetValue(column.UserID, out var name);
                var sortable = (column.Flags & ImGuiTableColumnFlags.NoSort) == 0;
                bindings[index] = new(column.UserID, name, sortable, column.IsEnabled != 0);
                if (sortable && name is not null && (!preserveHiddenSorts || column.IsEnabled != 0))
                    available.Add((index, name));
            }
            ReconcileSorts(preserveHiddenSorts ? columns.Values.ToArray() : available.Select(x => x.Key).ToArray());
            if (available.Count > 0)
            {
                // 公共组件的表格统一启用 SortTristate；None 表示显式无排序。
                // 使用宿主绑定的函数，不写内部偏移，不保存原生表格/列指针到下一帧。
                ImGuiP.TableSetColumnSortDirection(available[0].Index, ImGuiSortDirection.None, false);
                var append = false;
                foreach (var sort in Sorts)
                {
                    var column = available.Find(x => x.Key == sort.Key);
                    if (column.Key is null)
                        continue;
                    ImGuiP.TableSetColumnSortDirection(column.Index,
                        sort.Descending ? ImGuiSortDirection.Descending : ImGuiSortDirection.Ascending, append);
                    append = true;
                }
            }
            specs = ImGui.TableGetSortSpecs();
            specs.SpecsDirty = false;
            restoredTableId = table.ID;
            restoredColumns = bindings;
            restoredSorts = Sorts;
        }
        Draw();
        AdaptiveTable.DrawResizeHandles();
        specs = ImGui.TableGetSortSpecs();
        if (!specs.SpecsDirty)
            return;
        var next = new List<LocalTableSort>();
        for (var i = 0; i < specs.SpecsCount; i++)
        {
            var spec = specs.Specs[i];
            if (columns.TryGetValue(spec.ColumnUserID, out var name)
                && spec.SortDirection is ImGuiSortDirection.Ascending or ImGuiSortDirection.Descending)
                next.Add(new(name, spec.SortOrder, spec.SortDirection == ImGuiSortDirection.Descending));
        }
        if (preserveHiddenSorts)
            foreach (var sort in Sorts)
                if (restoredColumns.Any(x => x.Key == sort.Key && !x.Enabled))
                    next.Add(sort with
                    {
                        Order = next.Count
                    });
        AcceptSortSpecs(next, dirty: true);
        restoredSorts = Sorts;
        specs.SpecsDirty = false;
    }
}

public static class LocalTableUi
{
    private const string RowMenuId = "row.context";

    // 在同一行的 PushID 作用域内，每个可交互单元格只负责打开，列循环结束后只提交一次菜单。
    internal static void OpenRowMenuOnItemClick()
        => ImGui.OpenPopupOnItemClick(RowMenuId, ImGuiPopupFlags.MouseButtonRight);

    internal static bool BeginRowMenu() => ImGui.BeginPopup(RowMenuId);

    public readonly record struct FilterColumn(string Key, bool Enabled = true, string? Placeholder = null,
        string? Hint = null, bool Sensitive = false);

    /// <summary>过滤资格与排序资格分开；动作列不产生过滤输入框。</summary>
    public static bool DrawFilterRow(LocalTableState state, IReadOnlyList<FilterColumn> columns,
        Func<string, string>? privatePreview = null, IReadOnlyCollection<string>? allFilterableColumns = null)
    {
        state.ReconcileFilters(allFilterableColumns ?? columns.Where(x => x.Enabled).Select(x => x.Key).ToArray());
        var changed = false;
        // 留白归筛选行，不额外插入一行，避免改变冻结行数和虚拟列表的起点。
        var style = ImGui.GetStyle();
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers, ImGui.GetFrameHeightWithSpacing() + style.CellPadding.Y * 2);
        foreach (var column in columns)
        {
            if (!ImGui.TableNextColumn() || !column.Enabled)
                continue;
            ImGui.SetNextItemWidth(-1);
            var changedHere = column.Sensitive
                ? DrawFilterInput(state, column.Key, "##local.filter." + column.Key, privatePreview)
                : DrawVisibleFilterInput(state, column);
            if (changedHere)
                changed = true;
            if (column.Hint is { } hint && ImGui.IsItemHovered())
                AetherfolioTheme.Tooltip(hint);
        }
        return changed;
    }

    private static bool DrawVisibleFilterInput(LocalTableState state, FilterColumn column)
    {
        var value = state.Filter(column.Key);
        var edited = column.Placeholder is { } placeholder
            ? TextInput.WithHint("##local.filter." + column.Key, placeholder, ref value, UserInputLimits.ColumnFilter)
            : TextInput.Draw("##local.filter." + column.Key, ref value, UserInputLimits.ColumnFilter);
        return edited && state.SetFilter(column.Key, value);
    }

    internal static bool DrawFilterInput(LocalTableState state, string key, string id,
        Func<string, string>? privatePreview)
    {
        var value = state.Filter(key);
        var edited = TextInput.Draw(id, ref value, UserInputLimits.ColumnFilter, ImGuiInputTextFlags.Password);
        if (privatePreview is not null && value.Length > 0 && ImGui.IsItemHovered())
            AetherfolioTheme.Tooltip(privatePreview(value));
        return edited && state.SetFilter(key, value);
    }

    public static void DrawEmptyRow(string message)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        ImGui.TextDisabled(message);
    }
}

/// <summary>单行混排表格：命中区和裁剪器使用完整行高，图标与文字单独沿纵向居中。</summary>
internal readonly struct TableRowLayout
{
    public float ContentHeight
    {
        get;
    }
    public float Height
    {
        get;
    }

    public TableRowLayout(float minimumContentHeight)
    {
        ContentHeight = Math.Max(ImGui.GetFrameHeight(), minimumContentHeight);
        Height = MathF.Ceiling(ContentHeight + ImGui.GetStyle().CellPadding.Y * 2);
    }

    public void Align(float height)
        => ImGui.SetCursorPosY(ImGui.GetCursorPosY() + Math.Max(0, (ContentHeight - height) * .5f));

    public void AlignText() => Align(ImGui.GetTextLineHeight());

    public void SameLineText(float top)
    {
        ImGui.SameLine();
        ImGui.SetCursorPosY(top + (ContentHeight - ImGui.GetTextLineHeight()) * .5f);
    }

    public bool FirstColumnCheckbox(string id, ref bool selected)
    {
        // 表格没有外侧留白，首列可见范围还包括分隔线前的内边距。
        var width = ImGui.GetContentRegionAvail().X + ImGui.GetStyle().CellPadding.X;
        var frame = ImGui.GetFrameHeight();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, (width - frame) * .5f));
        Align(frame);
        return ImGui.Checkbox(id, ref selected);
    }
}
