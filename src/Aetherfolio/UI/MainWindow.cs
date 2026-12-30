using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Game.Inventory;
using Dalamud.Interface;
using Dalamud.Interface.ManagedFontAtlas;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow : WorkspaceWindow, IDisposable
{
    public override string RecoveryTitle => T("launcher.workspace");
    public override FontAwesomeIcon RecoveryIcon => FontAwesomeIcon.Home;
    private readonly Workspace state;
    private readonly MainWindowNavigationPreference navigationPreference;
    private readonly MainWindowVisibility visibility = new();
    public ItemInformationWindow? Information
    {
        get; set;
    }
    private float inlineWidth = 390;
    private float itemHeaderWidth;
    private float MinimumPageWidth => state.IsItemPage
        ? Math.Max(Theme.Space(360), itemHeaderWidth + Theme.Space(300))
        : Theme.Space(state.Page == WorkspacePage.Goals ? 400 : 340);
    public bool CanAttachInformation => IsOpen && !IsMinimized && contentWidth >= MinimumPageWidth + Theme.Space(338);
    private float contentWidth;
    public void Reveal()
    {
        visibility.Reveal();
        Restore();
    }
    public void ToggleVisibility()
    {
        if (IsMinimized)
        {
            Reveal();
            return;
        }
        if (visibility.ShouldClose(IsOpen))
        {
            IsOpen = false;
            visibility.Close();
        }
        else
            Reveal();
    }
    private long observedPersonalScope;
    private readonly ITextureProvider textures;
    private ISharedImmediateTexture? aboutLogo;
    private readonly JobFilterSelector jobFilters;
    private readonly ItemInfoPanel itemInfo;
    private readonly IFontHandle navigationFont;
    private bool navigationFontFailureReported;
    private readonly HashSet<uint> failedRecipeIcons = [];
    private bool recipeDetailSideBySide;
    private string materialsTag = "";
    private readonly LocalTableState planMaterialsTable;
    private readonly LocalTableState retainerSummaryTable;
    private readonly LocalTableState integrationTable;
    private readonly LocalTableProjection<RetainerSummaryRow> retainerSummaryProjection = new();
    private readonly LocalTableProjection<Aetherfolio.Integrations.OptionalPluginStatus> integrationProjection = new();
    private WeakReference<IReadOnlyList<RetainerOwner>>? observedSummaryOwners;
    private WeakReference<IReadOnlyList<StorageContainer>>? observedSummaryContainers;
    private WeakReference<IReadOnlyList<StorageUsage>>? observedSummaryCapacity;
    private IReadOnlyList<RetainerSummaryRow>? retainerSummaryRows;
    private WorkspacePage? observedTablePage;
    private int mockState = 3;
    private readonly Action<ItemFact, ItemKey> openVendorLocations;
    private StyleScope? windowStyle;
    private readonly ExceptionCircuitBreaker drawing = new();
    private readonly MockIntegrationAdapter mock = new();
    private readonly IntegrationGateway mockGateway;
    private static readonly IntegrationState[] MockStates = [IntegrationState.Ready, IntegrationState.NotInstalled, IntegrationState.Incompatible, IntegrationState.Unknown];
    private string T(string key, object? arguments = null) => state.Text.T(key, arguments);
    private string Label(string key, string id) => T(key) + "###" + id;
    private bool Wide => ImGui.GetContentRegionAvail().X >= Theme.Space(610);
    private static string IntegrationKey(IntegrationState status)
    {
        var name = status.ToString();
        return "ui.integrationState." + char.ToLowerInvariant(name[0]) + name[1..];
    }
    public MainWindow(Workspace state, ITextureProvider textures, IUiBuilder uiBuilder,
        Action<ItemFact, ItemKey> openVendorLocations, MainWindowNavigationPreference navigationPreference)
        : base(state.Text, "app.title", "Aetherfolio.Main")
    {
        this.state = state;
        this.textures = textures;
        ExceptionBoundary.Run("ui.about.logo", () => aboutLogo = textures.GetFromManifestResource(
            typeof(MainWindow).Assembly, "Aetherfolio.Resources.plumrain-lockup-reverse.png"), Report);
        this.openVendorLocations = openVendorLocations;
        mockGateway = new(mock);
        foreach (var scope in Enum.GetValues<ItemBrowseScope>())
            itemPageComponents.Add(scope, new(scope, state.LocalTableStates));
        optimizationTable = new("main.inventory-optimization", state.LocalTableStates);
        checklistTable = new("main.organization-checklist", state.LocalTableStates);
        craftingTable = new("main.crafting-list", state.LocalTableStates);
        craftingMaterialsTable = new("main.crafting-materials", state.LocalTableStates);
        planMaterialsTable = new("main.plan-materials", state.LocalTableStates);
        retainerSummaryTable = new("main.retainer-summary", state.LocalTableStates);
        integrationTable = new("main.integrations", state.LocalTableStates);
        tagTable = new("main.tags", state.LocalTableStates);
        savedFilterTable = new("main.saved-filters", state.LocalTableStates);
        recipeTable = new("main.recipes", state.LocalTableStates);
        gatheringNotebookTable = new("main.gathering-notebook", state.LocalTableStates);
        achievementTable = new("main.achievements", state.LocalTableStates);
        retainerVentureTable = new("main.retainer-ventures", state.LocalTableStates);
        retainerVenturePage = retainerVentureTable.Page;
        retainerVentureSelected = retainerVentureTable.SelectedId ?? 0;
        retainerVentureDetailsOpen = retainerVentureSelected != 0;
        this.navigationPreference = navigationPreference;
        navigationCollapsed = navigationPreference.Value.Collapsed;
        navigationWidth = navigationPreference.Value.Width;
        navigationWidthCustomized = navigationPreference.Value.WidthCustomized;
        state.RestoreNavigationHistory(navigationPreference.History);
        jobFilters = new(textures, state.Trace);
        itemInfo = new(state, new((item, key) => OpenItemInformation(item, key.IsHQ),
            (item, key) => DrawItemContextMenu(item, key, includeInspect: true), LocateItem,
            (item, key, recipeId) => DrawItemContextMenu(item, key, includeInspect: true, recipeId: recipeId),
            (item, _) => OpenRelatedRecipes(item),
            item => OpenRelatedAchievements(item), OpenSources: key =>
            {
                if (state.Game.FindItem(key.ItemId) is { } item)
                    OpenVendorLocations(item, key);
            }), textures);
        Size = new(960, 680);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new(680, 480), MaximumSize = new(float.MaxValue, float.MaxValue) };
        Flags = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        // 按实际字号烘焙中文与符号；插件私有图集由宿主随字体/DPI设置异步重建。
        // 默认17px得到19px，保留侧栏字号增大；不在绘制时拉伸已有字形贴图。
        navigationFont = uiBuilder.FontAtlas.NewDelegateFontHandle(e => e.OnPreBuild(
            tk => tk.AddDalamudDefaultFont(MathF.Round(uiBuilder.FontDefaultSizePx * 1.12f))));
    }
    public void ResetFailure() => drawing.Reset();
    private void OpenVendorLocations(ItemFact item, ItemKey key) => openVendorLocations(item, key);
    private void CloseForFailure()
    {
        IsOpen = false;
        ReleasePageCaches();
    }
    public override void OnClose() => ExceptionBoundary.Run("ui.main.close", () =>
    {
        if (Information?.IsInline == true)
        {
            state.CloseItemInformation();
            if (state.ItemInformation.IsOpen)
            {
                IsOpen = true;
                BringToFront();
                return;
            }
        }
        visibility.Close();
        PersistNavigation();
        ReleasePageCaches(preserveViewState: true);
    }, Report);
    private void ReleasePageCaches() => ReleasePageCaches(preserveViewState: false);
    private void ReleasePageCaches(bool preserveViewState)
    {
        state.LocalTableStates.Flush();
        ResetSaveFilterDialog();
        foreach (var components in itemPageComponents.Values)
            components.Release();
        displayedItemScope = null;
        state.SetItemBrowserActive(false);
        state.SetInventoryOptimizationActive(false);
        state.SetRecipeBrowserActive(false);
        itemInfo.Reset();
        state.SetAchievementsActive(false);
        if (preserveViewState)
            SuspendAchievementUi();
        else
            ResetAchievementUi();
        // 共享的有界物品事实不属于主窗口；独立详情/来源仍可能使用。
        ReleaseRetainerPageCaches();
        ReleaseGoalPageCaches();
        ReleaseGatheringNotebookCaches();
        ReleaseStorageViewCaches();
        ReleaseCraftingListCaches();
        ResetCraftingListEditor();
        ReleaseManagementCaches();
        ReleaseOptimizationCaches();
        checklistProjection.Release();
        // 关闭只释放可重建数据；表头筛选/排序等轻量输入已由公共存储保留。
    }
    private void Report(string operation, Exception exception) => state.Trace.Fault(operation, exception);
    public override void PreDraw()
        => drawing.Run("ui.preDraw", () =>
        {
            visibility.BeginDraw();
            Collapsed = false;
            CollapsedCondition = ImGuiCond.Always;
            windowStyle = Theme.Window();
        }, Report, CloseForFailure);
    public override void PostDraw()
    {
        var style = windowStyle;
        windowStyle = null;
        ExceptionBoundary.Run("ui.postDraw", () =>
        {
            style?.Dispose();
            state.SetItemBrowserActive(IsOpen && visibility.ContentVisible && state.IsItemPage);
        }, Report, CloseForFailure);
    }
    public override void Draw()
    {
        visibility.ContentDrawn();
        drawing.Run("ui.draw", DrawCore, Report, CloseForFailure);
    }
    private void DrawCore()
    {
        RepairRestoredBounds();
        if (observedTablePage != state.Page)
        {
            state.LocalTableStates.Flush();
            observedTablePage = state.Page;
        }
        if (observedPersonalScope != state.PersonalScopeRevision)
        {
            observedPersonalScope = state.PersonalScopeRevision;
            foreach (var components in itemPageComponents.Values)
                components.ResetInputs();
            ResetItemBatchUi();
            organizationChecklistVisible = false;
            itemInfo.Reset();
            ResetAchievementUi();
            ResetGatheringNotebookUi();
            ResetGoalBrowserState();
            materialsTag = "";
            newTag = "";
            tagName = "";
            contextTagName = "";
            newSavedFilterName = "";
            savedFilterName = "";
            selectedSavedFilter = activeSavedFilter = null;
            ResetSaveFilterDialog();
            editingTag = null;
            deletingTag = null;
            locatedSlot = null;
            ReleaseStorageViewCaches();
            editingSavedFilter = null;
            deletingSavedFilter = null;
            optimizationSelected = null;
            retainerVentureSelected = 0;
            retainerVenturePage = 0;
            retainerVentureOwner = null;
            retainerVentureQuery = "";
            retainerVenturePageQuery = null;
            ReleaseRetainerPageCaches();
            ReleaseCraftingListCaches();
            ResetCraftingListEditor();
            ReleaseManagementCaches();
            ReleaseOptimizationCaches();
            checklistProjection.Release();
        }
        RestoreNotebookViews();
        SynchronizeItemPage();
        using var theme = Theme.Content();
        using var tooltipArea = Theme.TooltipArea();
        itemHeaderWidth = ImGui.CalcTextSize(T("ui.table.item")).X;
        if (state.Page != WorkspacePage.Retainers)
            ReleaseRetainerPageCaches();
        var showSidebar = !navigationCollapsed;
        if (showSidebar)
            DrawSidebar();
        state.SetItemBrowserActive(state.IsItemPage);
        if (!state.IsItemPage)
            ReleaseStorageViewCaches();
        state.SetInventoryOptimizationActive(state.Page == WorkspacePage.InventoryOptimization);
        state.SetRecipeBrowserActive(state.Page == WorkspacePage.Goals);
        state.SetAchievementsActive(state.Page == WorkspacePage.Achievements);
        if (state.Page != WorkspacePage.Goals)
            ReleaseGoalPageCaches();
        if (state.Page != WorkspacePage.Achievements)
            ResetAchievementUi();
        if (state.Page != WorkspacePage.GatheringNotebook)
            ReleaseGatheringNotebookCaches();
        if (state.Page != WorkspacePage.CraftingList)
            ReleaseCraftingListCaches();
        ReleaseManagementCaches(state.Page);
        if (state.Page != WorkspacePage.InventoryOptimization)
            ReleaseOptimizationCaches();
        if (state.Page != WorkspacePage.InventoryOptimization || !organizationChecklistVisible)
            checklistProjection.Release();
        if (showSidebar)
            ImGui.SameLine(0, 0);
        contentWidth = ImGui.GetContentRegionAvail().X;
        var inline = Information?.IsInline == true && state.ItemInformation.IsOpen;
        var budget = WorkspaceLayout.Calculate(contentWidth, inline, Theme.Space(inlineWidth), MinimumPageWidth, Theme.Space(330), Theme.Space(8));
        var width = budget.DetailWidth;
        // Keep the host stable near the width boundary. A narrow workspace gets a stacked detail area.
        var sideBySide = budget.SideBySide;
        var availableHeight = ImGui.GetContentRegionAvail().Y;
        var stackedHeight = inline && !sideBySide
            ? WorkspaceLayout.StackedBodyHeight(availableHeight, Theme.Space(250), Theme.Space(220), ImGui.GetStyle().ItemSpacing.Y) : 0;
        var compactInformation = inline && !sideBySide && stackedHeight == 0;
        var height = stackedHeight > 0 ? stackedHeight
            : compactInformation ? Math.Max(1, availableHeight - ImGui.GetFrameHeightWithSpacing()) : 0;
        BeginNoScrollChild("Aetherfolio.Content", new(sideBySide ? contentWidth - width - Theme.Space(8) : 0, height), false, () =>
        {
            DrawPageHeader();
            DrawPageRefreshActions();
            Child("Aetherfolio.PageBody", Vector2.Zero, false, () =>
            {
                switch (state.Page)
                {
                    case WorkspacePage.Overview:
                        DrawOverview();
                        break;
                    case WorkspacePage.Inventory:
                    case WorkspacePage.Catalog:
                    case WorkspacePage.Personal:
                        DrawItems();
                        break;
                    case WorkspacePage.InventoryOptimization:
                        DrawInventoryOptimization();
                        break;
                    case WorkspacePage.Goals:
                        DrawGoals();
                        break;
                    case WorkspacePage.GatheringNotebook:
                        DrawGatheringNotebook();
                        break;
                    case WorkspacePage.Achievements:
                        DrawAchievements();
                        break;
                    case WorkspacePage.Retainers:
                        DrawRetainers();
                        break;
                    case WorkspacePage.CraftingList:
                        DrawCraftingList();
                        break;
                    case WorkspacePage.Tags:
                        DrawPersonalManagement(DrawTagManager);
                        break;
                    case WorkspacePage.Filters:
                        DrawPersonalManagement(DrawSavedItemFilters);
                        break;
                    case WorkspacePage.Settings:
                        DrawSettings();
                        break;
                }
            });
        });
        if (inline)
        {
            if (sideBySide)
            {
                ImGui.SameLine(0, 0);
                ImGui.InvisibleButton("###information.splitter", new(Theme.Space(8), Math.Max(1, ImGui.GetContentRegionAvail().Y)));
                if (ImGui.IsItemHovered() || ImGui.IsItemActive())
                    ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
                if (ImGui.IsItemActive())
                    inlineWidth = Math.Clamp(width - ImGui.GetIO().MouseDelta.X, Theme.Space(330), contentWidth - MinimumPageWidth - Theme.Space(8)) / Theme.Scale;
                ImGui.SameLine(0, 0);
            }
            if (compactInformation)
            {
                if (ImGui.Button(Label("window.openDetail", "information.compact.detach")))
                    Information!.OpenFloating();
                ImGui.SameLine();
                var name = state.ItemInformation.Item?.Name ?? "";
                var start = ImGui.GetCursorScreenPos();
                var end = start + new Vector2(Math.Max(1, ImGui.GetContentRegionAvail().X), ImGui.GetFrameHeight());
                var draw = ImGui.GetWindowDrawList();
                draw.PushClipRect(start, end, true);
                try
                {
                    draw.AddText(start + new Vector2(0, ImGui.GetStyle().FramePadding.Y), ImGui.GetColorU32(Theme.Muted), name);
                }
                finally { draw.PopClipRect(); }
                ImGui.Dummy(end - start);
                if (ImGui.IsItemHovered())
                    Theme.Tooltip(name);
            }
            else
                Child("Aetherfolio.InlineInformation", Vector2.Zero, true, () => Information!.DrawInline());
        }
    }
    private void Navigate(WorkspacePage page)
    {
        if (state.Page == page)
            return;
        if (!state.Navigate(page))
            return;
        ApplyPageNavigation();
    }

    private void ApplyPageNavigation()
    {
        var page = state.Page;
        state.SetItemBrowserActive(state.IsItemPage && IsOpen);
        if (!state.IsItemPage)
            ReleaseStorageViewCaches();
        state.SetInventoryOptimizationActive(page == WorkspacePage.InventoryOptimization && IsOpen);
        state.SetRecipeBrowserActive(page == WorkspacePage.Goals && IsOpen);
        state.SetAchievementsActive(page == WorkspacePage.Achievements && IsOpen);
        if (page != WorkspacePage.Goals)
            ReleaseGoalPageCaches();
        if (page != WorkspacePage.GatheringNotebook)
            ReleaseGatheringNotebookCaches();
        if (page != WorkspacePage.CraftingList)
            ReleaseCraftingListCaches();
        ReleaseManagementCaches(page);
        if (page != WorkspacePage.Retainers)
            ReleaseRetainerPageCaches();
        if (page != WorkspacePage.InventoryOptimization)
        {
            ReleaseOptimizationCaches();
            checklistProjection.Release();
        }
        PersistNavigation();
    }

    private void OpenRelatedRecipes(ItemFact item)
    {
        if (!state.SearchRecipesForItem(item.Id))
            return;
        IsOpen = true;
    }
    private void OpenRelatedAchievements(ItemFact item)
    {
        if (!state.SearchAchievementsForItem(item.Id))
            return;
        ResetAchievementUi();
        IsOpen = true;
    }
    private void DrawPageHeader()
    {
        if (navigationCollapsed)
        {
            if (Button("nav.expand", "navigation.expand"))
            {
                navigationCollapsed = false;
                PersistNavigation();
            }
            ActionFlow.Next("←");
        }
        DrawNavigationHistoryButton(false);
        ImGui.SameLine(0, Theme.Space(4));
        DrawNavigationHistoryButton(true);
        ImGui.SameLine(0, Theme.Space(10));
        using (navigationFont.Push())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(Theme.Accent, T(PageTitleKey(state.Page)));
        }
        ImGui.Spacing();
    }
    private void DrawPageRefreshActions()
    {
        var hasAction = state.Page is WorkspacePage.Goals or WorkspacePage.GatheringNotebook
            or WorkspacePage.Settings or WorkspacePage.Achievements;
        if (!hasAction)
            return;
        var height = ImGui.GetFrameHeight() + ImGui.GetStyle().WindowPadding.Y * 2
            + ImGui.GetStyle().ChildBorderSize * 2;
        BeginNoScrollChild("page.actions", new(0, height), true, () =>
        {
            switch (state.Page)
            {
                case WorkspacePage.Achievements:
                    if (Button("achievement.refresh", "page.refresh.achievements", true))
                    {
                        achievementFeedback = null;
                        selectedAchievement = null;
                        state.RefreshAchievements();
                    }
                    break;
                case WorkspacePage.Goals:
                    using (var actionStyle = Theme.Button(true))
                        if (Button(state.RecipeCatalogFailed ? "browse.retry" : "goals.recheck", "page.refresh.goals"))
                        {
                            state.RefreshRecipeProgress();
                            state.Trace.Event("ui.page.refresh", "scope=goals");
                        }
                    break;
                case WorkspacePage.GatheringNotebook:
                    using (var actionStyle = Theme.Button(true))
                        if (Button(state.GatheringNotebookNeedsRetry ? "browse.retry"
                                : state.GatheringNotebookProgressReady ? "gatheringNotebook.refresh" : "gatheringNotebook.read",
                                "page.refresh.gatheringNotebook"))
                        {
                            if (state.GatheringNotebookNeedsRetry)
                                state.RetryGatheringNotebookData();
                            else
                                state.RefreshGatheringNotebookProgress();
                        }
                    break;
                case WorkspacePage.Settings:
                    using (var actionStyle = Theme.Button(true))
                        if (Button("page.refresh.integrations", "page.refresh.integrations.button"))
                        {
                            state.RefreshIntegrations();
                            state.Trace.Event("ui.page.refresh", "scope=integrations");
                        }
                    break;
            }
        });
    }
    private void DrawOverview()
    {
        Section("ui.overview.character");
        if (state.Game.IsLoggedIn && state.Game.OwnerToken != 0)
        {
            Theme.Pill(T("ui.session.online"), Theme.Success);
            Theme.Wrapped(T("overview.character", new
            {
                name = state.Privacy.Character(state.Game.CharacterName, T("common.current")),
                job = JobFilterSelection.JobLabel(state.Text, state.Game.ClassJobId, state.Game.JobName),
                level = state.Game.Level
            }));
        }
        else
            Theme.Wrapped(T("overview.offline"), true);
        if (state.Game.InventoryReadAt is { } captured)
            Theme.Wrapped(T("inventory.timestamp", new
            {
                time = captured.ToLocalTime().ToString("HH:mm:ss", state.Text.Culture)
            }), true);
        Section("ui.overview.prepare");
        if (Button("overview.continue", "overview.goals", true))
            Navigate(WorkspacePage.Goals);
        InlineButton("overview.integrations", "overview.integrations", () => Navigate(WorkspacePage.Settings));
    }
    private void DrawGoals()
        => DrawGoalsPage();
    private void DrawPlan(MaterialPlan plan)
    {
        state.UseKnowledge();
        Section("goals.planTab", "plan.scope");
        if (plan.HasUnknownInventory)
            Callout("plan.estimate", Theme.Warning);
        var publicTags = state.Personal.TagDefinitions.Select(x => x.Name).ToArray();
        if (!publicTags.Contains(materialsTag))
            materialsTag = "";
        StringFilter("tags.filter", "plan.tags", publicTags, ref materialsTag);
        var wide = Wide;
        var materialRows = plan.Requirements
            .Where(x => MatchesTag(x.Item, materialsTag))
            .ToArray();
        var materialColumns = PlanMaterialTableColumns(wide);
        var visibleMaterialRows = LocalTableQuery.Apply(materialRows,
            materialColumns.Select(x => new LocalTableColumn<MaterialRequirement>(
                x.Key, x.FilterValue, x.Comparer)).ToArray(),
            planMaterialsTable.Filters, planMaterialsTable.Sorts);
        if (materialRows.Length == 0)
        {
            Theme.Wrapped(T("browse.localFilterEmpty"), true);
        }
        else if (ImGui.BeginTable("plan.materials", materialColumns.Count,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable
            | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate))
        {
            try
            {
                foreach (var column in materialColumns)
                    ImGui.TableSetupColumn(column.Header, column.Flags, column.Width, column.UserId);
                planMaterialsTable.DrawHeaders(materialColumns.ToDictionary(x => x.UserId, x => x.Key));
                LocalTableUi.DrawFilterRow(planMaterialsTable,
                    materialColumns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable)).ToArray());
                if (visibleMaterialRows.Count == 0)
                    LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
                foreach (var row in visibleMaterialRows)
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.PushID(row.Item.ToString());
                    try
                    {
                        var fact = state.Game.FindItem(row.Item.ItemId);
                        ImGui.TextUnformatted(fact?.Name ?? row.Item.ToString());
                        ImGui.SameLine();
                        using (var sourceButton = Theme.Button(false))
                            if (ImGui.SmallButton(T("plan.sourcesOpen") + "###plan.sources"))
                            {
                                if (fact is not null)
                                    OpenVendorLocations(fact, row.Item);
                            }
                        if (ImGui.IsItemHovered())
                            Theme.Tooltip(DescribeMaterialSources(row.Item));
                        if (!wide)
                            DrawPurchaseChoice(row);
                        ImGui.TableNextColumn();
                        DrawAlignedNumber(state.FormatCount(row.RequiredQuantity));
                        ImGui.TableNextColumn();
                        DrawAlignedNumber(state.FormatCount(row.AvailableQuantity));
                        ImGui.TableNextColumn();
                        using (var numberStyle = new StyleScope().Color(ImGuiCol.Text, row.MissingQuantity > 0 ? Theme.Warning : Theme.Text))
                            DrawAlignedNumber(state.FormatCount(row.MissingQuantity));
                        if (wide)
                        {
                            ImGui.TableNextColumn();
                            DrawPurchaseChoice(row);
                        }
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
        ImGui.Spacing();
        Theme.Wrapped(T("plan.source"), true);
        if (Button("common.copy", "plan.copy", true))
        {
            ImGui.SetClipboardText(state.ExportPlan());
            state.NoticeKey = "common.exported";
            state.Trace.Event("ui.plan.copy", $"rows={plan.Procurement.Count}");
        }
    }

    private IReadOnlyList<PlanMaterialTableColumn> PlanMaterialTableColumns(bool wide)
    {
        var columns = new List<PlanMaterialTableColumn>
        {
            new("item", 1, T("ui.table.item"), ImGuiTableColumnFlags.WidthStretch, 2, true,
                x => state.Game.FindItem(x.Item.ItemId)?.Name ?? x.Item.ToString(),
                (a, b) => StringComparer.OrdinalIgnoreCase.Compare(
                    state.Game.FindItem(a.Item.ItemId)?.Name ?? "", state.Game.FindItem(b.Item.ItemId)?.Name ?? "")),
            new("required", 2, T("ui.table.required"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(82), true,
                x => x.RequiredQuantity.ToString(state.Text.Culture),
                (a, b) => a.RequiredQuantity.CompareTo(b.RequiredQuantity)),
            new("available", 3, T("ui.table.available"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(82), true,
                x => x.AvailableQuantity?.ToString(state.Text.Culture) ?? "",
                (a, b) => Nullable.Compare(a.AvailableQuantity, b.AvailableQuantity)),
            new("missing", 4, T("ui.table.missing"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(82), true,
                x => x.MissingQuantity?.ToString(state.Text.Culture) ?? "",
                (a, b) => Nullable.Compare(a.MissingQuantity, b.MissingQuantity))
        };
        if (wide)
            columns.Add(new("purchase", 5, T("ui.table.purchase"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(94), false,
                x => x.IsCraftable ? T("common.yes") : T("common.no"), (_, _) => 0));
        return columns;
    }

    private sealed record PlanMaterialTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Width,
        bool Filterable, Func<MaterialRequirement, string?> FilterValue,
        Comparison<MaterialRequirement> Comparer);
    private string DescribeMaterialSources(ItemKey item)
    {
        var knowledge = state.Knowledge;
        if (knowledge is null)
            return T(state.KnowledgeFailed ? "plan.sourcesUnavailable" : "plan.sourcesLoading");

        var sources = MaterialSourceResolver.Resolve(item, knowledge);
        var vendor = SourceCount(sources.VendorDataAvailable, sources.VendorOffers.Count);
        var recipes = sources.RecipeSources.Count.ToString(state.Text.Culture);
        var gathering = SourceCount(sources.GatheringDataAvailable, sources.GatheringSources.Count);
        var fishing = SourceCount(sources.FishingDataAvailable, sources.FishingSources.Count);
        var ventures = SourceCount(sources.VentureDataAvailable, sources.VentureSources.Count);
        var collectables = SourceCount(sources.CollectableDataAvailable, sources.CollectableSources.Count);
        var summary = T("plan.sourcesSummary", new
        {
            vendors = vendor,
            recipes,
            gathering,
            fishing,
            ventures,
            collectables
        });
        var sourceSummary = MaterialSourceResolver.Summarize(sources);
        var kinds = new List<string>(6);
        AddKind(MaterialSourceKind.Vendor, "plan.sources.kind.vendor");
        AddKind(MaterialSourceKind.Recipe, "plan.sources.kind.recipe");
        AddKind(MaterialSourceKind.Gathering, "plan.sources.kind.gathering");
        AddKind(MaterialSourceKind.Fishing, "plan.sources.kind.fishing");
        AddKind(MaterialSourceKind.Venture, "plan.sources.kind.venture");
        AddKind(MaterialSourceKind.Collectable, "plan.sources.kind.collectable");
        if (kinds.Count > 0)
            summary += " · " + T("plan.sourcesKinds", new
            {
                kinds = string.Join(" / ", kinds)
            });
        if (sourceSummary.HasUnavailableSource)
        {
            var unavailable = SourceKindLabels(sourceSummary.Unavailable);
            summary += " · " + T("plan.sourcesUnavailableKinds", new
            {
                kinds = unavailable
            });
        }
        if (sourceSummary.HasOtherQualitySource)
            summary += " · " + T("plan.sourcesOtherQuality", new
            {
                count = sources.OtherQualityVendorOffers.Count + sources.OtherQualityRecipeSources.Count
            });
        if (sourceSummary.HasNoRecord)
            summary += " · " + T("plan.sourcesNoRecord");
        return summary;

        string SourceCount(bool available, int count) => available
            ? count.ToString(state.Text.Culture)
            : count == 0 ? "?" : T("plan.sourcesPartial", new
            {
                count
            });

        void AddKind(MaterialSourceKind kind, string key)
        {
            if (sourceSummary.Known.HasFlag(kind))
                kinds.Add(T(key));
        }

        string SourceKindLabels(MaterialSourceKind value)
        {
            var labels = new List<string>(6);
            if (value.HasFlag(MaterialSourceKind.Vendor))
                labels.Add(T("plan.sources.kind.vendor"));
            if (value.HasFlag(MaterialSourceKind.Recipe))
                labels.Add(T("plan.sources.kind.recipe"));
            if (value.HasFlag(MaterialSourceKind.Gathering))
                labels.Add(T("plan.sources.kind.gathering"));
            if (value.HasFlag(MaterialSourceKind.Fishing))
                labels.Add(T("plan.sources.kind.fishing"));
            if (value.HasFlag(MaterialSourceKind.Venture))
                labels.Add(T("plan.sources.kind.venture"));
            if (value.HasFlag(MaterialSourceKind.Collectable))
                labels.Add(T("plan.sources.kind.collectable"));
            return string.Join(" / ", labels);
        }
    }
    private bool MatchesTag(ItemKey item, string tag) => tag.Length == 0 || state.Personal.Items.Any(x => x.Item == item && x.Tags.Contains(tag, StringComparer.OrdinalIgnoreCase));
    private void DrawPurchaseChoice(MaterialRequirement row)
    {
        if (!row.IsCraftable || state.SelectedRecipes.Any(id => state.Game.Recipes.Any(x => x.Id == id && x.Definition.Output == row.Item)))
            return;
        var buy = state.DirectPurchase.Contains(row.Item);
        if (!ImGui.Checkbox(Label("ui.plan.buy", "purchase"), ref buy))
            return;
        state.SetDirectPurchase(row.Item, buy);
    }
    private void DrawSettings()
    {
        Section("settings.local");
        Theme.Pill(T(state.CanSave ? "ui.settings.writable" : "ui.settings.readOnly"), state.CanSave ? Theme.Success : Theme.Warning);
        PrivacyControls.Draw(state, "settings.privacy");
        if (navigationPreference.ErrorKey is { } navigationError)
            Theme.Wrapped(T(navigationError), color: Theme.Warning);
        var showLauncher = state.ShowFloatingLauncher.Value;
        if (ImGui.Checkbox(Label("settings.floatingLauncher", "settings.floatingLauncher"), ref showLauncher))
            state.ShowFloatingLauncher.Set(showLauncher);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("settings.floatingLauncherHint"));
        if (state.ShowFloatingLauncher.ErrorKey is { } launcherError)
            Theme.Wrapped(T(launcherError), color: Theme.Warning);
        if (showLauncher)
        {
            ActionFlow.Next(T("launcher.reset"));
            if (ImGui.Button(Label("launcher.reset", "settings.launcher.reset")))
                state.ResetFloatingLauncherPosition();
        }
        var copyName = state.CopyItemNameOnDoubleClick.Value;
        if (ImGui.Checkbox(Label("settings.copyItemName", "settings.copyItemName"), ref copyName))
            state.CopyItemNameOnDoubleClick.Set(copyName);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("settings.copyItemNameHint"));
        if (state.CopyItemNameOnDoubleClick.ErrorKey is { } copyError)
            Theme.Wrapped(T(copyError), color: Theme.Warning);
        var contextMenu = state.ItemContextMenuActions.Value;
        if (ImGui.Checkbox(Label("settings.itemContextMenu", "settings.itemContextMenu"), ref contextMenu))
            state.ItemContextMenuActions.Set(contextMenu);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("settings.itemContextMenuHint"));
        if (state.ItemContextMenuActions.ErrorKey is { } contextMenuError)
            Theme.Wrapped(T(contextMenuError), color: Theme.Warning);
        var showLocations = state.ShowItemLocationTooltip.Value;
        if (ImGui.Checkbox(Label("settings.itemLocationTooltip", "settings.itemLocationTooltip"), ref showLocations))
            state.ShowItemLocationTooltip.Set(showLocations);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("settings.itemLocationTooltipHint"));
        if (state.ShowItemLocationTooltip.ErrorKey is { } locationError)
            Theme.Wrapped(T(locationError), color: Theme.Warning);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(T("settings.itemLocationTooltipMaxResults"));
        ActionFlow.Next("", NumberInput.Width(ItemTooltipLimits.MaximumLocationRows));
        var locationLimit = state.ItemLocationTooltipMaxResults.Value;
        if (NumberInput.DrawInt("###settings.itemLocationTooltipMaxResults", ref locationLimit, 1, ItemTooltipLimits.MaximumLocationRows))
            state.ItemLocationTooltipMaxResults.Set(locationLimit);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("settings.itemLocationTooltipMaxResultsHint"));
        if (state.ItemLocationTooltipMaxResults.ErrorKey is { } limitError)
            Theme.Wrapped(T(limitError), color: Theme.Warning);
        var showIngredientPatch = state.ShowIngredientPatchTooltip.Value;
        var showFirstCraft = state.ShowFirstCraftTooltip.Value;
        if (ImGui.Checkbox(Label("settings.firstCraftTooltip", "settings.firstCraftTooltip"), ref showFirstCraft))
            state.ShowFirstCraftTooltip.Set(showFirstCraft);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("settings.firstCraftTooltipHint"));
        if (state.ShowFirstCraftTooltip.ErrorKey is { } firstCraftError)
            Theme.Wrapped(T(firstCraftError), color: Theme.Warning);
        if (ImGui.Checkbox(Label("settings.ingredientPatchTooltip", "settings.ingredientPatchTooltip"), ref showIngredientPatch))
            state.ShowIngredientPatchTooltip.Set(showIngredientPatch);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("settings.ingredientPatchTooltipHint"));
        if (state.ShowIngredientPatchTooltip.ErrorKey is { } patchError)
            Theme.Wrapped(T(patchError), color: Theme.Warning);
        if (showIngredientPatch)
        {
            var patchPending = state.IngredientPatchIndexRefreshPending;
            var patchBusy = state.IngredientPatchIndexBusy;
            ImGui.BeginDisabled(patchPending);
            try
            {
                if (Button("settings.ingredientPatchRefresh", "settings.ingredientPatchRefresh"))
                    state.RequestIngredientPatchIndexRefresh();
            }
            finally
            {
                ImGui.EndDisabled();
            }
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                Theme.Tooltip(T("settings.ingredientPatchRefreshHint"));
            var patchStatus = state.IngredientPatchIndexFailed ? "settings.ingredientPatchFailed"
                : patchPending || !patchBusy && !state.IngredientPatchIndexReady ? "settings.ingredientPatchPending"
                : patchBusy ? "settings.ingredientPatchRefreshing" : "settings.ingredientPatchReady";
            Theme.Wrapped(T(patchStatus), color: state.IngredientPatchIndexFailed ? Theme.Warning : null);
        }
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(T("settings.locale"));
        ImGui.SameLine();
        var locale = state.Text.Locale;
        var localeLabel = LocaleLabel(locale);
        if (ImGui.BeginCombo("###settings.locale", localeLabel))
        {
            try
            {
                foreach (var available in state.Text.AvailableLocales)
                {
                    var selected = string.Equals(available, locale, StringComparison.OrdinalIgnoreCase);
                    if (ImGui.Selectable(LocaleLabel(available), selected) && !selected)
                        state.SetLocale(available);
                    if (selected)
                        ImGui.SetItemDefaultFocus();
                }
            }
            finally
            {
                ImGui.EndCombo();
            }
        }
        Theme.HelpMarker(T("storage.scopeIsolation"));
        if (state.HasUnassignedLegacy)
            Theme.Wrapped(T("storage.legacyUnassigned"), color: Theme.Warning);
        if (!state.CanSave)
            Callout("settings.readOnly", Theme.Warning);
        if (state.Recovered)
            Callout("settings.recovery", Theme.Warning);
        if (state.PolicyDirty)
        {
            Theme.Wrapped(T("browse.resolveDraftFirst"), color: Theme.Warning);
            if (Button("common.save", "settings.savePolicyDraft"))
                state.SavePolicy();
            ActionFlow.Next(T("browse.discardDraft"));
            if (Button("browse.discardDraft", "settings.discardPolicyDraft"))
                state.LoadPolicy();
        }
        DrawShortcutSettings();
        DrawInventoryExport();
        DrawCacheMaintenance();
        Section("settings.integration", "settings.optional");
        if (state.Integrations.CheckedAt is { } checkTime)
            Theme.Wrapped(T("integration.checked", new
            {
                time = checkTime.ToLocalTime().ToString("G", state.Text.Culture)
            }), true);
        var integrationRows = state.Integrations.Statuses;
        var integrationColumns = IntegrationTableColumns();
        if (integrationRows.Count == 0)
        {
            integrationProjection.Release();
            Theme.Wrapped(T("browse.localFilterEmpty"), true);
        }
        else if (ImGui.BeginTable("settings.integrations", integrationColumns.Count,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.Resizable
            | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate))
        {
            try
            {
                foreach (var column in integrationColumns)
                    ImGui.TableSetupColumn(column.Header, column.Flags, column.Width, column.UserId);
                integrationTable.DrawHeaders(integrationColumns.ToDictionary(x => x.UserId, x => x.Key));
                LocalTableUi.DrawFilterRow(integrationTable,
                    integrationColumns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable)).ToArray());
                var visibleIntegrationRows = integrationProjection.Get(integrationRows, integrationTable,
                    () => integrationColumns.Select(x => new LocalTableColumn<Aetherfolio.Integrations.OptionalPluginStatus>(
                        x.Key, x.FilterValue, x.Comparer)).ToArray(),
                    context: state.Text.Locale);
                if (visibleIntegrationRows.Count == 0)
                    LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
                foreach (var status in visibleIntegrationRows)
                {
                    ImGui.PushID(status.Name);
                    try
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(status.Name);
                        ImGui.TableNextColumn();
                        Theme.Wrapped(IntegrationLabel(status));
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(status.Version ?? T("common.unknown"));
                        ImGui.TableNextColumn();
                        Theme.Wrapped(T(status.PurposeKey));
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
        Section("settings.diagnostics");
        if (ImGui.CollapsingHeader(Label("ui.settings.showDiagnostics", "settings.diagnostics")))
            DrawDiagnostics();

        Section("settings.about");
        if (SettingsAbout.Draw(state.Text, aboutLogo) is { } link)
            state.OpenProjectLink(link);
    }

    private void DrawDiagnostics()
    {
        if (!state.Game.IsNativeCompatible)
            Callout("settings.nativeCompatibility", Theme.Warning);
        Theme.Wrapped(T("settings.version"), true);
        if (state.DiagnosticCode is { } code)
            ImGui.TextUnformatted(code);
        if (state.Game.LastError is { } error)
            ImGui.TextUnformatted(error);
        if (Button("settings.diagnosticCopy", "diagnostic.copy"))
        {
            ImGui.SetClipboardText(state.ExportDiagnostics());
            state.Trace.Event("ui.diagnostics.copy");
        }
        ImGui.Spacing();
        Theme.Wrapped(T("integration.mock"), true);
        var choices = MockStates.Select(x => T(IntegrationKey(x))).ToArray();
        if (ImGui.Combo(Label("integration.mockState", "mock.state"), ref mockState, choices, choices.Length))
        {
            mock.State = MockStates[mockState];
            _ = mockGateway.CheckAsync();
            state.Trace.Event("ui.integration.mockState", $"state={mock.State}");
        }
        Theme.Pill(T(IntegrationKey(mockGateway.Status.State)), IntegrationColor(mockGateway.Status.State));
    }

    private string IntegrationLabel(Aetherfolio.Integrations.OptionalPluginStatus status)
    {
        var label = T(IntegrationKey(status.State));
        if (status.State is IntegrationState.NotInstalled or IntegrationState.DisabledOrUnavailable)
            return label;
        var activity = status.Busy switch
        {
            true => "integration.busy",
            false => "integration.idle",
            _ => "integration.unknown"
        };
        return $"{label} · {T(activity)}";
    }

    private IReadOnlyList<IntegrationTableColumn> IntegrationTableColumns() =>
    [
        new("plugin", 1, T("settings.plugin"), ImGuiTableColumnFlags.WidthStretch, 1.3f, true,
            x => x.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name)),
        new("state", 2, T("ui.table.state"), ImGuiTableColumnFlags.WidthStretch, 1.8f, true,
            IntegrationLabel, (a, b) => (a.State, a.Busy).CompareTo((b.State, b.Busy))),
        new("version", 3, T("settings.pluginVersion"), ImGuiTableColumnFlags.WidthStretch, 1, true,
            x => x.Version ?? T("common.unknown"),
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Version ?? "", b.Version ?? "")),
        new("purpose", 4, T("settings.pluginPurpose"), ImGuiTableColumnFlags.WidthStretch, 3, true,
            x => T(x.PurposeKey),
            (a, b) => StringComparer.Ordinal.Compare(a.PurposeKey, b.PurposeKey))
    ];

    private sealed record IntegrationTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Width,
        bool Filterable, Func<Aetherfolio.Integrations.OptionalPluginStatus, string?> FilterValue,
        Comparison<Aetherfolio.Integrations.OptionalPluginStatus> Comparer);
    private void SelectItem(ItemFact item)
    {
        state.SelectItem(item);
        state.Trace.Event("ui.item.select", $"itemId={item.Id}");
    }
    private void InventoryPill() => Theme.Pill(T("ui.inventoryQuality." + state.Game.Snapshot.Quality.ToString().ToLowerInvariant()), InventoryColor());
    private Vector4 InventoryColor() => state.Game.Snapshot.Quality switch { DataQuality.Fresh => Theme.Success, DataQuality.Stale => Theme.Warning, _ => Theme.Muted };
    private static Vector4 IntegrationColor(IntegrationState value) => value switch
    {
        IntegrationState.Ready => Theme.Success,
        IntegrationState.Incompatible => Theme.Warning,
        IntegrationState.Error => Theme.Error,
        _ => Theme.Muted
    };
    private string ContainerName(GameInventoryType container) => container == GameInventoryType.Crystals ? T("inventory.crystals") : T("inventory.bag", new { page = (int)container + 1 });
    private void FieldLabel(string key)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted(T(key));
    }
    private string LocaleLabel(string locale) => locale switch
    {
        "zh-CN" => T("settings.locale.zhCN"),
        "en-US" => T("settings.locale.enUS"),
        _ => locale
    };
    private void Section(string title, string? hint = null)
    {
        ImGui.Dummy(new(0, Theme.Space(12)));
        ImGui.TextUnformatted(T(title));
        if (hint is not null)
        {
            ActionFlow.Next("(?)");
            Theme.HelpMarker(T(hint));
        }
        ImGui.Spacing();
    }
    private void Callout(string key, Vector4 color)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        try
        {
            ImGui.PushTextWrapPos(0);
            try
            {
                ImGui.TextUnformatted(T(key));
            }
            finally
            {
                ImGui.PopTextWrapPos();
            }
        }
        finally
        {
            ImGui.PopStyleColor();
        }
    }
    private bool Button(string key, string id, bool primary = false)
    {
        using var style = Theme.Button(primary);
        return ImGui.Button(Label(key, id));
    }
    private void InlineButton(string key, string id, Action action)
    {
        var needed = ImGui.CalcTextSize(T(key)).X + Theme.Space(35);
        var rightEdge = ImGui.GetWindowPos().X + ImGui.GetWindowContentRegionMax().X;
        if (rightEdge - ImGui.GetItemRectMax().X > needed + Theme.Space(10))
            ImGui.SameLine();
        if (Button(key, id))
            action();
    }
    private static void Child(string id, Vector2 size, bool border, Action draw)
    {
        var visible = ImGui.BeginChild(id, size, border);
        try
        {
            if (visible)
                draw();
        }
        finally
        {
            ImGui.EndChild();
        }
    }
    private static void BeginNoScrollChild(string id, Vector2 size, bool border, Action draw)
    {
        var visible = ImGui.BeginChild(id, size, border, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        try
        {
            if (visible)
                draw();
        }
        finally
        {
            ImGui.EndChild();
        }
    }
    public void Dispose()
    {
        aboutLogo = null;
        ExceptionBoundary.Run("ui.main.navigation.save", PersistNavigation, Report);
        ExceptionBoundary.Run("ui.main.release", ReleasePageCaches, Report);
        ExceptionBoundary.Run("ui.main.font.dispose", navigationFont.Dispose, Report);
    }
}
