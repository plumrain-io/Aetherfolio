using System.Reflection;
using System.Runtime.InteropServices;

using Aetherfolio.Core;
using Aetherfolio.Game;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

static unsafe class RetainerMarketReadTests
{
    static void Check(bool value)
    {
        if (!value)
            throw new Exception("Native market assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("List observation reads available stable sale counts per identity without an active sale window", () =>
        {
            using var s = new Scenario();
            s.Window->IsVisible = false;
            s.Bag->IsLoaded = false;
            s.Roster->Retainers[0].Available = true;
            s.Roster->Retainers[0].MarketItemCount = 17;
            s.Roster->Retainers[1].RetainerId = 56;
            s.Roster->Retainers[1].Available = true;
            s.Roster->Retainers[1].MarketItemCount = 0;
            s.Roster->Retainers[2].RetainerId = 57;
            s.Roster->Retainers[2].Available = true;
            s.Roster->Retainers[2].MarketItemCount = 21;
            s.Roster->Retainers[3].RetainerId = 58;
            Check(NativeRetainerCompatibility.SupportsMarketCounts(typeof(RetainerManager)));
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, s.Ui, true, DateTimeOffset.UtcNow, out var observed, s.Copy));
            Check(observed is { ActiveToken: 0, MarketCounts.Count: 2 } && observed.MarketCounts[55] == 17 && observed.MarketCounts[56] == 0);
            var reads = 0;
            bool Change(nint address, Span<byte> target)
            {
                if (address == (nint)s.Roster && ++reads == 2)
                    s.Roster->Retainers[0].MarketItemCount = 16;
                return s.Copy(address, target);
            }
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, s.Ui, true, DateTimeOffset.UtcNow, out observed, Change));
            Check(observed!.MarketCounts!.Count == 1 && observed.MarketCounts[56] == 0);
        });
        test("Market reader verifies audited fields and reads twenty slots without any normal bag loaded", () =>
        {
            using var s = new Scenario();
            Check(RetainerMarketReader.LayoutVerified);
            Check(s.Read(out var sample));
            Check(sample!.Token == 55 && sample.Slots.Count == 20 && sample.Slots[7].Item == new ItemKey(10, true) && sample.Slots[7].Quantity == 6);
            s.Agent->SellListEntries[0].ItemId = 10;
            Check(s.Read(out _));
        });
        test("Market reader rejects hidden unloaded or inconsistent live list count slot item and quantity", () =>
        {
            using var s = new Scenario();
            s.Window->IsVisible = false;
            Check(!s.Read(out _));
            s.Window->IsVisible = true;
            s.Bag->IsLoaded = false;
            Check(!s.Read(out _));
            s.Bag->IsLoaded = true;
            s.Agent->SellListEntryCount = 21;
            Check(!s.Read(out _));
            s.Agent->SellListEntryCount = 0;
            Check(!s.Read(out _));
            s.Agent->SellListEntryCount = 1;
            s.Agent->SellListEntries[0].InventorySlot = 8;
            Check(!s.Read(out _));
            s.Agent->SellListEntries[0].InventorySlot = 7;
            s.Agent->SellListEntries[0].Quantity = 5;
            Check(!s.Read(out _));
            s.Agent->SellListEntries[0].Quantity = 6;
            s.Agent->SellListEntries[0].ItemId = 20;
            Check(!s.Read(out _));
        });
        test("Market reader uses the visible complete list while the roster sale count lags additions and removals", () =>
        {
            using var s = new Scenario();
            s.Roster->Retainers[0].MarketItemCount = 0;
            Check(s.Read(out var added) && added!.Slots[7].Quantity == 6);
            s.Roster->Retainers[0].MarketItemCount = 1;
            s.Agent->SellListEntryCount = 0;
            s.Bag->Items[7].ItemId = 0;
            s.Bag->Items[7].Quantity = 0;
            Check(s.Read(out var removed) && removed!.Slots.All(slot => slot.Item is null));
            // 名单汇总滞后不会放宽实际列表/容器对账。
            s.Agent->SellListEntryCount = 1;
            Check(!s.Read(out _));
        });
        test("Market reader reports unavailable context container and live listing disagreement separately", () =>
        {
            using var s = new Scenario();
            bool Read(out RetainerMarketReadStatus status) => RetainerMarketReader.TryRead((nint)s.Roster, s.Ui,
                (nint)s.Window, type => type == 12002 ? (nint)s.Bag : 0, DateTimeOffset.UtcNow, out _, out status, s.Copy);
            s.Window->IsVisible = false;
            Check(!Read(out var status) && status == RetainerMarketReadStatus.ContextUnavailable);
            s.Window->IsVisible = true;
            s.Bag->IsLoaded = false;
            Check(!Read(out status) && status == RetainerMarketReadStatus.ContainerUnavailable);
            s.Bag->IsLoaded = true;
            s.Agent->SellListEntries[0].Quantity = 7;
            Check(!Read(out status) && status == RetainerMarketReadStatus.ListingMismatch);
            s.Agent->SellListEntries[0].Quantity = 6;
            Check(Read(out status) && status == RetainerMarketReadStatus.Ready);
        });
        test("Market reader accepts verified empty list and rejects duplicate listing slots", () =>
        {
            using var s = new Scenario();
            s.Bag->Items[7].ItemId = 0;
            s.Bag->Items[7].Quantity = 0;
            s.Agent->SellListEntryCount = 0;
            s.Roster->Retainers[0].MarketItemCount = 0;
            Check(s.Read(out var sample) && sample!.Slots.All(x => x.Item is null));
            s.Bag->Items[7].ItemId = 10;
            s.Bag->Items[7].Quantity = 6;
            s.Bag->Items[8].ItemId = 10;
            s.Bag->Items[8].Quantity = 6;
            s.Agent->SellListEntryCount = 2;
            s.Roster->Retainers[0].MarketItemCount = 2;
            s.Agent->SellListEntries[1] = s.Agent->SellListEntries[0];
            Check(!s.Read(out _));
        });
        test("Market reader rejects mid read identity changes and replaced agent addon or container", () =>
        {
            using var s = new Scenario();
            var once = false;
            bool Switch(nint p, Span<byte> bytes)
            {
                if (!once && p == (nint)s.Bag->Items)
                {
                    once = true;
                    s.Roster->RetainerObjectId++;
                }
                return s.Copy(p, bytes);
            }
            Check(!s.Read(out _, Switch));
            once = false;
            bool Replace(nint p, Span<byte> bytes)
            {
                if (!once && p == (nint)s.Bag->Items)
                {
                    once = true;
                    *(nint*)s.AgentSlot = 0;
                }
                return s.Copy(p, bytes);
            }
            Check(!s.Read(out _, Replace));
            *(nint*)s.AgentSlot = (nint)s.Agent;
            once = false;
            bool Hide(nint p, Span<byte> bytes)
            {
                if (!once && p == (nint)s.Bag->Items)
                {
                    once = true;
                    s.Window->Id++;
                }
                return s.Copy(p, bytes);
            }
            Check(!s.Read(out _, Hide));
        });
    }
    sealed class Scenario : IDisposable
    {
        readonly List<(nint At, int Bytes)> memory = [];
        public readonly nint Ui, AgentSlot;
        public readonly AgentRetainer* Agent;
        public readonly RetainerManager* Roster;
        public readonly AtkUnitBase* Window;
        public readonly InventoryContainer* Bag;
        T* Alloc<T>(int count = 1) where T : unmanaged
        {
            var bytes = sizeof(T) * count;
            var at = (nint)NativeMemory.AllocZeroed((nuint)bytes);
            memory.Add((at, bytes));
            return (T*)at;
        }
        public Scenario()
        {
            Ui = (nint)Alloc<UIModule>();
            Roster = Alloc<RetainerManager>();
            Agent = Alloc<AgentRetainer>();
            Window = Alloc<AtkUnitBase>();
            Bag = Alloc<InventoryContainer>();
            var offset = typeof(UIModule).GetField("ItemOrderModule", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!.GetCustomAttribute<FieldOffsetAttribute>()!.Value;
            ((ItemOrderModule*)(Ui + offset))->ActiveRetainerId = 55;
            Roster->IsReady = true;
            Roster->LastSelectedRetainerId = 55;
            Roster->RetainerObjectId = 123;
            Roster->Retainers[0].RetainerId = 55;
            Roster->Retainers[0].MarketItemCount = 1;
            var module = Ui + 0xD2690 + 0x12428;
            *(nint*)(module + 8) = Ui;
            *(byte*)(module + 0x10) = 1;
            AgentSlot = module + 0x20 + 70 * sizeof(nint);
            *(nint*)AgentSlot = (nint)Agent;
            Agent->AgentInterface.UIModuleInterface = (UIModuleInterface*)Ui;
            Agent->RetainerSellListAddonId = 33;
            Window->Id = 33;
            Window->IsVisible = true;
            Agent->SellListEntryCount = 1;
            Agent->SellListEntries[0].ItemId = 1000010;
            Agent->SellListEntries[0].Quantity = 6;
            Agent->SellListEntries[0].InventorySlot = 7;
            Bag->Type = InventoryType.RetainerMarket;
            Bag->Size = 20;
            Bag->IsLoaded = true;
            Bag->Items = Alloc<InventoryItem>(20);
            for (short i = 0; i < 20; i++)
            {
                Bag->Items[i].Container = InventoryType.RetainerMarket;
                Bag->Items[i].Slot = i;
            }
            Bag->Items[7].ItemId = 10;
            Bag->Items[7].Quantity = 6;
            Bag->Items[7].Flags = InventoryItem.ItemFlags.HighQuality;
        }
        public bool Read(out RetainerMarketSnapshot? sample, GameMemoryCopy? copy = null) => RetainerMarketReader.TryRead((nint)Roster, Ui, (nint)Window,
            t => t == 12002 ? (nint)Bag : 0, DateTimeOffset.UtcNow, out sample, copy ?? Copy);
        public bool Copy(nint at, Span<byte> target)
        {
            var length = target.Length;
            if (!memory.Any(x => at >= x.At && at - x.At + length <= x.Bytes))
                return false;
            new ReadOnlySpan<byte>((void*)at, length).CopyTo(target);
            return true;
        }
        public void Dispose()
        {
            foreach (var p in memory)
                NativeMemory.Free((void*)p.At);
        }
    }
}
