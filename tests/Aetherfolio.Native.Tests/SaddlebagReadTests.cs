using System.Reflection;
using System.Runtime.InteropServices;

using Aetherfolio.Core;
using Aetherfolio.Game;

using Dalamud.Game.Inventory;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

static unsafe class SaddlebagReadTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Saddlebag native assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Saddlebag closing context requires visible success for the same owner and group and never renews itself", () =>
        {
            var context = new SaddlebagReadContext();
            var at = DateTimeOffset.UtcNow;
            Check(!context.CanReadClosed(SaddlebagGroup.Normal, 1, at));
            context.ObserveVisible(SaddlebagGroup.Normal, 1, at);
            Check(context.CanReadClosed(SaddlebagGroup.Normal, 1, at.AddSeconds(3)));
            Check(!context.CanReadClosed(SaddlebagGroup.Premium, 1, at.AddSeconds(3))
                && !context.CanReadClosed(SaddlebagGroup.Normal, 2, at.AddSeconds(3))
                && !context.CanReadClosed(SaddlebagGroup.Normal, 1, at.AddTicks(-1))
                && !context.CanReadClosed(SaddlebagGroup.Normal, 1, at.AddSeconds(8)));
            context.ObserveVisible(SaddlebagGroup.Premium, 2, at.AddSeconds(1));
            Check(!context.CanReadClosed(SaddlebagGroup.Normal, 1, at.AddSeconds(2)));
            context.Forget(SaddlebagGroup.Premium);
            Check(!context.CanReadClosed(SaddlebagGroup.Premium, 2, at.AddSeconds(2)));
            context.ObserveVisible(SaddlebagGroup.Normal, 2, at.AddSeconds(2));
            context.Reset();
            Check(!context.CanReadClosed(SaddlebagGroup.Normal, 2, at.AddSeconds(3)));
        });
        test("Witnessed closing read completes a stable removal but rejects unloaded containers", () =>
        {
            using var s = new Scenario();
            var at = DateTimeOffset.UtcNow;
            var context = new SaddlebagReadContext();
            var gate = new SaddlebagCaptureGate();
            Check(s.Read(SaddlebagGroup.Normal, out var original));
            context.ObserveVisible(SaddlebagGroup.Normal, 1, at);
            Check(!gate.Accept(original!));
            s.Addon->IsVisible = false;
            s.Bags[1]->Items[34].ItemId = 0;
            s.Bags[1]->Items[34].Quantity = 0;
            s.Bags[1]->Items[34].Flags = 0;
            Check(!s.Read(SaddlebagGroup.Normal, out _));
            Check(SaddlebagInventoryReader.TryRead(s.Ui, (nint)s.Addon, SaddlebagGroup.Normal, s.Address,
                at.AddSeconds(1), out var sample, out _, s.Copy,
                allowHidden: context.CanReadClosed(SaddlebagGroup.Normal, 1, at.AddSeconds(1))));
            Check(sample!.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 0
                && !gate.Accept(sample));
            Check(SaddlebagInventoryReader.TryRead(s.Ui, (nint)s.Addon, SaddlebagGroup.Normal, s.Address,
                at.AddSeconds(3), out var stable, out _, s.Copy,
                allowHidden: context.CanReadClosed(SaddlebagGroup.Normal, 1, at.AddSeconds(3))));
            Check(gate.Accept(stable!) && stable!.Present().SelectMany(x => x.Locations).Count() == 0);
            Check(!SaddlebagInventoryReader.TryRead(s.Ui, (nint)s.Addon, SaddlebagGroup.Normal, s.Address,
                at.AddSeconds(8), out _, out _, s.Copy,
                allowHidden: context.CanReadClosed(SaddlebagGroup.Normal, 1, at.AddSeconds(8))));
            s.Bags[0]->IsLoaded = false;
            Check(!SaddlebagInventoryReader.TryRead(s.Ui, (nint)s.Addon, SaddlebagGroup.Normal, s.Address,
                DateTimeOffset.UtcNow, out _, out var status, s.Copy, allowHidden: true)
                && status == SaddlebagReadStatus.ContainerUnavailable);
        });
        test("Saddlebag layout contract accepts installed fields independently of unrelated FFCS changes", () =>
        {
            static bool Supported(Type? ui = null, Type? module = null, Type? sorter = null,
                Type? entry = null, Type? addon = null, Type? inventory = null, Type? kind = null)
                => NativeSaddlebagCompatibility.IsSupported(ui ?? typeof(UIModule),
                    module ?? typeof(ItemOrderModule), sorter ?? typeof(ItemOrderModuleSorter),
                    entry ?? typeof(ItemOrderModuleSorterItemEntry), addon ?? typeof(AtkUnitBase),
                    inventory ?? typeof(InventoryManager), typeof(InventoryContainer), typeof(InventoryItem),
                    kind ?? typeof(InventoryType), typeof(GameInventoryType));

            Check(Supported());
            Check(!Supported(ui: typeof(object)) && !Supported(module: typeof(object))
                && !Supported(sorter: typeof(object)) && !Supported(entry: typeof(object))
                && !Supported(addon: typeof(object)) && !Supported(inventory: typeof(object))
                && !Supported(kind: typeof(object)));
        });
        test("Saddlebag native reads separate normal and premium seventy-slot sorters and four containers", () =>
        {
            using var s = new Scenario();
            foreach (var group in Enum.GetValues<SaddlebagGroup>())
            {
                Check(s.Read(group, out var sample) && sample?.Order?.Count == 70);
                Check(sample!.Present()[0].Slots[0].Item == new ItemKey(3810, true)
                    && sample.Present()[0].Slots[0].Quantity == (group == SaddlebagGroup.Normal ? 6 : 9));
                Check(sample.Containers.All(x => x.Capacity == 35 && x.Container >= SaddlebagSnapshot.FirstContainer(group)));
            }
            Check(!InventoryContainerReader.TryRead(s.Address(4000), 4000, 70, out _, s.Copy));
            Check(!InventoryContainerReader.TryRead(s.Address(4000), 4002, 35, out _, s.Copy));
        });
        test("Closed changing and unloaded saddlebag context fails without manufacturing an empty group", () =>
        {
            using var s = new Scenario();
            s.Addon->IsVisible = false;
            Check(!s.Read(SaddlebagGroup.Normal, out var sample) && sample is null);
            s.Addon->IsVisible = true;
            s.Bags[2]->IsLoaded = false;
            Check(!s.Read(SaddlebagGroup.Premium, out sample) && sample is null && s.Read(SaddlebagGroup.Normal, out _));
            var reads = 0;
            bool Closing(nint address, Span<byte> target)
            {
                if (address == (nint)s.Addon && ++reads == 2)
                    s.Addon->IsVisible = false;
                return s.Copy(address, target);
            }
            Check(!s.Read(SaddlebagGroup.Normal, out sample, Closing) && sample is null);
        });
        test("Cross-page saddlebag movement rejects composite counts while broken ordering preserves raw quantity", () =>
        {
            using var s = new Scenario();
            var moved = false;
            bool Moving(nint address, Span<byte> target)
            {
                if (!moved && address == (nint)s.Bags[1])
                {
                    s.Bags[0]->Items[0].ItemId = 20;
                    s.Bags[0]->Items[0].Quantity = 3;
                    moved = true;
                }
                return s.Copy(address, target);
            }
            Check(!s.Read(SaddlebagGroup.Normal, out var sample, Moving) && sample is null);
            s.Sorters[0]->SortFunctionIndex = 1;
            Check(s.Read(SaddlebagGroup.Normal, out sample) && sample!.Order is null && sample.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 9);
            s.Sorters[0]->SortFunctionIndex = -1;
            s.Entries[0][0].Page = 3;
            Check(s.Read(SaddlebagGroup.Normal, out sample) && sample!.Order is null);
            Check(s.Read(SaddlebagGroup.Premium, out sample) && sample!.Order?.Count == 70);
        });
        test("Saddlebag sort pointer mutation drops only position mapping", () =>
        {
            using var s = new Scenario();
            var reads = 0;
            bool Changed(nint address, Span<byte> target)
            {
                if (address == (nint)s.Module && ++reads == 2)
                    s.Module->SaddleBagSorter = s.Sorters[1];
                return s.Copy(address, target);
            }
            Check(s.Read(SaddlebagGroup.Normal, out var sample, Changed) && sample!.Order is null
                && sample.Containers.SelectMany(x => x.Locations).Sum(x => x.Quantity) == 6);
        });
    }
    private sealed class Scenario : IDisposable
    {
        private readonly List<(nint Address, int Size)> memory = [];
        public readonly nint Ui;
        public readonly AtkUnitBase* Addon;
        public readonly ItemOrderModule* Module;
        public readonly InventoryContainer*[] Bags = new InventoryContainer*[4];
        public readonly ItemOrderModuleSorter*[] Sorters = new ItemOrderModuleSorter*[2];
        public readonly ItemOrderModuleSorterItemEntry*[] Entries = new ItemOrderModuleSorterItemEntry*[2];
        public Scenario()
        {
            Ui = (nint)Alloc<UIModule>();
            var offset = typeof(UIModule).GetField("ItemOrderModule", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .GetCustomAttribute<FieldOffsetAttribute>()!.Value;
            Module = (ItemOrderModule*)(Ui + offset);
            Addon = Alloc<AtkUnitBase>();
            Addon->IsVisible = true;
            for (var g = 0; g < 2; g++)
            {
                var first = SaddlebagSnapshot.FirstContainer((SaddlebagGroup)g);
                var sorter = Sorters[g] = Alloc<ItemOrderModuleSorter>();
                sorter->InventoryType = (InventoryType)first;
                sorter->ItemsPerPage = 35;
                sorter->PercentComplete = 100;
                sorter->SortFunctionIndex = -1;
                Entries[g] = Alloc<ItemOrderModuleSorterItemEntry>(70);
                var pointers = Alloc<nint>(70);
                for (var i = 0; i < 70; i++)
                {
                    var raw = 69 - i;
                    Entries[g][i].Page = (ushort)(raw / 35);
                    Entries[g][i].Slot = (ushort)(raw % 35);
                    pointers[i] = (nint)(Entries[g] + i);
                }
                sorter->Items.First = (FFXIVClientStructs.Interop.Pointer<ItemOrderModuleSorterItemEntry>*)pointers;
                sorter->Items.Last = sorter->Items.End = sorter->Items.First + 70;
                if (g == 0)
                    Module->SaddleBagSorter = sorter;
                else
                    Module->PremiumSaddleBagSorter = sorter;
                for (var page = 0; page < 2; page++)
                {
                    var bag = Bags[g * 2 + page] = Alloc<InventoryContainer>();
                    bag->Type = (InventoryType)(first + (uint)page);
                    bag->Size = 35;
                    bag->IsLoaded = true;
                    bag->Items = Alloc<InventoryItem>(35);
                    for (var slot = 0; slot < 35; slot++)
                    {
                        bag->Items[slot].Container = bag->Type;
                        bag->Items[slot].Slot = (short)slot;
                    }
                }
                Bags[g * 2 + 1]->Items[34].ItemId = 3810;
                Bags[g * 2 + 1]->Items[34].Quantity = g == 0 ? 6 : 9;
                Bags[g * 2 + 1]->Items[34].Flags = InventoryItem.ItemFlags.HighQuality;
            }
        }
        private T* Alloc<T>(int count = 1) where T : unmanaged
        {
            var size = count * sizeof(T);
            var p = (nint)NativeMemory.AllocZeroed((nuint)size);
            memory.Add((p, size));
            return (T*)p;
        }
        public nint Address(uint type) => type switch { 4000 => (nint)Bags[0], 4001 => (nint)Bags[1], 4100 => (nint)Bags[2], 4101 => (nint)Bags[3], _ => 0 };
        public bool Read(SaddlebagGroup group, out SaddlebagSnapshot? sample, GameMemoryCopy? copy = null)
            => SaddlebagInventoryReader.TryRead(Ui, (nint)Addon, group, Address, DateTimeOffset.UtcNow, out sample, out _, copy ?? Copy);
        public bool Copy(nint address, Span<byte> target)
        {
            var length = target.Length;
            if (!memory.Any(x => address >= x.Address && address - x.Address + length <= x.Size))
                return false;
            new ReadOnlySpan<byte>((void*)address, length).CopyTo(target);
            return true;
        }
        public void Dispose()
        {
            foreach (var entry in memory)
                NativeMemory.Free((void*)entry.Address);
        }
    }
}
