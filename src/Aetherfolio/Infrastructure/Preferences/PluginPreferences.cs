using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public class PluginPreferences
{
    public int Version { get; set; } = 1;
    public string CommandPrefix { get; set; } = ShortcutCommands.DefaultPrefix;
    public bool MaskNames
    {
        get; set;
    }
    public bool CatalogOwnedOnly { get; set; } = true;
    public bool CopyItemNameOnDoubleClick { get; set; } = true;
    public bool ItemContextMenuActions
    {
        get; set;
    }
    public bool ShowItemLocationTooltip
    {
        get; set;
    }
    public int ItemLocationTooltipMaxResults { get; set; } = ItemTooltipLimits.MaximumLocationRows;
    public bool ShowIngredientPatchTooltip
    {
        get; set;
    }
    public bool ShowFirstCraftTooltip
    {
        get; set;
    }
    public bool ShowFloatingLauncher
    {
        get; set;
    }
    public string MainWindowPage { get; set; } = nameof(WorkspacePage.Overview);
    public bool NavigationCollapsed
    {
        get; set;
    }
    public float NavigationWidth { get; set; } = MainWindowNavigationState.DefaultWidth;
    public bool NavigationWidthCustomized
    {
        get; set;
    }
    public string[] NavigationPages { get; set; } = [];
    public int NavigationPosition
    {
        get; set;
    }

    // 宿主配置派生类型使用同一投影；边界测试检查所有公开字段，避免新增偏好在落盘层丢失。
    public T ToConfiguration<T>() where T : PluginPreferences, new() => new()
    {
        Version = Version,
        CommandPrefix = CommandPrefix,
        MaskNames = MaskNames,
        CatalogOwnedOnly = CatalogOwnedOnly,
        CopyItemNameOnDoubleClick = CopyItemNameOnDoubleClick,
        ItemContextMenuActions = ItemContextMenuActions,
        ShowItemLocationTooltip = ShowItemLocationTooltip,
        ItemLocationTooltipMaxResults = ItemLocationTooltipMaxResults,
        ShowIngredientPatchTooltip = ShowIngredientPatchTooltip,
        ShowFirstCraftTooltip = ShowFirstCraftTooltip,
        ShowFloatingLauncher = ShowFloatingLauncher,
        MainWindowPage = MainWindowPage,
        NavigationCollapsed = NavigationCollapsed,
        NavigationWidth = NavigationWidth,
        NavigationWidthCustomized = NavigationWidthCustomized,
        NavigationPages = NavigationPages?.ToArray() ?? [],
        NavigationPosition = NavigationPosition
    };
}

