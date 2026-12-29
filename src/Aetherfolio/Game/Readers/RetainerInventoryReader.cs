using System.Runtime.InteropServices;
using System.Text;

using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

using static Aetherfolio.Game.CheckedGameMemory;

namespace Aetherfolio.Game;

internal delegate nint InventoryContainerAddress(uint container);
internal enum RetainerReadStatus
{
    ContextUnavailable, ContainerUnavailable, ContentsChanging, IdentityChanged, Ready
}
internal readonly record struct RetainerReadDiagnostic(uint Container, InventoryContainerReadStatus Status, bool Verification);

/// <summary>只读已加载的当前雇员。所有地址只存在本次调用，受检复制，不调用名单/排序虚函数。</summary>
internal static unsafe class RetainerInventoryReader
{
    private static readonly UTF8Encoding NameEncoding = new(false, true);
    private static readonly bool DisplayOrderSupported =
        NativeRetainerCompatibility.SupportsDisplayOrder(typeof(RetainerManager));

    private static readonly bool MarketCountsSupported =
        NativeRetainerCompatibility.SupportsMarketCounts(typeof(RetainerManager));

    internal static bool TryObserve(nint manager, nint ui, bool atList, DateTimeOffset now,
        out RetainerObservation? observation, GameMemoryCopy? copy = null)
    {
        observation = null;
        copy ??= Copy;
        if (!Read(manager, out RetainerManager before, copy) || !before.IsReady)
            return false;
        var entries = Entries(before);
        if (entries is null)
            return false;
        var active = InventoryOrderReader.TryModule(ui, out _, out var module, copy) ? module.ActiveRetainerId : 0;
        if (!Read(manager, out RetainerManager after, copy) || !after.IsReady
            || before.LastSelectedRetainerId != after.LastSelectedRetainerId || before.RetainerObjectId != after.RetainerObjectId
            || Entries(after) is not { } verify || !entries.SequenceEqual(verify))
            return false;
        var finalActive = InventoryOrderReader.TryModule(ui, out _, out var final, copy) ? final.ActiveRetainerId : 0;
        if (active != finalActive)
            return false;
        // 返回名单立即结束访问，即使宿主暂留上位雇员的ActiveId/loaded容器。
        if (atList || active != after.LastSelectedRetainerId || !entries.Any(x => x.Token == active))
            active = 0;
        // 名单行按 Token 而非 UI 序号关联。活动访问时仅记录对应的汇总值用于识别滞后，
        // 不把变化中的汇总计数纳入身份相等判断，否则会拒收更新更快的真实出售列表。
        Dictionary<ulong, int>? counts = null;
        if (MarketCountsSupported && (atList || active != 0))
        {
            for (var i = 0; i < after.Retainers.Length; i++)
            {
                var a = before.Retainers[i];
                var b = after.Retainers[i];
                if (b.RetainerId == 0 || !atList && b.RetainerId != active || a.RetainerId != b.RetainerId
                    || !a.Available || !b.Available || a.MarketItemCount != b.MarketItemCount
                    || b.MarketItemCount > RetainerMarketSnapshot.Capacity)
                    continue;
                (counts ??= [])[b.RetainerId] = b.MarketItemCount;
            }
        }
        observation = new(new(now, entries), active, after.RetainerObjectId, atList, counts?.AsReadOnly());
        return true;
    }
    private static RetainerRosterEntry[]? Entries(RetainerManager local)
    {
        var entries = new List<RetainerRosterEntry>(10);
        Span<int> entryIndices = stackalloc int[10];
        entryIndices.Fill(-1);
        for (var slot = 0; slot < local.Retainers.Length; slot++)
        {
            var entry = local.Retainers[slot];
            if (entry.RetainerId == 0)
                continue;
            if (entries.Any(x => x.Token == entry.RetainerId))
                return null;
            entryIndices[slot] = entries.Count;
            // 两个标量已包含在原有整份受检复制中；不增加原生调用或新的地址读取。
            entries.Add(new(entry.RetainerId, DecodeName(entry.Name), RetainerProfession.FromObserved(entry.ClassJob, entry.Level)));
        }

        Span<int> order = stackalloc int[10];
        if (!DisplayOrderSupported || !TryDisplayOrder(local.DisplayOrder, entryIndices, entries.Count, order))
            return entries.ToArray();

        var sorted = new RetainerRosterEntry[entries.Count];
        for (var i = 0; i < sorted.Length; i++)
            sorted[i] = entries[order[i]];
        return sorted;
    }

