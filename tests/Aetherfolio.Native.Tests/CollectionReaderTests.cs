using Aetherfolio.Game;

using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

internal static unsafe class CollectionReaderTests
{
    private static void Check(bool result)
    {
        if (!result)
            throw new Exception("Collection reader assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Collection contracts match the installed FFCS independently", () =>
        {
            Check(NativeCollectionCompatibility.CabinetSupported(typeof(UIState), typeof(Cabinet), typeof(AtkUnitBase)));
            Check(!NativeCollectionCompatibility.CabinetSupported(typeof(UIModule), typeof(Cabinet), typeof(AtkUnitBase)));
            Check(NativeCollectionCompatibility.GearSupported(typeof(UIModule), typeof(RaptureGearsetModule)));
            Check(!NativeCollectionCompatibility.GearSupported(typeof(UIState), typeof(RaptureGearsetModule)));
        });
        test("Armoire rejects unloaded, short, changing and invalid data before publishing any image", () =>
        {
            var buffer = stackalloc byte[631];
            new Span<byte>(buffer, 631).Clear();
            var data = stackalloc byte[32];
            new Span<byte>(data, 32).Clear();
            var address = (nint)data;
            var first = (nint)buffer;
            *(nint*)(data + 8) = first;
            *(nint*)(data + 16) = *(nint*)(data + 24) = first + 631;
            var results = new HashSet<uint>();
            var calls = 0;
            bool Lookup(uint row)
            {
                calls++;
                return row == 0;
            }
            bool Read() => CollectionReader.TryCabinet(address, [0, 1200], results, Lookup, out _);
            Check(!Read() && calls == 0);
            *(int*)data = 2;
            *(nint*)(data + 16) = first + 630;
            Check(!Read() && calls == 0);
            *(nint*)(data + 16) = first + 631;
            Check(Read() && calls == 2 && results.SetEquals([0u]));
            Check(!CollectionReader.TryCabinet(address, [5048], results, Lookup, out _));
            Check(!CollectionReader.TryCabinet(address, [0], results,
                _ => { *(byte*)first = 1; return true; }, out var image) && image.Length == 0);
            Check(!CollectionReader.TryCabinet(address, [0], results,
                _ => { *(int*)address = 1; return true; }, out _));
        });
        test("Gear registrations require a stable owner and actual entries; never use glamour or missing rows", () =>
        {
            var data = stackalloc byte[0xB748];
            new Span<byte>(data, 0xB748).Clear();
            var ui = (nint)data - NativeCollectionCompatibility.GearOffset;
            *(nint*)(data + 0x48) = ui;
            *(ulong*)(data + 8) = 42;
            data[0x50 + 0x37] = 1;
            *(uint*)(data + 0x50 + 0x38) = 1_000_050;
            *(uint*)(data + 0x50 + 0x3C) = 99;
            *(uint*)(data + 0x50 + 0x1C4 + 0x38) = 72;
            Check(!CollectionReader.TryGear(ui, 9, out _));
            Check(CollectionReader.TryGear(ui, 42, out var items) && items.SetEquals([50u]));
            var item = (nint)(data + 0x50 + 0x38);
            bool Changing(nint address, Span<byte> bytes)
            {
                var ok = CheckedGameMemory.Copy(address, bytes);
                if (address == item)
                    *(uint*)item = 60;
                return ok;
            }
            Check(!CollectionReader.TryGear(ui, 42, out _, Changing));
        });
    }
}
