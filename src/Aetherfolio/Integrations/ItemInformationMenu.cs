using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

using Dalamud.Game.Gui.ContextMenu;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Plugin.Services;

namespace Aetherfolio.Integrations;

/// <summary>只使用宿主公开物品菜单目标，不读取其他插件对象或猜测原生UI偏移。</summary>
public sealed class ItemInformationMenu : IDisposable
{
    private readonly IContextMenu menus;
    private readonly IGameGui gui;
    private readonly Workspace state;
    private readonly BooleanPreference enabled;
    private readonly Action open;
    private readonly Action<ItemFact, ItemKey> openVendorLocations;
    private bool disposed;
    private int loggedMenuTypes;
    private long menuRevision;
    public ItemInformationMenu(IContextMenu menus, IGameGui gui, Workspace state, BooleanPreference enabled, Action open,
        Action<ItemFact, ItemKey> openVendorLocations)
    {
        this.menus = menus;
        this.gui = gui;
        this.state = state;
        this.enabled = enabled;
        this.open = open;
        this.openVendorLocations = openVendorLocations;
        menus.OnMenuOpened += OnMenuOpened;
        state.Trace.Event("items.context.subscribed", $"enabled={enabled.Value}");
    }
    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        var revision = ++menuRevision;
        if (disposed || !enabled.Value)
            return;
        ExceptionBoundary.Run("items.context.open", () =>
        {
            if (!state.Game.IsLoggedIn || !TryResolve(args, out var key))
                return;
            // 当场复制静态身份；闭包不保留菜单目标、原生指针或库存结构。
            var id = key.ItemId;
            var hq = key.IsHQ;
            var scope = state.PersonalScopeRevision;
            bool Current() => !disposed && enabled.Value && revision == menuRevision
                && scope == state.PersonalScopeRevision && state.Game.IsLoggedIn;
            args.AddMenuItem(new MenuItem
            {
                Name = new SeString(new Dalamud.Game.Text.SeStringHandling.Payloads.TextPayload(state.Text.T("info.contextMenu"))),
                OnClicked = _ => ExceptionBoundary.Run("items.context.select", () =>
                {
                    if (!Current())
                        return;
                    var fact = state.Game.FindItem(id);
                    if (fact is null)
                        return;
                    state.OpenItemInformation(fact, hq);
                    open();
                }, (name, error) => state.Trace.Fault(name, error))
            });
            if (ItemDetailPresentation.HasVendorSource(key, state.Knowledge))
                args.AddMenuItem(new MenuItem
                {
                    Name = new SeString(new Dalamud.Game.Text.SeStringHandling.Payloads.TextPayload(state.Text.T("info.contextVendorMenu"))),
                    OnClicked = _ => ExceptionBoundary.Run("items.context.vendor", () =>
                    {
                        if (!Current())
                            return;
                        var fact = state.Game.FindItem(id);
                        if (fact is null)
                            return;
                        openVendorLocations(fact, new(id, hq));
                    }, (name, error) => state.Trace.Fault(name, error))
                });
            var flag = args.MenuType == ContextMenuType.Inventory ? 1 : 2;
            if ((loggedMenuTypes & flag) == 0)
            {
                loggedMenuTypes |= flag;
                state.Trace.Event("items.context.available", $"menu={args.MenuType};source={(flag == 1 ? "target" : "currentHover")}");
            }
        }, (name, error) => state.Trace.Fault(name, error));
    }

    private bool TryResolve(IMenuOpenedArgs args, out ItemKey key)
    {
        key = default;
        if (args.MenuType == ContextMenuType.Inventory)
        {
            if (args.Target is not MenuTargetInventory inventory || inventory.TargetItem is not { } item
                || item.ItemId == 0 || item.IsCollectable)
                return false;
            key = new(item.BaseItemId, item.IsHq);
        }
        else if (args.MenuType == ContextMenuType.Default && args.Target is MenuTargetDefault target)
        {
            // 默认菜单无公开ItemId。各Addon内的聊天链接、配方行等都可走此公共路径；
            // 不按Addon列白名单、不缓存last-hover、不读原生偏移。只在目标字段表明不是对象菜单时继续。
            if (target.TargetContentId != 0 || target.TargetObject is not null || target.TargetCharacter is not null)
                return false;
            if (target.TargetObjectId is not (0 or 0xE0000000 or ulong.MaxValue))
                return false;
            var raw = gui.HoveredItem;
            if (raw is 0 or > uint.MaxValue)
                return false;
            // 先核实普通Item表身份，不能用旧ID上限排除将来的有效物品。
            // 没有精确记录时才尝试游戏的HQ编码，且仍须存在真实、可HQ的基础物品。
            if (state.Game.FindItem((uint)raw) is not null)
                key = new((uint)raw);
            else if (raw > 1_000_000 && state.Game.FindItem((uint)(raw - 1_000_000)) is { CanHq: true })
                key = new((uint)(raw - 1_000_000), true);
            else
                return false;
        }
        else
            return false;
        // 数字落在范围内不等于普通道具，HQ还必须是游戏允许的品质。
        return state.Game.FindItem(key.ItemId) is { } fact && (!key.IsHQ || fact.CanHq);
    }
    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        ExceptionBoundary.Run("items.context.unsubscribe", () => menus.OnMenuOpened -= OnMenuOpened,
            (name, error) => state.Trace.Fault(name, error));
    }
}
