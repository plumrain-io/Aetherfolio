using System.Text;

using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

using static Aetherfolio.Game.CheckedGameMemory;

namespace Aetherfolio.Game;

internal sealed record RetainerListChoice(ulong Token, int Index, bool Enabled);
internal readonly record struct RetainerMenuSelection(int Inventory, int Leave);

/// <summary>只在当前调用复制UI值、限定长度文本并二次核对，不保留原生地址。</summary>
internal static unsafe class RetainerRefreshUiReader
{
    private static readonly UTF8Encoding TextEncoding = new(false, true);
    internal static bool Ready(nint address, out AtkUnitBase unit, GameMemoryCopy? copy = null)
        => Read(address, out unit, copy) && unit.IsVisible && unit.IsReady && unit.Id != 0;

    internal static bool Choices(nint address, IReadOnlyList<RetainerRosterEntry> roster,
        out RetainerListChoice[] choices, GameMemoryCopy? copy = null)
    {
        choices = [];
        if (roster.Count is < 1 or > 10 || roster.Any(x => string.IsNullOrEmpty(x.Name))
            || roster.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() != roster.Count
            || !Ready(address, out var before, copy) || before.AtkValuesCount < 103 || before.AtkValuesCount > 256)
            return false;
        var rows = new List<RetainerListChoice>(10);
        for (var i = 0; i < 10; i++)
        {
            var nameAddress = (nint)before.AtkValues + (3 + i * 10) * sizeof(AtkValue);
            if (!Read(nameAddress, out AtkValue nameValue, copy))
                return false;
            if (nameValue.Type is AtkValueType.Undefined or AtkValueType.Null)
                continue;
            if (!StringValue(nameValue, out var name, copy))
                return false;
            if (name.Length == 0)
                continue;
            var matching = roster.SingleOrDefault(x => x.Name == name);
            if (matching is null || rows.Any(x => x.Token == matching.Token)
                || !Read((nint)before.AtkValues + (11 + i * 10) * sizeof(AtkValue), out AtkValue enabled, copy)
                || enabled.Type != AtkValueType.Bool
                || !Read(nameAddress, out AtkValue verify, copy) || verify.Type != nameValue.Type
                || verify.String.Value != nameValue.String.Value || !StringValue(verify, out var verifyName, copy) || name != verifyName)
                return false;
            rows.Add(new(matching.Token, i, enabled.Bool));
        }
        if (rows.Count != roster.Count || !Ready(address, out var after, copy)
            || after.Id != before.Id || after.AtkValues != before.AtkValues || after.AtkValuesCount != before.AtkValuesCount)
            return false;
        foreach (var row in rows)
            if (!Read((nint)after.AtkValues + (3 + row.Index * 10) * sizeof(AtkValue), out AtkValue name, copy)
                || !StringValue(name, out var currentName, copy) || roster.Single(x => x.Token == row.Token).Name != currentName
                || !Read((nint)after.AtkValues + (11 + row.Index * 10) * sizeof(AtkValue), out AtkValue enabled, copy)
                || enabled.Type != AtkValueType.Bool || enabled.Bool != row.Enabled)
                return false;
        choices = rows.ToArray();
        return true;
    }

