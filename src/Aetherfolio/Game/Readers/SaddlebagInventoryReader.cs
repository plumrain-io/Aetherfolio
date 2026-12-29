using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Component.GUI;

using static Aetherfolio.Game.CheckedGameMemory;

namespace Aetherfolio.Game;

internal enum SaddlebagReadStatus
{
    ContextUnavailable, ContainerUnavailable, ContentsChanging, Ready
}

internal static unsafe class SaddlebagInventoryReader
{
    internal static bool TryRead(nint ui, nint addon, SaddlebagGroup group, InventoryContainerAddress address,
        DateTimeOffset now, out SaddlebagSnapshot? sample, out SaddlebagReadStatus status, GameMemoryCopy? copy = null,
        bool allowHidden = false)
    {
        sample = null;
        status = SaddlebagReadStatus.ContextUnavailable;
        copy ??= Copy;
        if (!allowHidden && !Visible(addon, copy))
            return false;
        status = SaddlebagReadStatus.ContainerUnavailable;
        if (!Bags(group, address, out var bags, copy))
            return false;
        InventorySlotAddress[]? order = TryOrder(ui, group, out var mapping, copy) ? mapping : null;
        status = SaddlebagReadStatus.ContentsChanging;
        if (!Bags(group, address, out var verify, copy)
            || !bags.Zip(verify).All(x => x.First.Slots.SequenceEqual(x.Second.Slots)))
            return false;
        if (order is not null && (!TryOrder(ui, group, out var final, copy) || !order.SequenceEqual(final)))
            order = null;
        // 可见性只从受检复制后的本地结构读取，绝不对游戏指针调用属性/虚函数。
        if (!allowHidden && !Visible(addon, copy))
        {
            status = SaddlebagReadStatus.ContextUnavailable;
            return false;
        }
        sample = new(group, now, bags, order, afterClose: allowHidden);
        status = SaddlebagReadStatus.Ready;
        return true;
    }
    internal static bool Visible(nint addon, GameMemoryCopy? copy = null)
        => Read(addon, out AtkUnitBase local, copy ?? Copy) && local.IsVisible;
    private static bool Bags(SaddlebagGroup group, InventoryContainerAddress address, out StorageContainer[] bags, GameMemoryCopy copy)
    {
        var first = SaddlebagSnapshot.FirstContainer(group);
        bags = new StorageContainer[2];
        for (var page = 0; page < 2; page++)
        {
            var type = first + (uint)page;
            if (!InventoryContainerReader.TryRead(address(type), type, 35, out var slots, copy))
                return false;
            bags[page] = new("saddlebag", 0, type, 35, DataQuality.Stale, true, SlotPositionKind.Storage, slots);
        }
        return true;
    }
    internal static bool TryOrder(nint ui, SaddlebagGroup group, out InventorySlotAddress[] order, GameMemoryCopy? copy = null)
    {
        order = [];
        copy ??= Copy;
        if (!InventoryOrderReader.TryModule(ui, out _, out var module, copy))
            return false;
        var pointer = group == SaddlebagGroup.Normal ? (nint)module.SaddleBagSorter : (nint)module.PremiumSaddleBagSorter;
        if (!InventoryOrderReader.TrySorter(pointer, (InventoryType)SaddlebagSnapshot.FirstContainer(group), 2, 35, out var mapping, copy)
            || !InventoryOrderReader.TryModule(ui, out _, out var after, copy)
            || pointer != (group == SaddlebagGroup.Normal ? (nint)after.SaddleBagSorter : (nint)after.PremiumSaddleBagSorter))
            return false;
        order = mapping;
        return true;
    }
}

/// <summary>只记当前角色每组最近可见成功读取的时间，不保存原生地址或库存内容。</summary>
internal sealed class SaddlebagReadContext
{
    internal static readonly TimeSpan ClosingReadPeriod = TimeSpan.FromSeconds(8);
    private readonly DateTimeOffset?[] visibleSamples = new DateTimeOffset?[2];
    private ulong owner;

    public bool CanReadClosed(SaddlebagGroup group, ulong currentOwner, DateTimeOffset now)
    {
        if (currentOwner == 0 || currentOwner != owner || visibleSamples[(int)group] is not { } observed)
            return false;
        return now >= observed && now - observed < ClosingReadPeriod;
    }

    public void ObserveVisible(SaddlebagGroup group, ulong currentOwner, DateTimeOffset now)
    {
        if (currentOwner == 0)
        {
            Reset();
            return;
        }
        if (owner != currentOwner)
            Reset();
        owner = currentOwner;
        visibleSamples[(int)group] = now;
    }

    public void Forget(SaddlebagGroup group) => visibleSamples[(int)group] = null;

    public void Reset()
    {
        owner = 0;
        Array.Clear(visibleSamples);
    }
}
