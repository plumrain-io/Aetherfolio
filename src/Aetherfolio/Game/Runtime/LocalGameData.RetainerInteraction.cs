using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

using static Aetherfolio.Game.CheckedGameMemory;

namespace Aetherfolio.Game;

public sealed partial class LocalGameData
{
    private readonly bool retainerInteractionCompatible = NativeRetainerRefreshCompatibility.IsSupported(
        typeof(AtkUnitBase), typeof(AddonSelectString), typeof(PopupMenu), typeof(AtkValue));
    public bool CanInteractWithRetainers => IsRetainerCompatible && retainerInteractionCompatible;

    private string RetainerMenuText(uint id) => data.GetExcelSheet<Lumina.Excel.Sheets.Addon>()
        .TryGetRow(id, out var row) ? row.Text.ToString() : "";

    private RetainerMenuLabel? RetainerMenuTemplate(uint id) => data.GetExcelSheet<Lumina.Excel.Sheets.Addon>()
        .TryGetRow(id, out var row) ? RetainerMenuLabel.Create(row.Text.AsSpan()) : null;

    private nint RetainerInventoryWindow()
    {
        var large = gameGui.GetAddonByName("InventoryRetainerLarge").Address;
        return RetainerRefreshUiReader.Ready(large, out _) ? large : gameGui.GetAddonByName("InventoryRetainer").Address;
    }

    public unsafe RetainerInteractionView? ReadRetainerInteraction(DateTimeOffset now)
    {
        if (!framework.IsInFrameworkUpdateThread || !CanInteractWithRetainers || !IsRuntimeReady || !IsLoggedIn)
            return null;
        var owner = player.ContentId;
        var manager = (nint)RetainerManager.Instance();
        var list = gameGui.GetAddonByName("RetainerList").Address;
        var atList = RetainerRefreshUiReader.Ready(list, out _);
        // 名单读取与菜单身份分开；尚未打开库存时ItemOrderModule可能仍指向上一雇员。
        if (owner == 0 || !Read(manager, out RetainerManager before) || !before.IsReady
            || !RetainerInventoryReader.TryObserve(manager, gameGui.GetUIModule().Address, true, now, out var roster)
            || !Read(manager, out RetainerManager after) || !after.IsReady
            || before.LastSelectedRetainerId != after.LastSelectedRetainerId || before.RetainerObjectId != after.RetainerObjectId)
            return null;
        var active = !atList && after.RetainerObjectId is not (0 or 0xE0000000)
            && roster!.Roster.Entries.Any(x => x.Token == after.LastSelectedRetainerId) ? after.LastSelectedRetainerId : 0;
        ulong[] targets = [];
        if (atList)
        {
            if (!RetainerRefreshUiReader.Choices(list, roster!.Roster.Entries, out var choices) || choices.Any(x => !x.Enabled))
                return null;
            targets = choices.Select(x => x.Token).ToArray();
        }
        var menu = gameGui.GetAddonByName("SelectString").Address;
        var menuReady = RetainerRefreshUiReader.Menu(menu, RetainerMenuTemplate(2378), RetainerMenuTemplate(2383), out _);
        if (!IsLoggedIn || player.ContentId != owner)
            return null;
        return new(owner, atList, menuReady, RetainerRefreshUiReader.Ready(RetainerInventoryWindow(), out _),
            RetainerRefreshUiReader.Ready(gameGui.GetAddonByName("Talk").Address, out _), active, after.LastSelectedRetainerId,
            after.RetainerObjectId, targets);
    }

