using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Aetherfolio;

public sealed class Plugin : IDalamudPlugin
{
    private readonly IDalamudPluginInterface pluginInterface;
    private readonly IChatGui chat;
    private Workspace? workspace;
    private MainWindow? mainWindow;
    private ItemSearchWindow? itemSearchWindow;
    private OwnedItemSearchWindow? ownedSearchWindow;
    private ItemWindowCoordinator? itemWindows;
    private FloatingLauncherWindow? floatingLauncher;
    private RelatedRecipeWindow? relatedRecipes;
    private Integrations.ItemInformationMenu? itemMenu;
    private NativeItemTooltipHook? nativeItemTooltipHook;
    private readonly DiagnosticTrace trace;
    private readonly ActionFeedback actionFeedback;
    private readonly WindowSystem windows = new("Aetherfolio");
    private readonly CommandParser parser = new();
    private ShortcutCommands? shortcuts;
    private bool disposed;
    private bool itemViewsActive;
    private readonly ExceptionCircuitBreaker drawing = new();

    public Plugin(IDalamudPluginInterface pluginInterface, ICommandManager commands, IDataManager data, IPlayerState player,
        IClientState client, IGameInventory inventory, IUnlockState unlocks, IFramework framework, IChatGui chat, IPluginLog log, ITextureProvider textures, IGameGui gameGui, IGameInteropProvider interop, IContextMenu contextMenu, ICondition conditions,
        INotificationManager notifications)
    {
        this.pluginInterface = pluginInterface;
        this.chat = chat;
        trace = new(log);
        actionFeedback = new(notifications);
        using var operation = trace.Start("plugin.initialize", "version=0.1.2 api=15");
        try
        {
            workspace = new(pluginInterface, data, player, client, inventory, unlocks, framework, trace, gameGui, interop, chat, conditions);
            var preferences = new PluginPreferencesState(() => pluginInterface.GetPluginConfig() switch
            {
                null => null,
                ShortcutConfiguration config => config,
                _ => throw new InvalidDataException("Unsupported plugin configuration."),
            }, config => pluginInterface.SavePluginConfig(config.ToConfiguration<ShortcutConfiguration>()), Report);
            workspace.Privacy = preferences.Privacy;
            workspace.CatalogOwnedOnly = preferences.CatalogOwnedOnly;
            workspace.CopyItemNameOnDoubleClick = preferences.CopyItemNameOnDoubleClick;
            workspace.ItemContextMenuActions = preferences.ItemContextMenuActions;
            workspace.ShowItemLocationTooltip = preferences.ShowItemLocationTooltip;
            workspace.ItemLocationTooltipMaxResults = preferences.ItemLocationTooltipMaxResults;
            workspace.ShowIngredientPatchTooltip = preferences.ShowIngredientPatchTooltip;
            workspace.ShowFirstCraftTooltip = preferences.ShowFirstCraftTooltip;
            workspace.ShowFloatingLauncher = preferences.ShowFloatingLauncher;
            if (workspace.Game.IsNativeTooltipCompatible)
            {
                nativeItemTooltipHook = new(framework, interop, gameGui, chat,
                    workspace.ReadNativeItemTooltipSource, Report,
                    details => trace.Event("items.nativeTooltip.slow", details));
                nativeItemTooltipHook.Start();
            }
            else
            {
                trace.Event("items.nativeTooltip.disabled", "reason=runtime.tooltipLayoutIncompatible");
            }
            shortcuts = new(new DalamudShortcutRegistry(commands, data, new Dictionary<ShortcutRoute, Dalamud.Game.Command.IReadOnlyCommandInfo.HandlerDelegate>
            {
                [ShortcutRoute.Main] = OnCommand,
                [ShortcutRoute.Item] = OnItemCommand,
                [ShortcutRoute.Search] = OnOwnedCommand,
            }), workspace.Text, preferences.ReadPrefix, preferences.SavePrefix, Report);
            workspace.Shortcuts = shortcuts;
            itemWindows = new(windows, workspace, textures, Open, drawing.Reset);
            mainWindow = new(workspace, textures, pluginInterface.UiBuilder,
                (item, key) => OpenVendorLocations(key), preferences.Navigation);
            windows.AddWindow(mainWindow);
            mainWindow.Information = itemWindows.Information;
            itemWindows.Information.CanAttach = () => mainWindow.CanAttachInformation;
            floatingLauncher = new(workspace, textures, Open, OpenSettings, () => mainWindow is { IsOpen: true, IsMinimized: false });
            windows.AddWindow(floatingLauncher);
            itemSearchWindow = new(workspace, OpenItemDetails, OpenItemFilter, OpenTagFilter, OpenVendorLocations, Open, textures);
            windows.AddWindow(itemSearchWindow);
            ownedSearchWindow = new(workspace, OpenItemDetails, OpenItemFilter, OpenTagFilter, OpenVendorLocations, Open, textures);
            windows.AddWindow(ownedSearchWindow);
            relatedRecipes = new(workspace);
            windows.AddWindow(relatedRecipes);
            itemWindows.Information.SearchRelatedRecipes = relatedRecipes.Open;
            floatingLauncher.MinimizedWindows = () => windows.Windows.OfType<WorkspaceWindow>()
                .Where(window => window.IsOpen && window.IsMinimized).ToArray();
            Guard("items.context.subscribe", () => itemMenu = new(contextMenu, gameGui, workspace, preferences.ItemContextMenuActions,
                OpenItemDetails, (item, key) => OpenVendorLocations(key)));
            pluginInterface.UiBuilder.Draw += Draw;
            pluginInterface.UiBuilder.OpenMainUi += Open;
            pluginInterface.UiBuilder.OpenConfigUi += OpenSettings;
            if (shortcuts.HasError)
                Guard("command.notice", () => chat.PrintError(workspace.Text.T(shortcuts.FeedbackKey!, new { commands = shortcuts.Conflicts })));
            operation.Success($"commands={shortcuts.ActiveBindings.Count};state={shortcuts.FeedbackKey ?? "ready"}");
        }
        catch (Exception ex)
        {
            operation.Fail(ex);
            // 构造失败也保留可控的禁用实例，释放已取得资源，不把插件异常送回宿主。
            Dispose();
        }
    }
    private void Draw()
    {
        if (disposed)
            return;
        Guard("ui.items.synchronize", () => itemWindows?.Synchronize());
        Guard("ui.relatedRecipes.synchronize", () => relatedRecipes?.Synchronize());
        drawing.Run("ui.windowSystem", windows.Draw, Report, () =>
        {
            if (mainWindow is not null)
                mainWindow.IsOpen = false;
            if (itemSearchWindow is not null)
                itemSearchWindow.IsOpen = false;
            if (ownedSearchWindow is not null)
                ownedSearchWindow.IsOpen = false;
            itemWindows?.StopDrawing();
            if (relatedRecipes is not null)
                relatedRecipes.IsOpen = false;
            workspace?.CloseOwnedSearch();
            workspace?.CloseQuickSearch();
            workspace?.SetInventoryOptimizationActive(false);
        });
        var active = mainWindow?.IsOpen == true || itemSearchWindow?.IsOpen == true
            || ownedSearchWindow?.IsOpen == true || itemWindows?.HasOpenWindows == true || relatedRecipes?.IsOpen == true;
        if (itemViewsActive && !active)
            Guard("ui.items.releaseFacts", () => workspace?.Game.ReleaseItemDetails());
        itemViewsActive = active;
        if (workspace is { } current)
            Guard("ui.feedback", () => actionFeedback.Present(current.NoticeKey, current.NoticeRevision,
                current.PersonalScopeRevision, key => current.Text.T(key)));
    }
    private void Open()
    {
        if (disposed)
            return;
        Guard("ui.open", () =>
        {
            drawing.Reset();
            mainWindow?.ResetFailure();
            mainWindow?.Reveal();
        });
    }
    private void OpenSettings()
    {
        if (disposed)
            return;
        Guard("ui.settings", () =>
        {
            workspace?.Navigate(WorkspacePage.Settings);
            Open();
        });
    }
    private void ToggleMainWindow()
    {
        if (disposed)
            return;
        Guard("ui.toggle", () =>
        {
            drawing.Reset();
            mainWindow?.ResetFailure();
            mainWindow?.ToggleVisibility();
        });
    }
    private void OpenItemDetails()
    {
        if (disposed)
            return;
        Guard("ui.itemDetails", () =>
        {
            drawing.Reset();
            itemWindows?.Information.OpenFloating();
        });
    }
    private void OpenVendorLocations(ItemKey key)
    {
        if (disposed)
            return;
        Guard("ui.vendorLocations", () =>
        {
            drawing.Reset();
            itemWindows?.OpenSources(key);
        });
    }
    private void OpenItemFilter(ItemKey item)
    {
        if (disposed)
            return;
        Guard("ui.itemFilter", () =>
        {
            if (workspace?.ApplyItemFilter(item) != true)
                return;
            mainWindow?.ShowFilteredItems();
            Open();
        });
    }
    private void OpenTagFilter(Guid tag)
    {
        if (disposed)
            return;
        Guard("ui.tagFilter", () =>
        {
            if (workspace?.ApplyTagFilter(tag, includeMissing: true) != true)
                return;
            mainWindow?.ShowFilteredItems();
            Open();
        });
    }
    private void OnCommand(string _, string arguments)
    {
        if (disposed)
            return;
        Guard("command.dispatch", () => Dispatch(arguments));
    }
    private void OnItemCommand(string _, string arguments)
    {
        if (disposed)
            return;
        Guard("command.items", () => OpenItemSearch(arguments));
    }
    private void OpenItemSearch(string? query)
    {
        drawing.Reset();
        itemSearchWindow?.OpenSearch(string.IsNullOrWhiteSpace(query) ? null : query.Trim());
    }
    private void OnOwnedCommand(string _, string arguments)
    {
        if (disposed)
            return;
        // 独立命令的参数全部属于查询，不把以search/item开头的名称当作子命令。
        Guard("command.owned", () => OpenOwnedSearch(string.IsNullOrWhiteSpace(arguments) ? null : arguments));
    }
    private void OpenOwnedSearch(string? query)
    {
        drawing.Reset();
        ownedSearchWindow?.OpenSearch(query);
    }
    private void Dispatch(string arguments)
    {
        if (workspace is null || mainWindow is null)
            return;
        var parsed = parser.Parse(arguments);
        trace.Event("command.dispatch", $"action={parsed.Action}");
        switch (parsed.Action)
        {
            case CommandAction.Open:
                ToggleMainWindow();
                if (!mainWindow.IsOpen)
                    workspace.SetInventoryOptimizationActive(false);
                break;
            case CommandAction.Help:
                foreach (var binding in shortcuts?.ActiveBindings ?? [])
                    chat.Print($"{binding.Command} → {binding.Help}");
                break;
            case CommandAction.Item:
                OpenItemSearch(parsed.Query);
                break;
            case CommandAction.Search:
                OpenOwnedSearch(parsed.Query);
                break;
            case CommandAction.Goals:
                workspace.Navigate(WorkspacePage.Goals);
                Open();
                break;
            case CommandAction.Retainers:
                workspace.Navigate(WorkspacePage.Retainers);
                Open();
                break;
            case CommandAction.Settings:
                OpenSettings();
                break;
            case CommandAction.ClearCache:
                workspace.RequestInventoryCacheReset();
                OpenSettings();
                break;
            default:
                chat.Print(workspace.Text.T(parsed.ErrorKey!));
                break;
        }
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        using var operation = trace.Start("plugin.dispose");
        Guard("ui.draw.unsubscribe", () => pluginInterface.UiBuilder.Draw -= Draw);
        Guard("ui.main.unsubscribe", () => pluginInterface.UiBuilder.OpenMainUi -= Open);
        Guard("ui.settings.unsubscribe", () => pluginInterface.UiBuilder.OpenConfigUi -= OpenSettings);
        Guard("command.remove", () => shortcuts?.Dispose());
        Guard("items.context.dispose", () => itemMenu?.Dispose());
        Guard("items.nativeTooltip.dispose", () =>
        {
            workspace?.ClearNativeItemTooltipSnapshot();
            nativeItemTooltipHook?.Dispose();
        });
        Guard("ui.feedback.dispose", actionFeedback.Dispose);
        Guard("window.items.dispose", () => itemWindows?.Dispose());
        Guard("window.relatedRecipes.dispose", () => relatedRecipes?.Dispose());
        Guard("workspace.dispose", () => workspace?.Dispose());
        Guard("windows.clear", windows.RemoveAllWindows);
        Guard("window.dispose", () => mainWindow?.Dispose());
        Guard("window.items.dispose", () => itemSearchWindow?.Dispose());
        Guard("window.owned.dispose", () => ownedSearchWindow?.Dispose());

        Guard("window.launcher.dispose", () => floatingLauncher?.Dispose());
        operation.Success();
        trace.Dispose();
    }
    private void Report(string operation, Exception exception) => trace.Fault(operation, exception);
    private void Guard(string operation, Action action) => ExceptionBoundary.Run(operation, action, Report);
}
