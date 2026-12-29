using System.Runtime.InteropServices;

using Aetherfolio.Core;
using Aetherfolio.Game;

internal static class AchievementProgressReaderTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Achievement native boundary assertion failed.");
    }
    private static unsafe bool Copy(nint address, Span<byte> target)
    {
        new ReadOnlySpan<byte>((void*)address, target.Length).CopyTo(target);
        return true;
    }
    public static unsafe void Register(Action<string, Action> test)
    {
        test("Completion-list state is independent of the counter slot and preserves Invalid Requested and Loaded", () =>
        {
            var buffer = (nint)NativeMemory.AllocZeroed(0x848);
            try
            {
                Marshal.WriteInt32(buffer, 0x230, 2);
                foreach (var value in new[] { 0, 1, 2 })
                {
                    Marshal.WriteInt32(buffer, 0x08, value);
                    Check(AchievementProgressReader.TryReadListState(buffer, out var state, Copy) && (int)state == value);
                    Check(AchievementProgressReader.IsListLoaded(buffer, Copy) == (value == 2));
                }
                foreach (var value in new[] { -1, 3, int.MaxValue })
                {
                    Marshal.WriteInt32(buffer, 0x08, value);
                    Check(!AchievementProgressReader.TryReadListState(buffer, out _, Copy));
                }
            }
            finally
            {
                NativeMemory.Free((void*)buffer);
            }
        });
        test("Completion-list request preflight rejects unreadable and changing state instead of assuming Invalid", () =>
        {
            var buffer = (nint)NativeMemory.AllocZeroed(0x848);
            try
            {
                Check(!AchievementProgressReader.TryReadListState(0, out _, Copy));
                Check(!AchievementProgressReader.TryReadListState(buffer, out _, (_, _) => false));
                var reads = 0;
                bool Mutate(nint address, Span<byte> target)
                {
                    if (++reads == 2)
                        Marshal.WriteInt32(buffer, 0x08, 1);
                    return Copy(address, target);
                }
                Check(!AchievementProgressReader.TryReadListState(buffer, out _, Mutate));
            }
            finally
            {
                NativeMemory.Free((void*)buffer);
            }
        });
        test("Achievement counter double-copy preserves actual zero and observation time", () =>
        {
            var buffer = (nint)NativeMemory.AllocZeroed(0x848);
            try
            {
                Marshal.WriteInt32(buffer, 0x230, 2);
                Marshal.WriteInt32(buffer, 0x234, 42);
                Marshal.WriteInt32(buffer, 0x238, 0);
                Marshal.WriteInt32(buffer, 0x23C, 100);
                var time = DateTimeOffset.Parse("2026-10-23T01:02:03Z");
                Check(AchievementProgressReader.TryRead(buffer, time, out var id, out var counter, Copy)
                    && id == 42 && counter is { Current: 0, Maximum: 100 } && counter.ObservedAt == time);
            }
            finally
            {
                NativeMemory.Free((void*)buffer);
            }
        });
        test("Achievement counter rejects unloaded malformed unreadable and changing shared slots", () =>
        {
            var buffer = (nint)NativeMemory.AllocZeroed(0x848);
            try
            {
                foreach (var slot in new[] { (0, 42, 1, 10), (1, 42, 1, 10), (2, 0, 1, 10), (2, 42, 1, 0), (2, 42, 11, 10) })
                {
                    Marshal.WriteInt32(buffer, 0x230, slot.Item1);
                    Marshal.WriteInt32(buffer, 0x234, slot.Item2);
                    Marshal.WriteInt32(buffer, 0x238, slot.Item3);
                    Marshal.WriteInt32(buffer, 0x23C, slot.Item4);
                    Check(!AchievementProgressReader.TryRead(buffer, DateTimeOffset.UtcNow, out var id, out var counter, Copy) && id == 0 && counter is null);
                }
                Marshal.WriteInt32(buffer, 0x230, 2);
                Marshal.WriteInt32(buffer, 0x234, 42);
                Marshal.WriteInt32(buffer, 0x238, 1);
                Marshal.WriteInt32(buffer, 0x23C, 10);
                var reads = 0;
                bool Mutate(nint address, Span<byte> target)
                {
                    if (++reads == 2)
                        Marshal.WriteInt32(buffer, 0x234, 43);
                    return Copy(address, target);
                }
                Check(!AchievementProgressReader.TryRead(buffer, DateTimeOffset.UtcNow, out _, out _, Mutate));
                Check(!AchievementProgressReader.TryRead(buffer, DateTimeOffset.UtcNow, out _, out _, (_, _) => false));
                Check(!AchievementProgressReader.TryRead(0, DateTimeOffset.UtcNow, out _, out _, Copy));
            }
            finally
            {
                NativeMemory.Free((void*)buffer);
            }
        });
        test("A stable completed 0/0 slot permits the next preflight without publishing a counter", () =>
        {
            var buffer = (nint)NativeMemory.AllocZeroed(0x848);
            try
            {
                Marshal.WriteInt32(buffer, 0x230, 2);
                Marshal.WriteInt32(buffer, 0x234, 126);
                Check(AchievementProgressReader.TryReadSlot(buffer, out var sample, Copy)
                    && sample.State == AchievementProgressState.Loaded && !sample.HasValidCounter);
                Check(!AchievementProgressReader.TryReadSample(buffer, out _, Copy));
                Check(!AchievementProgressReader.TryRead(buffer, DateTimeOffset.UtcNow, out _, out _, Copy));
                Marshal.WriteInt32(buffer, 0x230, 1);
                Check(AchievementProgressReader.TryReadSlot(buffer, out sample, Copy)
                    && sample.State == AchievementProgressState.Requested);
                Marshal.WriteInt32(buffer, 0x230, 3);
                Check(!AchievementProgressReader.TryReadSlot(buffer, out _, Copy));
            }
            finally
            {
                NativeMemory.Free((void*)buffer);
            }
        });
        test("Achievement progress reader exposes stable requested state but never accepts malformed states", () =>
        {
            var buffer = (nint)NativeMemory.AllocZeroed(0x848);
            try
            {
                Marshal.WriteInt32(buffer, 0x230, 1);
                Marshal.WriteInt32(buffer, 0x234, 999);
                Marshal.WriteInt32(buffer, 0x238, 200);
                Marshal.WriteInt32(buffer, 0x23C, 0);
                Check(AchievementProgressReader.TryReadSample(buffer, out var requested)
                    && requested == new AchievementProgressSample(AchievementProgressState.Requested, 999, 200, 0));
                Marshal.WriteInt32(buffer, 0x230, 3);
                Check(!AchievementProgressReader.TryReadSample(buffer, out _));
                Marshal.WriteInt32(buffer, 0x230, 2);
                Marshal.WriteInt32(buffer, 0x234, 10);
                Marshal.WriteInt32(buffer, 0x238, 10);
                Marshal.WriteInt32(buffer, 0x23C, 9);
                Check(!AchievementProgressReader.TryReadSample(buffer, out _));
            }
            finally
            {
                NativeMemory.Free((void*)buffer);
            }
        });
        test("Achievement public-query preflight rejects missing unloaded malformed unreadable and changing player state", () =>
        {
            var buffer = (nint)NativeMemory.AllocZeroed(1);
            try
            {
                Check(!AchievementProgressReader.IsPlayerLoaded(0, Copy));
                Check(!AchievementProgressReader.IsPlayerLoaded(buffer, Copy));
                Marshal.WriteByte(buffer, 1);
                Check(AchievementProgressReader.IsPlayerLoaded(buffer, Copy));
                Check(!AchievementProgressReader.IsPlayerLoaded(buffer, (_, _) => false));
                var reads = 0;
                bool Mutate(nint address, Span<byte> target)
                {
                    if (++reads == 2)
                        Marshal.WriteByte(buffer, 0);
                    return Copy(address, target);
                }
                Check(!AchievementProgressReader.IsPlayerLoaded(buffer, Mutate));
                Marshal.WriteByte(buffer, 2);
                Check(!AchievementProgressReader.IsPlayerLoaded(buffer, Copy));
            }
            finally
            {
                NativeMemory.Free((void*)buffer);
            }
        });
        test("Achievement loaded-list preflight requires two stable checked copies", () =>
        {
            var buffer = (nint)NativeMemory.AllocZeroed(0x848);
            try
            {
                Check(!AchievementProgressReader.IsListLoaded(buffer, Copy));
                Marshal.WriteInt32(buffer, 0x08, 2);
                Check(AchievementProgressReader.IsListLoaded(buffer, Copy));
                var reads = 0;
                bool Mutate(nint address, Span<byte> target)
                {
                    if (++reads == 2)
                        Marshal.WriteInt32(buffer, 0x08, 0);
                    return Copy(address, target);
                }
                Check(!AchievementProgressReader.IsListLoaded(buffer, Mutate));
                Check(!AchievementProgressReader.IsListLoaded(buffer, (_, _) => false));
            }
            finally
            {
                NativeMemory.Free((void*)buffer);
            }
        });
    }
}