    public unsafe bool InteractWithRetainer(RetainerRefreshAction action, ulong target, ulong owner, DateTimeOffset now)
    {
        var view = ReadRetainerInteraction(now);
        if (view is null || view.Owner != owner
            || action == RetainerRefreshAction.AdvanceTalk && (view.SelectedToken != target || view.ListOpen)
            || action is not (RetainerRefreshAction.Select or RetainerRefreshAction.AdvanceTalk) && view.ActiveToken != target)
            return false;
        nint address;
        switch (action)
        {
            case RetainerRefreshAction.Select:
                address = gameGui.GetAddonByName("RetainerList").Address;
                var roster = ObserveRetainers(now);
                if (!view.ListOpen || view.InventoryOpen || roster is null || !RetainerRefreshUiReader.Choices(address, roster.Roster.Entries, out var choices)
                    || choices.SingleOrDefault(x => x.Token == target) is not { Enabled: true } choice)
                    return false;
                Span<AtkValue> select = stackalloc AtkValue[4];
                select.Clear();
                select[0] = new()
                {
                    Type = AtkValueType.Int,
                    Int = 2
                };
                select[1] = new()
                {
                    Type = AtkValueType.UInt,
                    UInt = (uint)choice.Index
                };
                return RetainerCallback(address, select);
            case RetainerRefreshAction.OpenInventory:
            case RetainerRefreshAction.Leave:
                address = gameGui.GetAddonByName("SelectString").Address;
                if (!view.MenuReady || view.InventoryOpen || !RetainerRefreshUiReader.Menu(address,
                    RetainerMenuTemplate(2378), RetainerMenuTemplate(2383), out var selection))
                    return false;
                var index = action == RetainerRefreshAction.OpenInventory ? selection.Inventory : selection.Leave;
                return RetainerCallback(address, [new() { Type = AtkValueType.Int, Int = index }]);
            case RetainerRefreshAction.CloseInventory:
                address = RetainerInventoryWindow();
                if (!view.InventoryOpen || !RetainerRefreshUiReader.Ready(address, out _)
                    || !NotebookAgentReader.TryAgent(gameGui.GetUIModule().Address, 70, sizeof(AgentInterface), out var retainer)
                    || !Read(retainer, out AgentInterface agent) || agent.AddonId == 0
                    || !VirtualFunction(retainer, 5, out var hide))
                    return false;
                // 由游戏 Agent 结束整组雇员库存窗口及其状态，避免只隐藏单个界面而留下不一致状态。
                ((delegate* unmanaged<AgentInterface*, void>)hide)((AgentInterface*)retainer);
                return true;
            case RetainerRefreshAction.AdvanceTalk:
                return view.TalkOpen && AdvanceRetainerTalk();
            default:
                return false;
        }
    }

    private static unsafe bool VirtualFunction(nint address, int slot, out nint function)
    {
        function = 0;
        return Read(address, out nint table) && Read(table + slot * sizeof(nint), out function)
            && NotebookAgentReader.Executable(function)
            && Read(address, out nint verify) && verify == table;
    }

    private static unsafe bool RetainerCallback(nint address, ReadOnlySpan<AtkValue> args)
        => RetainerUiCallback.TryDispatch(address, args, (nint)AtkUnitBase.MemberFunctionPointers.FireCallback);

    private unsafe bool AdvanceRetainerTalk()
    {
        if (!NativeRetainerTransferCompatibility.TalkSupported)
            return false;
        var talk = gameGui.GetAddonByName("Talk").Address;
        var stage = (nint)AtkStage.Instance();
        if (!RetainerRefreshUiReader.Ready(talk, out var initial) || !Read(stage, out nint stageTable) || stageTable == 0
            || !VirtualFunction(talk, 2, out var receive))
            return false;
        AtkEvent evt = new()
        {
            Listener = (AtkEventListener*)talk,
            Target = (AtkEventTarget*)stage,
            State = new()
            {
                StateFlags = (AtkEventStateFlags)132
            }
        };
        AtkEventData eventData = default;
        var call = (delegate* unmanaged<AtkEventListener*, AtkEventType, int, AtkEvent*, AtkEventData*, void>)receive;
        call((AtkEventListener*)talk, AtkEventType.MouseDown, 0, &evt, &eventData);
        // 一次事件可能销毁窗口；每个后续事件前都重验地址/ID/虚函数。
        foreach (var type in new[] { AtkEventType.MouseClick, AtkEventType.MouseUp })
        {
            if (gameGui.GetAddonByName("Talk").Address != talk || !RetainerRefreshUiReader.Ready(talk, out var currentUnit) || currentUnit.Id != initial.Id
                || !VirtualFunction(talk, 2, out var current) || current != receive)
                break;
            call((AtkEventListener*)talk, type, 0, &evt, &eventData);
        }
        return true;
    }
}
