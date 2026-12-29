using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

using static Aetherfolio.Game.CheckedGameMemory;

namespace Aetherfolio.Game;

internal enum RetainerMarketReadStatus
{
    ContractUnavailable, ContextUnavailable, AgentUnavailable, ContainerUnavailable, ListingMismatch, IdentityChanged,
    ContentsChanging, Ready
}

/// <summary>只在实际出售列表可见时读取；不调用价格/排序函数、不读取字符串指针，不跨帧保存地址。</summary>
internal static unsafe class RetainerMarketReader
{
    private static bool Field<T, V>(string name, int offset) where T : unmanaged where V : unmanaged
    {
        var field = typeof(T).GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        return field?.FieldType == typeof(V) && field.GetCustomAttribute<FieldOffsetAttribute>()?.Value == offset
            && offset + sizeof(V) <= sizeof(T);
    }
    private static bool EntriesLayout()
    {
        var field = typeof(AgentRetainer).GetField("_sellListEntries", BindingFlags.NonPublic | BindingFlags.Instance);
        var type = field?.FieldType;
        return field?.GetCustomAttribute<FieldOffsetAttribute>()?.Value == 0x4B90
            && type?.GetCustomAttribute<InlineArrayAttribute>()?.Length == 20
            && type.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance) is [{ FieldType: var element }]
            && element == typeof(AgentRetainer.SellListEntry) && 0x4B90 + 20 * sizeof(AgentRetainer.SellListEntry) <= sizeof(AgentRetainer);
    }
    internal static readonly bool LayoutVerified = NotebookAgentReader.LayoutVerified
        && typeof(AgentRetainer).IsExplicitLayout && sizeof(AgentRetainer) == 0x68D0
        && typeof(AgentRetainer.SellListEntry).IsExplicitLayout && sizeof(AgentRetainer.SellListEntry) == 0x168
        && Field<AgentRetainer, AgentInterface>("AgentInterface", 0)
        && Field<AgentRetainer, int>(nameof(AgentRetainer.SellListEntryCount), 0x4B88)
        && Field<AgentRetainer, uint>(nameof(AgentRetainer.RetainerSellListAddonId), 0x688C)
        && Field<AgentRetainer.SellListEntry, uint>(nameof(AgentRetainer.SellListEntry.ItemId), 0)
        && Field<AgentRetainer.SellListEntry, int>(nameof(AgentRetainer.SellListEntry.Quantity), 0x70)
        && Field<AgentRetainer.SellListEntry, ushort>(nameof(AgentRetainer.SellListEntry.InventorySlot), 0x148)
        && (int)InventoryType.RetainerMarket == RetainerMarketSnapshot.ContainerId && (int)AgentId.Retainer == 70 && EntriesLayout();
    internal static bool TryRead(nint manager, nint ui, nint addon, InventoryContainerAddress address,
        DateTimeOffset now, out RetainerMarketSnapshot? sample, GameMemoryCopy? copy = null)
        => TryRead(manager, ui, addon, address, now, out sample, out _, copy);

    internal static bool TryRead(nint manager, nint ui, nint addon, InventoryContainerAddress address,
        DateTimeOffset now, out RetainerMarketSnapshot? sample, out RetainerMarketReadStatus status, GameMemoryCopy? copy = null)
    {
        sample = null;
        copy ??= Copy;
        status = RetainerMarketReadStatus.ContractUnavailable;
        if (!LayoutVerified)
            return false;
        if (!State(out var before, out var beforeAgent, out var agentAddress, out var addonId, out status))
            return false;
        var containerAddress = address(RetainerMarketSnapshot.ContainerId);
        status = RetainerMarketReadStatus.ContainerUnavailable;
        if (!InventoryContainerReader.TryRead(containerAddress, RetainerMarketSnapshot.ContainerId, 20, out var slots, copy))
            return false;
        status = RetainerMarketReadStatus.ListingMismatch;
        if (!Matches(beforeAgent, slots))
            return false;
        status = RetainerMarketReadStatus.IdentityChanged;
        if (!State(out var after, out var afterAgent, out var afterAddress, out var afterAddonId, out _)
            || before.ActiveToken != after.ActiveToken || before.ObjectId != after.ObjectId || !before.Roster.SameContents(after.Roster)
            || agentAddress != afterAddress || addonId != afterAddonId)
            return false;
        status = RetainerMarketReadStatus.ContentsChanging;
        if (!Matches(afterAgent, slots) || address(RetainerMarketSnapshot.ContainerId) != containerAddress
            || !InventoryContainerReader.TryRead(containerAddress, RetainerMarketSnapshot.ContainerId, 20, out var verify, copy)
            || !slots.SequenceEqual(verify))
            return false;
        status = RetainerMarketReadStatus.IdentityChanged;
        if (!State(out var final, out var finalAgent, out var finalAddress, out var finalAddonId, out _)
            || final.ActiveToken != before.ActiveToken || final.ObjectId != before.ObjectId || !before.Roster.SameContents(final.Roster)
            || finalAddress != agentAddress || finalAddonId != addonId || !Matches(finalAgent, slots))
            return false;
        sample = new(before.ActiveToken, now, slots);
        status = RetainerMarketReadStatus.Ready;
        return true;

        bool State(out RetainerObservation observation, out AgentRetainer agent, out nint agentAt, out ushort id,
            out RetainerMarketReadStatus failure)
        {
            observation = null!;
            agent = default;
            agentAt = 0;
            id = 0;
            failure = RetainerMarketReadStatus.ContextUnavailable;
            if (!Read(addon, out AtkUnitBase window, copy) || !window.IsVisible || window.Id == 0
                || !RetainerInventoryReader.TryObserve(manager, ui, false, now, out var context, copy) || context!.ActiveToken == 0)
                return false;
            var module = ui + 0xD2690 + 0x12428;
            failure = RetainerMarketReadStatus.AgentUnavailable;
            if (!Read(module + 8, out nint owner, copy) || owner != ui || !Read(module + 0x10, out byte ready, copy) || ready != 1
                || !Read(module + 0x20 + 70 * sizeof(nint), out agentAt, copy) || !Read(agentAt, out agent, copy)
                || (nint)agent.AgentInterface.UIModuleInterface != ui || agent.RetainerSellListAddonId != window.Id
                || agent.SellListEntryCount is < 0 or > 20)
                return false;
            // 名单MarketItemCount是汇总信息，可能晚于撤单/上架更新；当前列表与20槽逐条对账才是依据。
            // 雇员归属仍由TryObserve的名单、选中ID、ItemOrder活动ID及前后身份一致共同核验。
            observation = context;
            id = window.Id;
            failure = RetainerMarketReadStatus.Ready;
            return true;
        }
    }
    private static bool Matches(AgentRetainer agent, IReadOnlyList<StorageSlot> slots)
    {
        if (slots.Count(x => x.Item is not null) != agent.SellListEntryCount)
            return false;
        var seen = new HashSet<int>();
        for (var i = 0; i < agent.SellListEntryCount; i++)
        {
            var entry = agent.SellListEntries[i];
            if (entry.InventorySlot >= 20 || !seen.Add(entry.InventorySlot))
                return false;
            var slot = slots[entry.InventorySlot];
            if (slot.Item is not { } key || slot.Excluded || entry.Quantity != slot.Quantity
                || entry.ItemId != key.ItemId && !(key.IsHQ && entry.ItemId == key.ItemId + 1_000_000))
                return false;
        }
        return true;
    }
}
