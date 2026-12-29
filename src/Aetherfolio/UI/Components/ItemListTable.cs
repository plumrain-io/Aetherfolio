using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>可编辑物品清单的列预算：名称使用余量，数值与动作紧凑，空间不足时表内横向滚动。</summary>
internal static class ItemListTable
{
    internal sealed record Column(string Key, uint Id, string HeaderKey, float Width,
        bool Compact = false, bool Sortable = true, bool Filterable = true, int? EditorMaximum = null);

    internal static readonly IReadOnlyList<Column> Crafting =
    [
        new("item", 1, "ui.table.item", 240),
        new("job", 2, "craftingList.job", 72, Compact: true),
        new("notebook", 3, "goals.notebookColumn", 140),
        new("level", 4, "craftingList.level", 60, Compact: true),
        new("crafts", 5, "craftingList.crafts", 0, Compact: true, EditorMaximum: UserInputLimits.MaximumCrafts),
        new("remove", 6, "common.remove", 48, Compact: true, Sortable: false, Filterable: false)
    ];

    internal static readonly IReadOnlyList<Column> Materials =
    [
        new("item", 1, "ui.table.item", 240),
        new("quantity", 2, "craftingList.materialQuantity", 100, Compact: true),
        new("source", 3, "craftingList.materialSource", 240)
    ];

    internal static readonly IReadOnlyList<Column> Withdrawal =
    [
        new("item", 1, "ui.table.item", 240),
        new("quantity", 2, "retainer.withdraw.requested", 0, Compact: true, EditorMaximum: (int)RetainerWithdrawalList.MaximumQuantity),
        new("remaining", 3, "retainer.withdraw.remaining", 80, Compact: true, Sortable: false, Filterable: false),
        new("actions", 4, "retainer.withdraw.list.actions", 60, Compact: true, Sortable: false, Filterable: false)
    ];

    internal const ImGuiTableFlags Flags = ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV
        | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.Resizable
        | ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.Sortable
        | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate;

    internal static unsafe void SetupColumns(IReadOnlyList<Column> columns, Func<string, string> text,
        float availableWidth)
    {
        var table = ImGuiP.GetCurrentTable();
        var required = 0f;
        Span<float> widths = stackalloc float[columns.Count];
        for (var index = 0; index < columns.Count; index++)
        {
            var column = columns[index];
            var label = text(column.HeaderKey);
            var minimum = Math.Max(AetherfolioTheme.Space(column.Width),
                ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2 + AetherfolioTheme.Space(16));
            if (column.EditorMaximum is { } maximum)
                minimum = Math.Max(minimum, NumberInput.Width(maximum));
            var requested = table.Columns.Data[index].WidthRequest;
            widths[index] = index == 0 || column.Compact ? minimum : Math.Max(minimum, requested);
            if (index > 0)
                required += widths[index];
        }
        // 固定列允许ScrollX保住最低宽度；宽窗的额外空间全部留给名称。
        required += table.OuterPaddingX * 2
            + (table.CellSpacingX1 + table.CellSpacingX2 + ImGui.GetStyle().CellPadding.X * 2) * columns.Count;
        widths[0] = Math.Max(widths[0], availableWidth - required);
        for (var index = 0; index < columns.Count; index++)
        {
            var column = columns[index];
            var flags = ImGuiTableColumnFlags.NoHide
                | ImGuiTableColumnFlags.WidthFixed
                | (column.Sortable ? ImGuiTableColumnFlags.None : ImGuiTableColumnFlags.NoSort);
            var automatic = index == 0 || column.Compact;
            if (automatic)
                flags |= ImGuiTableColumnFlags.NoResize;
            // NoResize列以本帧声明宽度为准；原生布局会覆盖对此类列的手动SetColumnWidth。
            ImGui.TableSetupColumn(text(column.HeaderKey), flags, widths[index], column.Id);
            if (Math.Abs(table.Columns.Data[index].WidthRequest - widths[index]) > .5f)
            {
                // 声明宽度和请求宽度同时更新，离屏列在换语言/缩放后的首帧也不能保留旧值。
                ImGuiP.TableSetColumnWidth(index, widths[index]);
            }
            ImGui.TableSetColumnEnabled(index, true);
        }
        ImGui.TableSetupScrollFreeze(0, 2);
    }

    internal static void DrawHeaders(IReadOnlyList<Column> columns, LocalTableState state)
    {
        state.DrawHeaders(columns.ToDictionary(x => x.Id, x => x.Key));
        LocalTableUi.DrawFilterRow(state, columns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable)).ToArray());
    }

}
