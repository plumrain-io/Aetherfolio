using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private const float DefaultNavigationWidth = MainWindowNavigationState.DefaultWidth;
    private const float NavigationTextOffset = 28;
    private bool navigationCollapsed;
    private float navigationWidth = DefaultNavigationWidth;
    private bool navigationWidthCustomized;
    private bool navigationResizing;
    private bool revealNavigationSelection;
    private WorkspacePage? observedNavigationPage;
    private readonly ItemTypePicker recipeOutputTypes = new();

    private void DrawSidebar()
    {
        var pageChanged = observedNavigationPage != state.Page;
        revealNavigationSelection = pageChanged;
        observedNavigationPage = state.Page;
        if (pageChanged)
            PersistNavigation();
        var available = ImGui.GetContentRegionAvail();
        var dividerWidth = Theme.Space(8);
        var minWidth = MeasureNavigationWidth();
        var minimumBody = MinimumPageWidth;
        if (Information?.IsInline == true && state.ItemInformation.IsOpen)
            minimumBody += Theme.Space(338);
        var preferredWidth = navigationWidthCustomized ? Theme.Space(navigationWidth) : minWidth;
        var width = WorkspaceLayout.NavigationWidth(available.X, preferredWidth, minimumBody, Theme.Scale, minWidth);
        var maxWidth = Math.Max(minWidth, Math.Min(Theme.Space(420), available.X - dividerWidth - minimumBody));
        // 持久化无缩放期望宽度；缩窗与收起只钳制显示值，不覆盖用户拖出的宽度。
        using var surface = new StyleScope().Color(ImGuiCol.ChildBg, Theme.Inset);
        Child("navigation.sidebar", new(width, 0), true, () =>
        {
            if (!navigationFontFailureReported && navigationFont.LoadException is { } error)
            {
                navigationFontFailureReported = true;
                Report("ui.navigation.font", error);
            }
            // 尚未就绪/构建失败时Push保留当前宿主字体，不阻塞绘制；退出或异常时自动弹栈。
            using var font = navigationFont.Push();
            using var spacing = StyleScope.Create(scope => scope.Var(ImGuiStyleVar.ItemSpacing, new Vector2(Theme.Space(8), Theme.Space(3))));
            DrawSidebarContents();
        });
        ImGui.SameLine(0, 0);
        var dividerSize = new Vector2(dividerWidth, Math.Max(1, available.Y));
        var start = ImGui.GetCursorScreenPos();
        ImGui.InvisibleButton("###navigation.resize", dividerSize);
        var hovered = ImGui.IsItemHovered();
        var active = ImGui.IsItemActive();
        if (hovered || active)
            ImGui.SetMouseCursor(ImGuiMouseCursor.ResizeEw);
        if (hovered && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            navigationWidthCustomized = false;
            navigationWidth = DefaultNavigationWidth;
            PersistNavigation();
        }
        else if (active && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 0))
        {
            navigationWidthCustomized = true;
            navigationWidth = Math.Clamp(width + ImGui.GetIO().MouseDelta.X, minWidth, maxWidth) / Theme.Scale;
        }
        if (navigationResizing && !active)
            PersistNavigation();
        navigationResizing = active;
        var lineX = start.X + dividerWidth / 2;
        ImGui.GetWindowDrawList().AddLine(new(lineX, start.Y), new(lineX, start.Y + dividerSize.Y),
            ImGui.GetColorU32(hovered || active ? Theme.Accent : Theme.Border), Theme.Space(hovered || active ? 2 : 1));
        if (hovered && !active)
            Theme.Tooltip(T("nav.resize"));
    }
    private float MeasureNavigationWidth()
    {
        var minimum = Theme.Space(128);
        var style = ImGui.GetStyle();
        using var font = navigationFont.Push();
        var content = Enum.GetValues<WorkspacePage>().Max(page => ImGui.CalcTextSize(T(PageTitleKey(page))).X)
            + Theme.Space(NavigationTextOffset + 4);
        content = Math.Max(content, ImGui.CalcTextSize(T("nav.title")).X + Theme.Space(8) + ImGui.GetFrameHeight());
        content = Math.Max(content, Math.Max(ImGui.CalcTextSize(T("nav.items")).X, ImGui.CalcTextSize(T("nav.production")).X));
        content = Math.Max(content, Math.Max(ImGui.CalcTextSize(T("nav.misc")).X, ImGui.CalcTextSize(T("nav.management")).X));
        // 为短窗口滚动条预留宽度，出现滚动条时名称仍完整可见且导航不会来回变宽。
        return Math.Max(minimum, MathF.Ceiling(content + style.WindowPadding.X * 2 + style.ScrollbarSize + style.ChildBorderSize * 2));
    }
    private void DrawSidebarContents()
    {
        var headerStart = ImGui.GetCursorPos();
        var headerWidth = ImGui.GetContentRegionAvail().X;
        var buttonSize = ImGui.GetFrameHeight();
        ImGui.AlignTextToFramePadding();
        ImGui.TextColored(Theme.Muted, T("nav.title"));
        ImGui.SameLine(headerStart.X + Math.Max(buttonSize, headerWidth - buttonSize));
        var collapse = false;
        ImGui.PushFont(UiBuilder.IconFont);
        try
        {
            collapse = ImGui.Button(FontAwesomeIcon.ChevronLeft.ToIconString() + "###navigation.collapse", new(buttonSize));
        }
        finally { ImGui.PopFont(); }
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("nav.collapse"));
        if (collapse)
        {
            navigationCollapsed = !navigationCollapsed;
            PersistNavigation();
        }
        if (navigationCollapsed)
            return;
        NavLeaf("nav.overview", "overview", state.Page == WorkspacePage.Overview, () => Navigate(WorkspacePage.Overview));
        NavGroup("nav.items", () =>
        {
            foreach (var scope in Enum.GetValues<ItemBrowseScope>())
            {
                var key = scope switch
                {
                    ItemBrowseScope.Inventory => "browse.scope.inventory",
                    ItemBrowseScope.Catalog => "browse.scope.catalog",
                    _ => "browse.scope.personal"
                };
                var page = WorkspaceNavigation.PageForItems(scope);
                NavLeaf(key, "items." + scope, state.Page == page, () => Navigate(page));
            }
            NavLeaf("optimization.title", "optimization", state.Page == WorkspacePage.InventoryOptimization, () => Navigate(WorkspacePage.InventoryOptimization));
        });
        NavGroup("nav.production", () =>
        {
            NavLeaf("nav.goals", "goals", state.Page == WorkspacePage.Goals, () => Navigate(WorkspacePage.Goals));
            NavLeaf("craftingList.title", "craftingList", state.Page == WorkspacePage.CraftingList, () => Navigate(WorkspacePage.CraftingList));
            NavLeaf("nav.retainers", "retainers", state.Page == WorkspacePage.Retainers, () => Navigate(WorkspacePage.Retainers));
            NavLeaf("gatheringNotebook.title", "gatheringNotebook", state.Page == WorkspacePage.GatheringNotebook, () => Navigate(WorkspacePage.GatheringNotebook));
        });
        NavGroup("nav.misc", () =>
        {
            NavLeaf("achievement.title", "achievements", state.Page == WorkspacePage.Achievements, () => Navigate(WorkspacePage.Achievements));
        });
        NavGroup("nav.management", () =>
        {
            NavLeaf("tags.title", "tags", state.Page == WorkspacePage.Tags, () => Navigate(WorkspacePage.Tags));
            NavLeaf("filters.title", "filters", state.Page == WorkspacePage.Filters, () => Navigate(WorkspacePage.Filters));
            NavLeaf("nav.settings", "settings", state.Page == WorkspacePage.Settings, () => Navigate(WorkspacePage.Settings));
        });


    }
    private void PersistNavigation()
    {
        navigationPreference.Set(state.Page, navigationCollapsed, navigationWidth, state.NavigationHistory, navigationWidthCustomized);
        state.FlushItemViewState();
        state.FlushNotebookViewState();
        state.FlushOptimizationTags();
    }

    private static string PageTitleKey(WorkspacePage page) => page switch
    {
        WorkspacePage.Inventory => "browse.scope.inventory",
        WorkspacePage.Catalog => "browse.scope.catalog",
        WorkspacePage.Personal => "browse.scope.personal",
        WorkspacePage.InventoryOptimization => "optimization.title",
        WorkspacePage.Goals => "nav.goals",
        WorkspacePage.GatheringNotebook => "gatheringNotebook.title",
        WorkspacePage.Achievements => "achievement.title",
        WorkspacePage.Retainers => "nav.retainers",
        WorkspacePage.CraftingList => "craftingList.title",
        WorkspacePage.Tags => "tags.title",
        WorkspacePage.Filters => "filters.title",
        WorkspacePage.Settings => "nav.settings",
        _ => "nav.overview"
    };

    private void DrawNavigationHistoryButton(bool forward)
    {
        var target = forward ? state.NavigationHistory.Next : state.NavigationHistory.Previous;
        var clicked = false;
        ImGui.BeginDisabled(target is null);
        try
        {
            using var style = Theme.Button(false);
            ImGui.PushFont(UiBuilder.IconFont);
            try
            {
                var icon = forward ? FontAwesomeIcon.ArrowRight : FontAwesomeIcon.ArrowLeft;
                clicked = ImGui.Button(icon.ToIconString() + "###navigation.history." + (forward ? "next" : "previous"),
                    new(ImGui.GetFrameHeight()));
            }
            finally
            {
                ImGui.PopFont();
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) || ImGui.IsItemFocused())
            Theme.Tooltip(target is { } page
                ? T(forward ? "nav.forwardTo" : "nav.backTo", new
                {
                    page = T(PageTitleKey(page))
                })
                : T(forward ? "nav.noForwardHistory" : "nav.noBackHistory"), allowFocused: true);
        if (clicked && state.MoveNavigationHistory(forward))
            ApplyPageNavigation();
    }
    private void NavGroup(string key, Action draw)
    {
        ImGui.Spacing();
        ImGui.TextColored(Theme.Muted, T(key));
        draw();
    }
    private void NavLeaf(string key, string id, bool selected, Action action)
    {
        var position = ImGui.GetCursorScreenPos();
        var width = ImGui.GetContentRegionAvail().X;
        var height = ImGui.GetFrameHeight();
        var clicked = ImGui.Selectable("###navigation." + id, selected, ImGuiSelectableFlags.None, new(0, height));
        var hovered = ImGui.IsItemHovered();
        var focused = ImGui.IsItemFocused();
        if (selected && revealNavigationSelection && !ImGui.IsItemVisible())
            ImGui.SetScrollHereY(.5f);
        clicked |= focused && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.Space, false));
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(position, position + new Vector2(width, height), true);
        try
        {
            ImGui.PushFont(UiBuilder.IconFont);
            try
            {
                draw.AddText(position + new Vector2(Theme.Space(6), (height - ImGui.GetTextLineHeight()) / 2),
                    ImGui.GetColorU32(selected ? Theme.Accent : Theme.Muted), NavigationIcon(id).ToIconString());
            }
            finally
            {
                ImGui.PopFont();
            }
            draw.AddText(position + new Vector2(Theme.Space(NavigationTextOffset), (height - ImGui.GetTextLineHeight()) / 2), ImGui.GetColorU32(Theme.Text), T(key));
        }
        finally { draw.PopClipRect(); }
        if ((hovered || focused) && ImGui.CalcTextSize(T(key)).X > width - Theme.Space(NavigationTextOffset + 4))
            Theme.Tooltip(T(key), allowFocused: true);
        if (clicked)
            action();
    }
    private static FontAwesomeIcon NavigationIcon(string id) => id switch
    {
        "overview" => FontAwesomeIcon.Home,
        "items.Inventory" => FontAwesomeIcon.Boxes,
        "items.Catalog" => FontAwesomeIcon.Book,
        "items.Personal" => FontAwesomeIcon.Bookmark,
        "optimization" => FontAwesomeIcon.SortAmountDown,
        "goals" => FontAwesomeIcon.Hammer,
        "craftingList" => FontAwesomeIcon.Tasks,
        "retainers" => FontAwesomeIcon.User,
        "gatheringNotebook" => FontAwesomeIcon.Leaf,
        "achievements" => FontAwesomeIcon.Trophy,
        "tags" => FontAwesomeIcon.Tags,
        "filters" => FontAwesomeIcon.Filter,
        _ => FontAwesomeIcon.Cog
    };
    private void DrawCategoryNavigation()
    {
        var selection = new ItemTypeFilter(state.BrowseCategoryGroup, state.BrowseCategory, state.SearchOptions.Equippable);
        if (itemTypes.DrawCompact("item.types", T("category.type"), state.NativeItemCategories, ref selection, key => T(key)))
            state.SelectItemCategory(selection.Group, selection.Category, selection.Equippable);
    }
    private void DrawPersonalManagement(Action draw)
    {
        if (state.PolicyDirty)
        {
            Theme.Wrapped(T("browse.resolveDraftFirst"), color: Theme.Warning);
            if (Button("common.save", "management.savePolicyDraft"))
                state.SavePolicy();
            ActionFlow.Next(T("browse.discardDraft"));
            if (Button("browse.discardDraft", "management.discardPolicyDraft"))
                state.LoadPolicy();
        }
        draw();
    }
}
