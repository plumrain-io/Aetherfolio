using System.Runtime.InteropServices;

namespace Aetherfolio.Game;

internal delegate bool GameMemoryCopy(nint address, Span<byte> destination);

/// <summary>外部内存只受检复制到当前调用的托管快照；禁止直接解引用和跨帧持有。</summary>
internal static unsafe class CheckedGameMemory
{
    public static bool Read<T>(nint address, out T value, GameMemoryCopy? copy = null) where T : unmanaged
    {
        T result = default;
        var success = (copy ?? Copy)(address, MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref result, 1)));
        value = success ? result : default;
        return success;
    }

    public static bool Copy(nint address, Span<byte> destination)
    {
        // 长度来自目标 Span，调用方不能把源长度误作目标容量造成写越界。
        var bytes = (nuint)destination.Length;
        if (!OperatingSystem.IsWindows() || (nuint)address < 0x10000 || bytes is 0 or > 65536
            || (nuint)address > 0x7FFFFFFFFFFF - bytes)
            return false;
        fixed (byte* target = destination)
            return ReadProcessMemory(-1, address, target, bytes, out var read) && read == bytes;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(nint process, nint address, void* destination, nuint size, out nuint read);
}