/// <summary>所有全局设置合并保存；读取失败或未来版本不能被一次checkbox保存覆盖。</summary>
public sealed class PluginPreferencesState
{
    private readonly Action<PluginPreferences> save;
    private readonly Exception? loadFailure;
    private string prefix = ShortcutCommands.DefaultPrefix;
    public NamePrivacy Privacy
    {
        get;
    }
    public BooleanPreference CatalogOwnedOnly
    {
        get;
    }
    public BooleanPreference CopyItemNameOnDoubleClick
    {
        get;
    }
    public BooleanPreference ItemContextMenuActions
    {
        get;
    }
    public BooleanPreference ShowItemLocationTooltip
    {
        get;
    }
    public IntegerPreference ItemLocationTooltipMaxResults
    {
        get;
    }
    public BooleanPreference ShowIngredientPatchTooltip
    {
        get;
    }
    public BooleanPreference ShowFloatingLauncher
    {
        get;
    }
    public BooleanPreference ShowFirstCraftTooltip
    {
        get;
    }
    public MainWindowNavigationPreference Navigation
    {
        get;
    }
    public PluginPreferencesState(Func<PluginPreferences?> read, Action<PluginPreferences> save, Action<string, Exception> report)
    {
        this.save = save;
        var mask = true;
        var ownedOnly = true;
        var copyName = true;
        var itemContextMenu = false;
        var showLocations = false;
        var locationLimit = ItemTooltipLimits.MaximumLocationRows;
        var showIngredientPatch = false;
        var showFirstCraft = false;
        var showLauncher = false;
        var navigation = MainWindowNavigationState.Normalize(null, false, MainWindowNavigationState.DefaultWidth, widthCustomized: false);
        var history = PageNavigationHistory.Start(navigation.Page);
        try
        {
            var config = read() ?? new PluginPreferences();
            if (config.Version != 1)
                throw new InvalidDataException("Unsupported plugin configuration.");
            prefix = config.CommandPrefix;
            mask = config.MaskNames;
            ownedOnly = config.CatalogOwnedOnly;
            copyName = config.CopyItemNameOnDoubleClick;
            itemContextMenu = config.ItemContextMenuActions;
            showLocations = config.ShowItemLocationTooltip;
            locationLimit = config.ItemLocationTooltipMaxResults;
            showIngredientPatch = config.ShowIngredientPatchTooltip;
            showFirstCraft = config.ShowFirstCraftTooltip;
            showLauncher = config.ShowFloatingLauncher;
            // 旧版没有宽度模式标记：发布过的默认值转为自动，其他旧手动宽度保留。
            // 自动模式写入固定占位值；显式手动210/260由新标记保全，重载时不再推断。
            var widthCustomized = config.NavigationWidthCustomized || float.IsFinite(config.NavigationWidth)
                && config.NavigationWidth != MainWindowNavigationState.DefaultWidth && config.NavigationWidth != 260;
            navigation = MainWindowNavigationState.Normalize(config.MainWindowPage, config.NavigationCollapsed, config.NavigationWidth, widthCustomized);
            history = PageNavigationHistory.Restore(navigation.Page, config.NavigationPages, config.NavigationPosition);
        }
        catch (Exception ex)
        {
            loadFailure = ex;
            ExceptionBoundary.Run("settings.load.report", () => report("settings.load", ex), (_, _) => { });
        }
        Privacy = new(mask, value => Write(prefix, value, CatalogOwnedOnly!.Value, CopyItemNameOnDoubleClick!.Value, ItemContextMenuActions!.Value,
            ShowItemLocationTooltip!.Value, ItemLocationTooltipMaxResults!.Value, ShowIngredientPatchTooltip!.Value), report, loadFailure is null);
        CatalogOwnedOnly = new(ownedOnly, value => Write(prefix, Privacy.MaskNames, value, CopyItemNameOnDoubleClick!.Value, ItemContextMenuActions!.Value,
            ShowItemLocationTooltip!.Value, ItemLocationTooltipMaxResults!.Value, ShowIngredientPatchTooltip!.Value), report, loadFailure is null);
        CopyItemNameOnDoubleClick = new(copyName, value => Write(prefix, Privacy.MaskNames, CatalogOwnedOnly.Value, value, ItemContextMenuActions!.Value,
            ShowItemLocationTooltip!.Value, ItemLocationTooltipMaxResults!.Value, ShowIngredientPatchTooltip!.Value), report, loadFailure is null);
        ItemContextMenuActions = new(itemContextMenu, value => Write(prefix, Privacy.MaskNames, CatalogOwnedOnly.Value, CopyItemNameOnDoubleClick.Value, value,
            ShowItemLocationTooltip!.Value, ItemLocationTooltipMaxResults!.Value, ShowIngredientPatchTooltip!.Value), report, loadFailure is null);
        ShowItemLocationTooltip = new(showLocations, value => Write(prefix, Privacy.MaskNames, CatalogOwnedOnly.Value, CopyItemNameOnDoubleClick.Value,
            ItemContextMenuActions.Value, value, ItemLocationTooltipMaxResults!.Value, ShowIngredientPatchTooltip!.Value), report, loadFailure is null);
        ItemLocationTooltipMaxResults = new(locationLimit, value => Write(prefix, Privacy.MaskNames, CatalogOwnedOnly.Value, CopyItemNameOnDoubleClick.Value,
            ItemContextMenuActions.Value, ShowItemLocationTooltip.Value, value, ShowIngredientPatchTooltip!.Value), report, loadFailure is null,
            1, ItemTooltipLimits.MaximumLocationRows);
        ShowIngredientPatchTooltip = new(showIngredientPatch, value => Write(prefix, Privacy.MaskNames, CatalogOwnedOnly.Value, CopyItemNameOnDoubleClick.Value,
            ItemContextMenuActions.Value, ShowItemLocationTooltip.Value, ItemLocationTooltipMaxResults.Value, value), report, loadFailure is null);
        ShowFirstCraftTooltip = new(showFirstCraft, value => Write(prefix, Privacy.MaskNames, CatalogOwnedOnly.Value, CopyItemNameOnDoubleClick.Value,
            ItemContextMenuActions.Value, ShowItemLocationTooltip.Value, ItemLocationTooltipMaxResults.Value, ShowIngredientPatchTooltip.Value,
            showFirstCraft: value), report, loadFailure is null);
        ShowFloatingLauncher = new(showLauncher, value => Write(prefix, Privacy.MaskNames, CatalogOwnedOnly.Value, CopyItemNameOnDoubleClick.Value,
            ItemContextMenuActions.Value, ShowItemLocationTooltip.Value, ItemLocationTooltipMaxResults.Value, ShowIngredientPatchTooltip.Value, value), report, loadFailure is null);
        Navigation = new(navigation, () => Write(prefix, Privacy.MaskNames, CatalogOwnedOnly.Value, CopyItemNameOnDoubleClick.Value,
            ItemContextMenuActions.Value, ShowItemLocationTooltip.Value, ItemLocationTooltipMaxResults.Value, ShowIngredientPatchTooltip.Value),
            report, loadFailure is null, history);
    }
    public string ReadPrefix()
    {
        if (loadFailure is not null)
            throw new InvalidDataException("Plugin configuration unavailable.");
        return prefix;
    }
    public void SavePrefix(string value)
    {
        Write(value, Privacy.MaskNames, CatalogOwnedOnly.Value, CopyItemNameOnDoubleClick.Value, ItemContextMenuActions.Value,
            ShowItemLocationTooltip.Value, ItemLocationTooltipMaxResults.Value, ShowIngredientPatchTooltip.Value);
        prefix = value;
    }
    private void Write(string value, bool mask, bool ownedOnly, bool copyName, bool itemContextMenu,
        bool showLocations, int locationLimit, bool showIngredientPatch, bool? showLauncher = null, bool? showFirstCraft = null)
    {
        if (loadFailure is not null)
            throw new InvalidDataException("Plugin configuration is read-only.");
        save(new()
        {
            CommandPrefix = value,
            MaskNames = mask,
            CatalogOwnedOnly = ownedOnly,
            CopyItemNameOnDoubleClick = copyName,
            ItemContextMenuActions = itemContextMenu,
            ShowItemLocationTooltip = showLocations,
            ItemLocationTooltipMaxResults = locationLimit,
            ShowIngredientPatchTooltip = showIngredientPatch,
            ShowFirstCraftTooltip = showFirstCraft ?? ShowFirstCraftTooltip.Value,
            ShowFloatingLauncher = showLauncher ?? ShowFloatingLauncher.Value,
            MainWindowPage = Navigation.Value.Page.ToString(),
            NavigationCollapsed = Navigation.Value.Collapsed,
            NavigationWidth = Navigation.Value.Width,
            NavigationWidthCustomized = Navigation.Value.WidthCustomized,
            NavigationPages = Navigation.History.Pages.Select(x => x.ToString()).ToArray(),
            NavigationPosition = Navigation.History.Position
        });
    }
}

