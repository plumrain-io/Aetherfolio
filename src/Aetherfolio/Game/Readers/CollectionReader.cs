using System.Runtime.InteropServices;

using FFXIVClientStructs.FFXIV.Client.Game.UI;

using Gear = FFXIVClientStructs.FFXIV.Client.UI.Misc.RaptureGearsetModule;

namespace Aetherfolio.Game;

internal static unsafe class CollectionReader
{
    // 只把向量完整复制用于稳定性检查；绝不按猜测的位序解释收录。
    private const int MinimumBytes = (5048 + 7) / 8;
    internal static bool TryCabinet(nint address, ReadOnlySpan<uint> rows, HashSet<uint> items,
        Func<uint, bool> lookup, out byte[] image, GameMemoryCopy? copy = null)
    {
        image = [];
        copy ??= CheckedGameMemory.Copy;
        if (address == 0 || !CheckedGameMemory.Read(address, out Cabinet before, copy)
            || before.State != Cabinet.CabinetState.Loaded)
            return false;
        var vector = before.UnlockedItems;
        var size = (nuint)vector.Last - (nuint)vector.First;
        if (size is < MinimumBytes or > 4096 || (nuint)vector.First < 0x10000 || (nuint)vector.End < (nuint)vector.Last)
            return false;
        var data = new byte[(int)size];
        if (!copy((nint)vector.First, data))
            return false;
        foreach (var row in rows)
        {
            if (row >= 5048)
                return false;
            if (lookup(row))
                items.Add(row);
        }
        Span<byte> check = stackalloc byte[data.Length];
        if (!copy((nint)vector.First, check) || !check.SequenceEqual(data)
            || !CheckedGameMemory.Read(address, out Cabinet after, copy)
            || after.State != before.State || after.UnlockedItems.First != vector.First
            || after.UnlockedItems.Last != vector.Last || after.UnlockedItems.End != vector.End)
            return false;
        image = data;
        return true;
    }

    // 不调用套装函数、不读取或保留套装名称。双读只比较登记物品与有效条目。
    internal static bool TryGear(nint ui, ulong owner, out HashSet<uint> ids, GameMemoryCopy? copy = null)
    {
        ids = [];
        if (owner == 0 || (nuint)ui < 0x10000 || (nuint)ui > 0x7FFFFFFFFFFF - 0xFFB90)
            return false;
        copy ??= CheckedGameMemory.Copy;
        var address = ui + NativeCollectionCompatibility.GearOffset;
        bool SameOwner() => CheckedGameMemory.Read(address + 8, out ulong current, copy) && current == owner
            && CheckedGameMemory.Read(address + 0x48, out nint module, copy) && module == ui;
        if (!SameOwner())
            return false;
        var sample = new uint[1400];
        Span<Gear.GearsetItem> items = stackalloc Gear.GearsetItem[14];
        for (var pass = 0; pass < 2; pass++)
        {
            for (var i = 0; i < 100; i++)
            {
                var entry = address + 0x50 + i * sizeof(Gear.GearsetEntry);
                if (!CheckedGameMemory.Read(entry + 0x37, out byte flags, copy))
                    return false;
                if ((flags & (byte)Gear.GearsetFlag.Exists) == 0)
                {
                    if (pass == 1 && sample.AsSpan(i * 14, 14).ContainsAnyExcept(0u))
                        return false;
                    continue;
                }
                if (!CheckedGameMemory.Read(entry, out byte index, copy) || index != i)
                    return false;
                if (!copy(entry + 0x38, MemoryMarshal.AsBytes(items)))
                    return false;
                for (var j = 0; j < items.Length; j++)
                {
                    var id = items[j].ItemId;
                    if (pass == 0)
                        sample[i * 14 + j] = id;
                    else if (sample[i * 14 + j] != id)
                        return false;
                }
            }
            if (!SameOwner())
                return false;
        }
        foreach (var id in sample)
        {
            // 只作同名物品类型提示；不将投影外观、品质或某个实例当成登记关系。
            var item = id is > 1_000_000 and < 1_500_000 ? id - 1_000_000 : id;
            if (item is > 0 and < 500_000)
                ids.Add(item);
        }
        return true;
    }
}
