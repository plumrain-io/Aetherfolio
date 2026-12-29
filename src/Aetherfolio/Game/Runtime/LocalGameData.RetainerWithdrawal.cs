using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

using static Aetherfolio.Game.CheckedGameMemory;

namespace Aetherfolio.Game;

public sealed partial class LocalGameData
{
    public bool CanWithdrawFromRetainers => CanInteractWithRetainers && IsInventoryCompatible && NativeRetainerTransferCompatibility.Supported;

    public unsafe RetainerWithdrawalView? ReadRetainerWithdrawal(ulong token, ulong owner, DateTimeOffset now)
    {
        if (!framework.IsInFrameworkUpdateThread || !CanWithdrawFromRetainers || !IsRuntimeReady || !IsLoggedIn
            || player.ContentId != owner || InventoryManager.MemberFunctionPointers.GetInventoryContainer == null)
            return null;
        var context = ReadRetainerInteraction(now);
        if (context is not { InventoryOpen: true } || context.ActiveToken != token)
            return null;
        var sample = ReadRetainerInventory(now);
        var manager = InventoryManager.Instance();
        if (sample?.Token != token || manager == null)
            return null;
        var bags = new List<StorageContainer>(5);
        foreach (var container in new uint[] { 0, 1, 2, 3, 2001 })
        {
            var capacity = container == 2001 ? 18 : 35;
            if (!InventoryContainerReader.TryRead((nint)manager->GetInventoryContainer((InventoryType)container), container, capacity, out var slots))
                return null;
            bags.Add(new("current", 0, container, capacity, DataQuality.Fresh, true, SlotPositionKind.Storage, slots));
        }
        var verify = ReadRetainerInventory(now);
        if (verify?.Token != token || !sample!.SameContents(verify) || !IsLoggedIn || player.ContentId != owner)
            return null;
        foreach (var bag in bags)
            if (!InventoryContainerReader.TryRead((nint)manager->GetInventoryContainer((InventoryType)bag.Container),
                bag.Container, bag.Capacity, out var after) || !bag.Slots.SequenceEqual(after))
                return null;
        var counts = bags.SelectMany(x => x.Locations).GroupBy(x => x.Item).ToDictionary(x => x.Key, x => x.Sum(y => y.Quantity));
        return new(sample!, bags.AsReadOnly(), counts);
    }

    public long WithdrawalCapacity(RetainerWithdrawalView view, ItemKey key)
    {
        if (!data.GetExcelSheet<Lumina.Excel.Sheets.Item>().TryGetRow(key.ItemId, out var item) || item.StackSize == 0)
            return 0;
        var crystal = key.ItemId is >= 2 and <= 19;
        if (crystal)
        {
            var cell = view.Bags.SingleOrDefault(b => b.Container == 2001)?.Slots.SingleOrDefault(s => s.Index == key.ItemId - 2);
            return cell is not null && (cell.Item is null || cell.Item == key) ? Math.Max(0, (long)item.StackSize - cell.Quantity) : 0;
        }
        return view.Bags.Where(b => b.Container <= 3).SelectMany(b => b.Slots)
            .Sum(s => s.Excluded ? 0 : s.Item is null ? (crystal ? 0 : (long)item.StackSize)
                : s.Item == key ? Math.Max(0, (long)item.StackSize - s.Quantity) : 0);
    }

    public unsafe bool OpenWithdrawalContext(ulong token, ulong owner, RetainerWithdrawalTransfer transfer, DateTimeOffset now)
    {
        var live = ReadRetainerWithdrawal(token, owner, now);
        if (live is null || !live.Slots.Contains(transfer.Source)
            || live.Counts.GetValueOrDefault(transfer.Source.Item) != transfer.BagBefore
            || live.RetainerCount(transfer.Source.Item) != transfer.RetainerBefore
            || WithdrawalCapacity(live, transfer.Source.Item) < transfer.Quantity
            || !NotebookAgentReader.TryAgent(gameGui.GetUIModule().Address, 10, sizeof(AgentInventoryContext), out var context)
            || !NotebookAgentReader.TryAgent(gameGui.GetUIModule().Address, 70, sizeof(AgentInterface), out var retainer)
            || !Read(retainer, out AgentInterface retainerAgent) || retainerAgent.AddonId == 0
            || !NotebookAgentReader.Executable((nint)AgentInventoryContext.MemberFunctionPointers.OpenForItemSlot)
            || RetainerRefreshUiReader.Ready(gameGui.GetAddonByName("ContextMenu").Address, out _)
            || RetainerRefreshUiReader.Ready(gameGui.GetAddonByName("InputNumeric").Address, out _))
            return false;
        ((AgentInventoryContext*)context)->OpenForItemSlot((InventoryType)transfer.Source.Container,
            transfer.Source.Slot, 0, retainerAgent.AddonId);
        return true;
    }