    internal static bool Menu(nint address, RetainerMenuLabel? inventory, RetainerMenuLabel? leave,
        out RetainerMenuSelection selection, GameMemoryCopy? copy = null)
    {
        selection = default;
        if (inventory is null || leave is null || !Ready(address, out var unit, copy)
            || !Read(address + 0x238, out PopupMenu before, copy) || before.EntryCount is < 1 or > 32)
            return false;

        var inventoryIndex = -1;
        var leaveIndex = -1;
        var entries = new byte[before.EntryCount][];
        var pointers = new nint[before.EntryCount];
        Span<byte> bytes = stackalloc byte[512];
        for (var i = 0; i < before.EntryCount; i++)
        {
            if (!Read((nint)before.EntryNames + i * sizeof(nint), out nint pointer, copy)
                || !ReadBytes(pointer, bytes, out var length, copy)
                || !RetainerMenuLabel.VisibleText(bytes[..length], out var entry))
                return false;
            if (inventory.Matches(entry))
            {
                if (inventoryIndex >= 0)
                    return false;
                inventoryIndex = i;
            }
            if (leave.Matches(entry))
            {
                if (leaveIndex >= 0)
                    return false;
                leaveIndex = i;
            }
            entries[i] = bytes[..length].ToArray();
            pointers[i] = pointer;
        }
        if (!(inventoryIndex >= 0 && leaveIndex >= 0 && inventoryIndex != leaveIndex
            && Read(address + 0x238, out PopupMenu after, copy)
            && before.EntryNames == after.EntryNames && before.EntryCount == after.EntryCount
            && Ready(address, out var final, copy) && final.Id == unit.Id))
            return false;

        // 同一快照同时证明两个菜单项；连格式载荷和文本指针也复核，不只比较可见文字。
        for (var i = 0; i < entries.Length; i++)
            if (!Read((nint)before.EntryNames + i * sizeof(nint), out nint pointer, copy)
                || pointer != pointers[i] || !ReadBytes(pointer, bytes, out var length, copy)
                || !bytes[..length].SequenceEqual(entries[i]))
                return false;
        if (!Ready(address, out final, copy) || final.Id != unit.Id
            || !Read(address + 0x238, out after, copy)
            || before.EntryNames != after.EntryNames || before.EntryCount != after.EntryCount)
            return false;
        selection = new(inventoryIndex, leaveIndex);
        return true;
    }

    internal static bool ContextEntry(nint address, string text, out int index, GameMemoryCopy? copy = null)
    {
        index = -1;
        if (!Ready(address, out var unit, copy) || unit.AtkValuesCount < 9 || unit.AtkValuesCount > 256
            || !Read((nint)unit.AtkValues, out AtkValue count, copy) || count.Type != AtkValueType.UInt
            || count.UInt is < 1 or > 32 || unit.AtkValuesCount < 8 + count.UInt)
            return false;
        for (var i = 0; i < count.UInt; i++)
        {
            if (!Read((nint)unit.AtkValues + (8 + i) * sizeof(AtkValue), out AtkValue label, copy))
                return false;
            if (!StringValue(label, out var name, copy))
                continue;
            if (name == text)
            {
                if (index != -1)
                    return false;
                index = i;
            }
        }
        return index >= 0 && Ready(address, out var after, copy) && after.Id == unit.Id
            && after.AtkValues == unit.AtkValues && after.AtkValuesCount == unit.AtkValuesCount
            && Read((nint)after.AtkValues, out AtkValue afterCount, copy) && afterCount.Type == count.Type && afterCount.UInt == count.UInt
            && Read((nint)after.AtkValues + (8 + index) * sizeof(AtkValue), out AtkValue finalLabel, copy)
            && StringValue(finalLabel, out var final, copy) && final == text;
    }

    private static bool StringValue(AtkValue value, out string text, GameMemoryCopy? copy)
    {
        text = "";
        return value.Type is AtkValueType.String or AtkValueType.ConstString or AtkValueType.ManagedString
            && ReadText((nint)value.String.Value, out text, copy);
    }

    internal static bool ReadText(nint address, out string text, GameMemoryCopy? copy = null)
    {
        text = "";
        Span<byte> bytes = stackalloc byte[512];
        if (!ReadBytes(address, bytes, out var length, copy))
            return false;
        try
        {
            text = TextEncoding.GetString(bytes[..length]);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    private static bool ReadBytes(nint address, Span<byte> bytes, out int length, GameMemoryCopy? copy)
    {
        length = 0;
        if (address == 0)
            return false;
        // 按字节受检复制，避免合法短字符串恰好位于页边界时读取下一页。
        for (var i = 0; i < bytes.Length; i++)
        {
            if (!Read(address + i, out byte value, copy))
                return false;
            if (value == 0)
            {
                length = i;
                return true;
            }
            bytes[i] = value;
        }
        return false;
    }
}
