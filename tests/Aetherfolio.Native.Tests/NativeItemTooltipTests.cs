using System.Runtime.InteropServices;

using Aetherfolio.Core;
using Aetherfolio.Game;

using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;

using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

static class NativeItemTooltipTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Native item tooltip assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Native tooltip slow-call diagnostics enforce threshold and global rate limit", () =>
        {
            var gate = new NativeItemTooltipSlowReportGate(reportIntervalTicks: 5_000);
            Check(!gate.TryAcquire(4.99, 0, 100));
            Check(gate.TryAcquire(5, 0, 100));
            Check(!gate.TryAcquire(0, 50, 101));
            Check(!gate.TryAcquire(50, 0, 5_099));
            Check(gate.TryAcquire(0, 5, 5_100));
            Check(!gate.TryAcquire(double.NaN, 10, 10_100));
            Check(!gate.TryAcquire(10, 0, 0));
            Check(!gate.TryAcquire(10, 0, 9_999));
        });
        test("Native tooltip slow-call diagnostics rate limit concurrent hook callbacks globally", () =>
        {
            var gate = new NativeItemTooltipSlowReportGate(reportIntervalTicks: 5_000);
            var reports = 0;
            Parallel.For(0, 128, _ =>
            {
                if (gate.TryAcquire(0, 10, 100))
                    Interlocked.Increment(ref reports);
            });
            Check(reports == 1);
        });
        test("Native tooltip compatibility uses its own verified array layout and write contract", () =>
        {
            Check(NativeItemTooltipCompatibility.IsSupported(
                typeof(AtkArrayData), typeof(NumberArrayData), typeof(StringArrayData)));
            Check(!NativeItemTooltipCompatibility.IsSupported(
                typeof(AtkArrayData), typeof(InvalidNumberArrayData), typeof(StringArrayData)));
        });
        test("Native tooltip hook delegate matches the generated target signature exactly", () =>
        {
            Check(NativeItemTooltipCompatibility.HasGenerateItemTooltipHookSignature(
                typeof(AddonItemDetail),
                typeof(NumberArrayData),
                typeof(StringArrayData),
                typeof(NativeItemTooltipGenerateDelegate)));
            Check(!NativeItemTooltipCompatibility.HasGenerateItemTooltipHookSignature(
                typeof(AddonItemDetail),
                typeof(NumberArrayData),
                typeof(StringArrayData),
                typeof(WrongReturnTooltipDelegate)));
            Check(!NativeItemTooltipCompatibility.HasGenerateItemTooltipHookSignature(
                typeof(AddonItemDetail),
                typeof(NumberArrayData),
                typeof(StringArrayData),
                typeof(WrongAddonTooltipDelegate)));
        });
        test("Native item tooltip identity decodes ordinary and HQ ids and rejects collectable or invalid ranges", () =>
        {
            Check(NativeItemTooltipIdentity.TryDecode(1, out var normal) && normal == new ItemKey(1, false));
            Check(NativeItemTooltipIdentity.TryDecode(499_999, out normal) && normal == new ItemKey(499_999, false));
            Check(!NativeItemTooltipIdentity.TryDecode(500_000, out _));
            Check(!NativeItemTooltipIdentity.TryDecode(999_999, out _));
            Check(!NativeItemTooltipIdentity.TryDecode(1_000_000, out _));
            Check(NativeItemTooltipIdentity.TryDecode(1_000_001, out var highQuality)
                && highQuality == new ItemKey(1, true));
            Check(NativeItemTooltipIdentity.TryDecode(1_499_999, out highQuality)
                && highQuality == new ItemKey(499_999, true));
            Check(!NativeItemTooltipIdentity.TryDecode(1_500_000, out _));
            Check(!NativeItemTooltipIdentity.TryDecode(ulong.MaxValue, out _));
        });
        test("Native tooltip resolves a newly hovered item immediately without a framework hover snapshot", () =>
        {
            var calls = 0;
            var source = new NativeItemTooltipSnapshotSource(key =>
            {
                calls++;
                return "item " + key.ItemId;
            });
            Check(source.Read(10) == new NativeItemTooltipSnapshot(new(10), "item 10"));
            Check(source.Read(20) == new NativeItemTooltipSnapshot(new(20), "item 20"));
            Check(source.Read(1_000_020) == new NativeItemTooltipSnapshot(new(20, true), "item 20"));
            Check(calls == 3);
        });
        test("Live first craft status refreshes on the same cached item without rebuilding inventory text", () =>
        {
            var builds = 0;
            var reads = 0;
            var complete = false;
            var source = new NativeItemTooltipSnapshotSource(_ =>
            {
                builds++;
                return "holdings";
            }, _ =>
            {
                reads++;
                return complete ? "complete" : "incomplete";
            });
            Check(source.Read(10)?.Text == "holdings" + Environment.NewLine + Environment.NewLine + "incomplete");
            complete = true;
            Check(source.Read(10)?.Text.EndsWith("complete") == true && builds == 1 && reads == 2);
            Check(source.Read(0) is null && reads == 2);
        });
        test("Live tooltip supports a standalone setting and preserves other content if its read fails", () =>
        {
            var onlyLive = new NativeItemTooltipSnapshotSource(_ => null, _ => "first craft");
            Check(onlyLive.Read(10)?.Text == "first craft");
            var attempts = 0;
            var failed = new NativeItemTooltipSnapshotSource(_ => "holdings", _ =>
            {
                attempts++;
                throw new IOException();
            });
            Check(failed.Read(10)?.Text == "holdings");
            Check(failed.Read(10)?.Text == "holdings" && failed.Read(20)?.Text == "holdings" && attempts == 1);
        });
        test("Native tooltip source reuses bounded recent projections without idle expiry", () =>
        {
            var calls = 0;
            var source = new NativeItemTooltipSnapshotSource(_ =>
            {
                calls++;
                return new string('x', 5000);
            });
            var first = source.Read(10);
            Check(first?.Text.Length == 4096);
            Check(ReferenceEquals(first, source.Read(10)) && calls == 1);
            _ = source.Read(20);
            _ = source.Read(10);
            Check(calls == 2);
        });
        test("Native tooltip source reuses recent item projections within a bounded LRU", () =>
        {
            var calls = 0;
            var source = new NativeItemTooltipSnapshotSource(key =>
            {
                calls++;
                return "item " + key.ItemId;
            });

            for (ulong itemId = 1; itemId <= 64; itemId++)
                _ = source.Read(itemId);
            _ = source.Read(1);
            _ = source.Read(65);
            _ = source.Read(1);
            Check(calls == 65);

            _ = source.Read(2);
            Check(calls == 66);
        });
        test("Native tooltip source caches empty projections until the snapshot generation changes", () =>
        {
            var calls = 0;
            var source = new NativeItemTooltipSnapshotSource(_ =>
            {
                calls++;
                return null;
            });

            Check(source.Read(10) is null);
            Check(source.Read(20) is null);
            Check(source.Read(10) is null);
            Check(calls == 2);
        });
        test("Native tooltip source rejects invalid targets and replacement does not return older content", () =>
        {
            var calls = 0;
            var source = new NativeItemTooltipSnapshotSource(_ =>
            {
                calls++;
                return "old";
            });
            Check(source.Read(0) is null && source.Read(500_010) is null && source.Read(ulong.MaxValue) is null);
            Check(calls == 0 && source.Read(10)?.Text == "old");
            source = new(_ => "new");
            Check(source.Read(10)?.Text == "new");
            source = new(_ => null);
            Check(source.Read(10) is null);
        });
        test("Native tooltip projection failure clears the old item and does not repeat every redraw", () =>
        {
            var calls = 0;
            var source = new NativeItemTooltipSnapshotSource(key =>
            {
                calls++;
                if (key.ItemId == 20)
                    throw new InvalidOperationException("projection failed");
                return "item " + key.ItemId;
            });
            Check(source.Read(10)?.Text == "item 10");
            try
            {
                _ = source.Read(20);
                throw new Exception("Expected projection failure.");
            }
            catch (InvalidOperationException) { }
            Check(source.Read(20) is null && calls == 2);
            Check(source.Read(30)?.Text == "item 30" && calls == 3);
        });
        test("Native tooltip replacement stays idempotent and preserves other payloads", () =>
        {
            var start = Marker(NativeItemTooltipPayload.StartCommand);
            var end = Marker(NativeItemTooltipPayload.EndCommand);
            var foreignLink = Marker(0x1234, "OtherPlugin");
            var original = new SeString(
                new TextPayload("before"),
                foreignLink,
                new TextPayload("middle"),
                new TextPayload("after"));

            var current = NativeItemTooltipPayload.Replace(original, "first", start, end);
            Check(current is not null);
            for (var revision = 0; revision < 4; revision++)
            {
                current = NativeItemTooltipPayload.Replace(current!, "latest", start, end);
                Check(current is not null);
                Check(current!.Payloads.Count(x => IsMarker(x, start)) == 1);
                Check(current.Payloads.Count(x => IsMarker(x, end)) == 1);
                Check(current.TextValue.Contains("latest", StringComparison.Ordinal));
                Check(!current.TextValue.Contains("first", StringComparison.Ordinal));
                Check(current.Payloads.Count(x => IsMarker(x, foreignLink)) == 1);
            }

            var duplicated = new SeString(current!.Payloads.Concat(current.Payloads).ToList());
            var replaced = NativeItemTooltipPayload.Replace(duplicated, "single", start, end);
            Check(replaced is not null);
            Check(replaced!.Payloads.Count(x => IsMarker(x, start)) == 1);
            Check(replaced.Payloads.Count(x => IsMarker(x, end)) == 1);
            Check(replaced.TextValue.Split("single", StringSplitOptions.None).Length == 2);
            Check(replaced.Payloads.Count(x => IsMarker(x, foreignLink)) == 2);
            Check(replaced.TextValue.Contains("before", StringComparison.Ordinal));
            Check(replaced.TextValue.Contains("after", StringComparison.Ordinal));
        });
        test("Native tooltip replacement rejects incomplete AF-owned blocks without altering content", () =>
        {
            var start = Marker(NativeItemTooltipPayload.StartCommand);
            var end = Marker(NativeItemTooltipPayload.EndCommand);
            var orphanEnd = new SeString(end, RawPayload.LinkTerminator);
            var incompleteBlock = new SeString(start, RawPayload.LinkTerminator, new TextPayload("incomplete"));

            Check(NativeItemTooltipPayload.Replace(orphanEnd, "new", start, end) is null);
            Check(NativeItemTooltipPayload.Replace(incompleteBlock, "new", start, end) is null);
        });
    }

    private static DalamudLinkPayload Marker(uint commandId, string plugin = "Aetherfolio")
    {
        var marker = new DalamudLinkPayload();
        var type = typeof(DalamudLinkPayload);
        type.GetProperty(nameof(DalamudLinkPayload.CommandId))!.SetValue(marker, commandId);
        type.GetProperty(nameof(DalamudLinkPayload.Plugin))!.SetValue(marker, plugin);
        return marker;
    }

    private static bool IsMarker(Payload payload, DalamudLinkPayload expected)
        => payload is DalamudLinkPayload marker
            && marker.CommandId == expected.CommandId
            && marker.Plugin == expected.Plugin;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private unsafe delegate void* WrongReturnTooltipDelegate(
        AddonItemDetail* addon,
        NumberArrayData* numberArray,
        StringArrayData* stringArray);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private unsafe delegate void WrongAddonTooltipDelegate(
        AtkUnitBase* addon,
        NumberArrayData* numberArray,
        StringArrayData* stringArray);

    [StructLayout(LayoutKind.Explicit, Size = 0x30)]
    private unsafe struct InvalidNumberArrayData
    {
        [FieldOffset(0x20)] public int* IntArray;
    }
}