    private static bool TryDisplayOrder(ReadOnlySpan<byte> displayOrder, ReadOnlySpan<int> entryIndices,
        int count, Span<int> order)
    {
        if (count == 0)
            return true;
        Span<bool> seen = stackalloc bool[10];
        seen.Clear();
        var matched = 0;
        foreach (var slot in displayOrder)
        {
            if (slot >= entryIndices.Length)
                return false;
            var index = entryIndices[slot];
            if (index < 0)
                continue;
            if (seen[slot])
                return false;
            seen[slot] = true;
            order[matched++] = index;
            // 只接受覆盖全部有效成员的顺序；未使用的尾部字节不构成新雇员。
            // 不完整/重复/越界时整份退回存储顺序，不能丢掉成员或阻塞库存。
            if (matched == count)
                return true;
        }
        return false;
    }

    internal static bool TryRead(nint manager, nint ui, InventoryContainerAddress containerAddress, DateTimeOffset now,
        out RetainerSnapshot? sample, out RetainerReadStatus status, out RetainerReadDiagnostic? diagnostic, GameMemoryCopy? copy = null)
    {
        sample = null;
        diagnostic = null;
        status = RetainerReadStatus.ContextUnavailable;
        copy ??= Copy;
        if (!TryContext(manager, ui, out var token, out var name, copy))
            return false;
        status = RetainerReadStatus.ContainerUnavailable;
        if (!ReadBags(containerAddress, out var bags, out diagnostic, false, copy))
            return false;
        InventorySlotAddress[]? order = TryOrder(ui, token, out var mapping, copy) ? mapping : null;
        // 各页独立稳定还不够：一次跨页移动也不能生成重复/丢失物品的拼接快照。
        status = RetainerReadStatus.ContentsChanging;
        if (!ReadBags(containerAddress, out var verify, out diagnostic, true, copy)
            || !bags.Zip(verify).All(x => x.First.Slots.SequenceEqual(x.Second.Slots)))
            return false;
        status = RetainerReadStatus.IdentityChanged;
        if (!TryContext(manager, ui, out var after, out var afterName, copy) || after != token || afterName != name)
            return false;
        // 排序也须覆盖整次多页读取；变动仅撤销位置映射，保留已核实数量。
        if (order is not null && (!TryOrder(ui, token, out var finalOrder, copy) || !order.SequenceEqual(finalOrder)))
            order = null;
        if (!TryContext(manager, ui, out after, out afterName, copy) || after != token || afterName != name)
            return false;
        sample = new(token, now, bags, order, name);
        status = RetainerReadStatus.Ready;
        return true;
    }
    private static bool ReadBags(InventoryContainerAddress address, out StorageContainer[] bags,
        out RetainerReadDiagnostic? diagnostic, bool verification, GameMemoryCopy copy)
    {
        bags = new StorageContainer[8];
        diagnostic = null;
        for (var page = 0; page < 8; page++)
        {
            var type = page == 7 ? 12001u : (uint)(10000 + page);
            var capacity = page == 7 ? 18 : 25;
            if (!InventoryContainerReader.TryRead(address(type), type, capacity, out var slots, out var status, copy))
            {
                diagnostic = new(type, status, verification);
                return false;
            }
            bags[page] = new("retainer", 0, type, capacity, DataQuality.Stale, true, SlotPositionKind.Storage, slots);
        }
        return true;
    }
    private static bool TryContext(nint manager, nint ui, out ulong token, out string? name, GameMemoryCopy copy)
    {
        token = 0;
        name = null;
        if (!Read(manager, out RetainerManager roster, copy) || !roster.IsReady
            || !InventoryOrderReader.TryModule(ui, out _, out var module, copy) || module.ActiveRetainerId == 0
            || module.ActiveRetainerId != roster.LastSelectedRetainerId)
            return false;
        var selected = module.ActiveRetainerId;
        var tokens = new HashSet<ulong>();
        foreach (var entry in roster.Retainers)
        {
            if (entry.RetainerId == 0)
                continue;
            if (!tokens.Add(entry.RetainerId))
                return false;
            // entry来自已受检复制的整份名单；只解码本地32字节，不追踪任何游戏指针。
            if (entry.RetainerId == selected)
                name = DecodeName(entry.Name);
        }
        if (!tokens.Contains(selected))
            return false;
        token = selected;
        return true;
    }
    private static string? DecodeName(ReadOnlySpan<byte> bytes)
    {
        var end = bytes.IndexOf((byte)0);
        if (end <= 0)
            return null;
        try
        {
            var name = NameEncoding.GetString(bytes[..end]);
            return string.IsNullOrWhiteSpace(name) || name.Any(char.IsControl) ? null : name;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }
    internal static bool TryOrder(nint ui, ulong token, out InventorySlotAddress[] order, GameMemoryCopy? copy = null)
    {
        order = [];
        copy ??= Copy;
        if (!InventoryOrderReader.TryModule(ui, out var moduleAddress, out var module, copy) || module.ActiveRetainerId != token
            || !FindSorter(module, token, out var sorter, out var copied, copy)
            || !InventoryOrderReader.TrySorter(sorter, InventoryType.RetainerPage1, 7, 25, out var result, copy))
            return false;
        if (!Read(moduleAddress, out ItemOrderModule after, copy) || after.ActiveRetainerId != token
            || after.RetainerSorter.WithOps.Tree.Head != module.RetainerSorter.WithOps.Tree.Head || after.RetainerSorter.WithOps.Tree.LongCount != module.RetainerSorter.WithOps.Tree.LongCount)
            return false;
        foreach (var (address, bytes) in copied)
        {
            var verify = new byte[bytes.Length];
            if (!copy(address, verify) || !bytes.AsSpan().SequenceEqual(verify))
                return false;
        }
        order = result;
        return true;
    }
    private static bool FindSorter(ItemOrderModule module, ulong token, out nint sorter,
        out Dictionary<nint, byte[]> copied, GameMemoryCopy copy)
    {
        sorter = 0;
        copied = [];
        // 使用安装版实际泛型Node布局，绝不调用StdMap枚举器/索引器或原生GetActiveRetainerSorter。
        var head = module.RetainerSorter.WithOps.Tree.Head;
        var count = module.RetainerSorter.WithOps.Tree.LongCount;
        if (count is < 1 or > 10 || !ReadPointer(head, out var sentinel, copy) || !sentinel._Isnil)
            return false;
        copied.Add((nint)head, Bytes(sentinel));
        var pointer = sentinel._Parent;
        var parent = head;
        ulong lower = 0, upper = ulong.MaxValue;
        for (var depth = 0; depth < count; depth++)
        {
            if (pointer == head || copied.ContainsKey((nint)pointer) || !ReadPointer(pointer, out var node, copy)
                || node._Isnil || node._Parent != parent || node._Myval.Item1 <= lower || node._Myval.Item1 >= upper)
                return false;
            copied.Add((nint)pointer, Bytes(node));
            var key = node._Myval.Item1;
            if (key == token)
            {
                sorter = (nint)node._Myval.Item2.Value;
                return sorter != 0;
            }
            parent = pointer;
            if (token < key)
            {
                upper = key;
                pointer = node._Left;
            }
            else
            {
                lower = key;
                pointer = node._Right;
            }
        }
        return false;
    }
    private static bool ReadPointer<T>(T* pointer, out T value, GameMemoryCopy copy) where T : unmanaged => Read((nint)pointer, out value, copy);
    private static byte[] Bytes<T>(T value) where T : unmanaged => MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1)).ToArray();
}