    private unsafe bool WithdrawalContext(RetainerWithdrawalTransfer transfer, out AgentInventoryContext value, out nint address)
    {
        value = default;
        address = 0;
        return NotebookAgentReader.TryAgent(gameGui.GetUIModule().Address, 10, sizeof(AgentInventoryContext), out address)
            && Read(address, out value) && (uint)value.TargetInventoryId == transfer.Source.Container
            && value.TargetInventorySlotId == transfer.Source.Slot
            && NotebookAgentReader.TryAgent(gameGui.GetUIModule().Address, 70, sizeof(AgentInterface), out var retainer)
            && Read(retainer, out AgentInterface agent) && agent.AddonId != 0 && value.OwnerAddonId == agent.AddonId;
    }

    public unsafe bool ChooseWithdrawal(ulong token, ulong owner, RetainerWithdrawalTransfer transfer, DateTimeOffset now)
    {
        if (!WithdrawalActionSafe(token, owner, transfer, now) || !WithdrawalContext(transfer, out var context, out var address))
            return false;
        var menu = gameGui.GetAddonByName("ContextMenu").Address;
        if (!RetainerRefreshUiReader.Ready(menu, out _))
            return false;
        var label = RetainerMenuText(transfer.Source.Item.ItemId is >= 2 and <= 19 || !transfer.RequiresQuantityInput ? 98u : 773u);
        var index = -1;
        var textIndex = 0;
        for (var i = 0; i < context.EventParams.Length; i++)
        {
            var value = context.EventParams[i];
            if (value.Type is not (AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString))
                continue;
            if (!RetainerRefreshUiReader.ReadText((nint)value.String.Value, out var text))
                return false;
            if (text == label)
            {
                if (index >= 0)
                    return false;
                index = textIndex;
            }
            textIndex++;
        }
        if (index is < 0 or >= 32 || (context.ContextItemDisabledMask & (1u << index)) != 0
            || !WithdrawalContext(transfer, out var final, out var finalAddress) || finalAddress != address
            || final.ContextItemDisabledMask != context.ContextItemDisabledMask
            || !System.Runtime.InteropServices.MemoryMarshal.AsBytes(context.EventParams)
                .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(final.EventParams)))
            return false;
        // 其他插件可能增补或重排右键菜单，回调必须使用当前UI中匹配的行，而非缓存索引。
        if (!RetainerRefreshUiReader.ContextEntry(menu, label, out var menuIndex))
            return false;
        return RetainerCallback(menu, [new() { Type = AtkValueType.Int, Int = 0 }, new() { Type = AtkValueType.Int, Int = menuIndex },
            new() { Type = AtkValueType.Int }, new() { Type = AtkValueType.Int }, new() { Type = AtkValueType.Int }]);
    }

    public unsafe bool EnterWithdrawalQuantity(ulong token, ulong owner, RetainerWithdrawalTransfer transfer, DateTimeOffset now)
    {
        if (!WithdrawalActionSafe(token, owner, transfer, now) || !WithdrawalContext(transfer, out _, out _))
            return false;
        var numeric = gameGui.GetAddonByName("InputNumeric").Address;
        if (!RetainerRefreshUiReader.Ready(numeric, out var unit) || unit.AtkValuesCount != 7
            || !Read((nint)unit.AtkValues + 2 * sizeof(AtkValue), out AtkValue min)
            || !Read((nint)unit.AtkValues + 3 * sizeof(AtkValue), out AtkValue max)
            || min.Type != AtkValueType.UInt || max.Type != AtkValueType.UInt
            || transfer.Quantity < min.UInt || transfer.Quantity > max.UInt)
            return false;
        return RetainerCallback(numeric, [new() { Type = AtkValueType.Int, Int = checked((int)transfer.Quantity) }]);
    }

    private bool WithdrawalActionSafe(ulong token, ulong owner, RetainerWithdrawalTransfer transfer, DateTimeOffset now)
    {
        var live = ReadRetainerWithdrawal(token, owner, now);
        return live is not null && live.Slots.Contains(transfer.Source)
            && live.RetainerCount(transfer.Source.Item) == transfer.RetainerBefore
            && live.Counts.GetValueOrDefault(transfer.Source.Item) == transfer.BagBefore
            && WithdrawalCapacity(live, transfer.Source.Item) >= transfer.Quantity;
    }

    public bool RetainerDialogOpen(string name) => framework.IsInFrameworkUpdateThread
        && RetainerRefreshUiReader.Ready(gameGui.GetAddonByName(name).Address, out _);
}
