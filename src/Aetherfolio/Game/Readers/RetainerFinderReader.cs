using System.Reflection;
using System.Runtime.InteropServices;

using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.STD.ContainerInterface;

using static Aetherfolio.Game.CheckedGameMemory;

namespace Aetherfolio.Game;

/// <summary>按雇员键读取游戏自身的查询缓存，不依赖当前活动雇员，不执行查询/网络请求或原生容器枚举器。</summary>
internal static unsafe class RetainerFinderReader
{
    internal enum ReadStatus
    {
        Ready,
        InvalidOwners,
        ModuleUnavailable,
        ModuleUnreadable,
        UpdatedOwnersUnreadable,
        UpdatedOwnersInvalid,
        InventoryTreeInvalid,
        InventoryEntryUnreadable,
        InventoryDataUnreadable,
        InventoryDataInvalid,
        ModuleChanged,
        CopiedDataChanged
    }

    internal static bool TryRead(nint ui, IReadOnlyList<RetainerRosterEntry> owners, DateTimeOffset now,
        out RetainerSnapshot[] samples, GameMemoryCopy? copy = null)
        => TryRead(ui, owners, now, out samples, out _, copy);

    internal static bool TryRead(nint ui, IReadOnlyList<RetainerRosterEntry> owners, DateTimeOffset now,
        out RetainerSnapshot[] samples, out ReadStatus status, GameMemoryCopy? copy = null,
        IDictionary<ulong, uint[]>? equipment = null)
    {
        samples = [];
        status = ReadStatus.ModuleUnavailable;
        copy ??= Copy;
        if (owners.Count > 10 || owners.Any(x => x.Token == 0) || owners.Select(x => x.Token).Distinct().Count() != owners.Count)
        {
            status = ReadStatus.InvalidOwners;
            return false;
        }
        var field = typeof(UIModule).GetField("ItemFinderModule", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var offset = field?.GetCustomAttribute<FieldOffsetAttribute>()?.Value;
        if (field?.FieldType != typeof(ItemFinderModule) || offset is null or < 0 || offset > sizeof(UIModule) - sizeof(ItemFinderModule)
            || (nuint)ui < 0x10000 || (nuint)ui > 0x7FFFFFFFFFFF - (nuint)sizeof(UIModule))
            return false;
        var address = ui + offset.Value;
        if (!Read(address, out ItemFinderModule module, copy))
        {
            status = ReadStatus.ModuleUnreadable;
            return false;
        }
        var copied = new Dictionary<nint, byte[]>();
        status = CurrentOwners(module, copied, copy, out var current);
        if (status != ReadStatus.Ready)
        {
            return false;
        }
        var result = new List<RetainerSnapshot>();
        var equipmentRows = equipment is null ? null : new Dictionary<ulong, uint[]>();
        var dataPointers = new Dictionary<nint, ulong>();
        ReadStatus? rejection = null;
        // UpdatedRetainerIds只表示本次会话是否召唤过，不决定/isearch数量是否可用。
        // 按当前角色的雇员键读取游戏已有数据；空树/缺键继续保持未读取。
        foreach (var owner in owners)
        {
            status = Find(module, owner.Token, copied, copy, out var pointer);
            if (status != ReadStatus.Ready)
            {
                return false;
            }
            if (pointer == 0)
                continue; // 名单成员不等于游戏已经建立该雇员的查询数据。
            // 结构/指针别名异常仍整批拒绝；独立载荷损坏只剔除对应键。
            if (!dataPointers.TryAdd(pointer, owner.Token) || copied.ContainsKey(pointer))
            {
                status = ReadStatus.InventoryTreeInvalid;
                return false;
            }
            if (!Read(pointer, out ItemFinderRetainerInventory local, copy))
            {
                rejection = ReadStatus.InventoryDataUnreadable;
                continue;
            }
            copied[pointer] = Bytes(local);
            if (!Decode(local, owner, now, out var sample))
            {
                rejection = ReadStatus.InventoryDataInvalid;
                continue;
            }
            result.Add(sample!);
            // 装备对账仍仅接受本会话访问过的雇员，不扩大共享现场容器的归属凭据。
            if (equipmentRows is not null && current.Contains(owner.Token))
                equipmentRows[owner.Token] = local.EquippedItemIds.ToArray();
        }
        if (!Read(address, out ItemFinderModule after, copy))
        {
            status = ReadStatus.ModuleUnreadable;
            return false;
        }
        if (module.UpdatedRetainerIds.WithOps.Head != after.UpdatedRetainerIds.WithOps.Head || module.UpdatedRetainerIds.WithOps.Size != after.UpdatedRetainerIds.WithOps.Size
            || module.RetainerInventories.WithOps.Tree.Head != after.RetainerInventories.WithOps.Tree.Head
            || module.RetainerInventories.WithOps.Tree.LongCount != after.RetainerInventories.WithOps.Tree.LongCount)
        {
            status = ReadStatus.ModuleChanged;
            return false;
        }
        foreach (var (pointer, bytes) in copied)
        {
            var verify = new byte[bytes.Length];
            if (!copy(pointer, verify) || !bytes.AsSpan().SequenceEqual(verify))
            {
                if (!dataPointers.TryGetValue(pointer, out var token))
                {
                    status = ReadStatus.CopiedDataChanged;
                    return false;
                }
                result.RemoveAll(x => x.Token == token);
                equipmentRows?.Remove(token);
                rejection = ReadStatus.CopiedDataChanged;
            }
        }
        if (result.Count == 0 && rejection.HasValue)
        {
            status = rejection.Value;
            return false;
        }
        samples = result.ToArray();
        if (equipmentRows is not null)
            foreach (var row in equipmentRows)
                equipment![row.Key] = row.Value;
        status = rejection ?? ReadStatus.Ready;
        return true;
    }
    private static ReadStatus CurrentOwners(ItemFinderModule module, Dictionary<nint, byte[]> copied,
        GameMemoryCopy copy, out HashSet<ulong> owners)
    {
        owners = [];
        var list = module.UpdatedRetainerIds.WithOps;
        if (list.Size > 10)
            return ReadStatus.UpdatedOwnersInvalid;
        if (list.Head == null)
            return list.Size == 0 ? ReadStatus.Ready : ReadStatus.UpdatedOwnersInvalid;
        if (!Read((nint)list.Head, out IStdList<ulong>.Node head, copy))
            return ReadStatus.UpdatedOwnersUnreadable;
        copied[(nint)list.Head] = Bytes(head);
        var pointer = head.Next;
        var previous = list.Head;
        for (ulong i = 0; i < list.Size; i++)
        {
            if (pointer == list.Head || copied.ContainsKey((nint)pointer)
                )
                return ReadStatus.UpdatedOwnersInvalid;
            if (!Read((nint)pointer, out IStdList<ulong>.Node node, copy))
                return ReadStatus.UpdatedOwnersUnreadable;
            if (node.Previous != previous || node.Value == 0 || !owners.Add(node.Value))
                return ReadStatus.UpdatedOwnersInvalid;
            copied[(nint)pointer] = Bytes(node);
            previous = pointer;
            pointer = node.Next;
        }
        return pointer == list.Head && head.Previous == previous
            ? ReadStatus.Ready
            : ReadStatus.UpdatedOwnersInvalid;
    }
    private static ReadStatus Find(ItemFinderModule module, ulong token, Dictionary<nint, byte[]> copied,
        GameMemoryCopy copy, out nint value)
    {
        value = 0;
        var head = module.RetainerInventories.WithOps.Tree.Head;
        var count = module.RetainerInventories.WithOps.Tree.LongCount;
        if (count is < 0 or > 10)
            return ReadStatus.InventoryTreeInvalid;
        if (count == 0)
            return ReadStatus.Ready;
        if (!ReadPointer(head, out var sentinel, copy))
            return ReadStatus.InventoryEntryUnreadable;
        if (!sentinel._Isnil)
            return ReadStatus.InventoryTreeInvalid;
        var sentinelBytes = Bytes(sentinel);
        if (copied.TryGetValue((nint)head, out var priorSentinel) && !priorSentinel.AsSpan().SequenceEqual(sentinelBytes))
            return ReadStatus.CopiedDataChanged;
        copied[(nint)head] = sentinelBytes;
        var pointer = sentinel._Parent;
        var parent = head;
        var seen = new HashSet<nint>();
        ulong lower = 0, upper = ulong.MaxValue;
        for (var depth = 0L; depth < count; depth++)
        {
            if (pointer == head)
                return ReadStatus.Ready;
            if (!seen.Add((nint)pointer))
                return ReadStatus.InventoryTreeInvalid;
            if (!ReadPointer(pointer, out var node, copy))
                return ReadStatus.InventoryEntryUnreadable;
            if (node._Isnil || node._Parent != parent || node._Myval.Item1 <= lower || node._Myval.Item1 >= upper)
                return ReadStatus.InventoryTreeInvalid;
            var bytes = Bytes(node);
            if (copied.TryGetValue((nint)pointer, out var previous) && !previous.AsSpan().SequenceEqual(bytes))
                return ReadStatus.CopiedDataChanged;
            copied[(nint)pointer] = bytes;
            var key = node._Myval.Item1;
            if (key == token)
            {
                value = (nint)node._Myval.Item2.Value;
                return ReadStatus.Ready;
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
        return pointer == head ? ReadStatus.Ready : ReadStatus.InventoryTreeInvalid;
    }
    private static bool Decode(ItemFinderRetainerInventory local, RetainerRosterEntry owner, DateTimeOffset now, out RetainerSnapshot? sample)
    {
        sample = null;
        var counts = new Dictionary<(ItemKey Item, bool Excluded), long>();
        for (var i = 0; i < 175; i++)
        {
            var raw = local.ItemIds[i];
            var quantity = local.ItemCount[i];
            if (raw == 0 && quantity == 0)
                continue;
            if (raw == 0 || quantity == 0 || raw >= 2_000_000)
                return false;
            // 与宿主ItemUtil的RawId编码一致；收藏品独立排除，不抵扣/混入NQ。
            var hq = raw >= 1_000_000;
            var excluded = !hq && raw >= 500_000;
            var id = raw - (hq ? 1_000_000u : excluded ? 500_000u : 0u);
            if (id == 0)
                return false;
            var key = (new ItemKey(id, hq), excluded);
            counts[key] = checked(counts.GetValueOrDefault(key) + quantity);
        }
        // 查询缓存的175项不是经核实的游戏格位。按身份汇总，仅索引数量，不编造页/格。
        var slots = counts.OrderBy(x => x.Key.Item.ItemId).ThenBy(x => x.Key.Item.IsHQ).ThenBy(x => x.Key.Excluded)
            .Select((x, i) => new StorageSlot(i, x.Key.Item, x.Value, x.Key.Excluded)).ToList();
        while (slots.Count < 175)
            slots.Add(new(slots.Count, null, 0));
        var crystals = Enumerable.Range(0, 18).Select(i => new StorageSlot(i,
            local.CrystalQuantities[i] == 0 ? null : new ItemKey((uint)(i + 2)), local.CrystalQuantities[i])).ToArray();
        sample = new(owner.Token, now,
        [
            new("retainer", 0, 12999, 175, DataQuality.Stale, true, SlotPositionKind.Unknown, slots),
            new("retainer", 0, 12001, 18, DataQuality.Stale, true, SlotPositionKind.Unknown, crystals)
        ], name: owner.Name);
        return true;
    }
    private static bool ReadPointer<T>(T* pointer, out T value, GameMemoryCopy copy) where T : unmanaged => Read((nint)pointer, out value, copy);
    private static byte[] Bytes<T>(T value) where T : unmanaged => MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1)).ToArray();
}
