using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    // 每页只保存自己的组件输入；派生行离页即释放，不复制公共静态目录。
    private sealed class ItemPageComponents(ItemBrowseScope scope, LocalTableStateStore store)
    {
        public readonly LocalTableState Table = new("main.items." + scope.ToString().ToLowerInvariant(), store);
        public readonly LocalTableProjection<ItemBrowseRow> Projection = new();
        public readonly ItemSearchInput Search = new();
        public readonly ItemTypePicker Types = new();
        public string Minimum = "";
        public string Maximum = "";
        public long? ObservedMinimum, ObservedMaximum;
        public long ObservedReset = -1;
        public bool RestoreScroll = true;
        public bool RestoreSlotScroll = true;
        public bool AutomaticColumns = true;
        public bool ResetColumnWidths;
        public int PageInput = 1;
        public int ObservedPage = -1;
        public string? TableLayout;
        public IReadOnlyList<ItemBrowseRow>? CandidateRows;
        public DataPickerSelection<ItemKey, ItemBatchCandidate>? Candidates;
        public IReadOnlyList<ItemBrowseRow>? ColumnRows;
        public ItemTableLayoutKey? ColumnLayout;
        public IReadOnlyList<ItemTableColumn> Columns = [];
        public Dictionary<uint, string> ColumnKeys = [];
        public LocalTableUi.FilterColumn[] FilterColumns = [];
        public IReadOnlyList<LocalTableColumn<ItemBrowseRow>> ProjectionColumns = [];
        public IReadOnlyList<LocalTableColumn<ItemBrowseRow>> GetProjectionColumns() => ProjectionColumns;

        public void Release()
        {
            Projection.Release();
            Types.Reset();
            CandidateRows = null;
            Candidates = null;
            ColumnRows = null;
            ColumnLayout = null;
            Columns = [];
            ColumnKeys.Clear();
            FilterColumns = [];
            ProjectionColumns = [];
            RestoreScroll = true;
            RestoreSlotScroll = true;
        }

        public void ResetInputs()
        {
            Release();
            Search.Reset();
            Minimum = Maximum = "";
            ObservedMinimum = ObservedMaximum = null;
            ObservedReset = -1;
            TableLayout = null;
        }
    }

    private sealed record ItemTableLayoutKey(bool Catalog, bool MaskNames, string Locale, float FontSize, float Scale, float Padding, float Spacing);

    private readonly Dictionary<ItemBrowseScope, ItemPageComponents> itemPageComponents = [];
    private ItemBrowseScope? displayedItemScope;
    private ItemPageComponents ItemComponents => itemPageComponents[state.BrowseScope];
    private LocalTableState itemTable => ItemComponents.Table;
    private LocalTableProjection<ItemBrowseRow> itemProjection => ItemComponents.Projection;
    private ItemSearchInput itemSearchInput => ItemComponents.Search;
    private ItemTypePicker itemTypes => ItemComponents.Types;

    private void DrawItems()
    {
        ImGui.PushID("items.page." + state.BrowseScope);
        try
        {
            DrawItemsCore();
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private void SynchronizeItemPage()
    {
        var next = state.IsItemPage ? state.BrowseScope : (ItemBrowseScope?)null;
        if (displayedItemScope == next)
            return;
        if (displayedItemScope is { } previous)
            itemPageComponents[previous].Release();
        displayedItemScope = next;
        ResetSaveFilterDialog();
        state.CancelItemBatch();
        if (next is { } current)
            itemPageComponents[current].RestoreScroll = true;
    }
}