/// <summary>勾选先在会话内生效；保存/日志失败不得冒泡，未来版本配置保持只读。</summary>
public sealed class BooleanPreference(bool value, Action<bool>? save = null,
    Action<string, Exception>? report = null, bool writable = true)
{
    public bool Value { get; private set; } = value;
    public string? ErrorKey { get; private set; } = writable ? null : "preferences.readOnly";
    public void Set(bool value)
    {
        Value = value;
        if (!writable)
            return;
        try
        {
            save?.Invoke(value);
            ErrorKey = null;
        }
        catch (Exception ex)
        {
            ErrorKey = "preferences.saveFailed";
            ExceptionBoundary.Run("settings.toggle.report", () => report?.Invoke("settings.toggle.save", ex), (_, _) => { });
        }
    }
}

/// <summary>有界整数设置；保存前先钳制范围，避免配置文件写入不可用值。</summary>
public sealed class IntegerPreference(int value, Action<int>? save = null,
    Action<string, Exception>? report = null, bool writable = true, int minimum = 0, int maximum = int.MaxValue)
{
    private readonly Action<int>? persist = save;
    private readonly Action<string, Exception>? report = report;
    private readonly bool writable = writable;
    private readonly int minimum = minimum;
    private readonly int maximum = maximum;
    public int Value { get; private set; } = Math.Clamp(value, minimum, maximum);
    public string? ErrorKey { get; private set; } = writable ? null : "preferences.readOnly";
    public void Set(int value)
    {
        Value = Math.Clamp(value, minimum, maximum);
        if (!writable)
            return;
        try
        {
            persist?.Invoke(Value);
            ErrorKey = null;
        }
        catch (Exception ex)
        {
            ErrorKey = "preferences.saveFailed";
            ExceptionBoundary.Run("settings.integer.report", () => report?.Invoke("settings.integer.save", ex), (_, _) => { });
        }
    }
}

/// <summary>仅替换显示文本；内部角色分区、雇员关联与物品名称保持原值。</summary>
public sealed class NamePrivacy(bool maskNames = false, Action<bool>? save = null,
    Action<string, Exception>? report = null, bool writable = true)
{
    public bool MaskNames { get; private set; } = maskNames;
    public string? ErrorKey { get; private set; } = writable ? null : "privacy.readOnly";
    public string Character(string actual, string hidden) => MaskNames ? hidden : actual;
    public string Retainer(string? actual, string hidden) => MaskNames || string.IsNullOrWhiteSpace(actual) ? hidden : actual;
    public void SetMaskNames(bool value)
    {
        MaskNames = value;
        if (!writable)
            return;
        try
        {
            save?.Invoke(value);
            ErrorKey = null;
        }
        catch (Exception ex)
        {
            ErrorKey = "privacy.saveFailed";
            ExceptionBoundary.Run("privacy.save.report", () => report?.Invoke("privacy.save", ex), (_, _) => { });
        }
    }
}
