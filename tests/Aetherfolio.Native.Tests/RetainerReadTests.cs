using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

using Aetherfolio.Core;
using Aetherfolio.Game;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.STD.ContainerInterface;

static unsafe class RetainerReadTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Retainer read assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Retainer roster display order has an independent checked field contract", () =>
        {
            Check(NativeRetainerCompatibility.SupportsDisplayOrder(typeof(RetainerManager)));
            Check(!NativeRetainerCompatibility.SupportsDisplayOrder(typeof(object)));
        });
        test("Retainer roster follows game display slots rather than IDs or physical storage order", () =>
        {
            using var s = new Scenario();
            for (var i = 0; i < 10; i++)
            {
                s.Roster->Retainers[i].RetainerId = (ulong)(55 + i);
                s.Roster->Retainers[i].ClassJob = 16;
                s.Roster->Retainers[i].Level = (byte)(50 + i);
                s.Roster->DisplayOrder[i] = (byte)(9 - i);
            }
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, s.Ui, false,
                DateTimeOffset.UtcNow, out var result, s.Memory.Copy));
            Check(result!.Roster.Entries.Select(x => x.Token)
                .SequenceEqual(Enumerable.Range(55, 10).Reverse().Select(x => (ulong)x)));
            Check(result.Roster.Entries.First().Profession?.Level == 59 && result.ActiveToken == 55);
            Check(s.Roster->Retainers[0].RetainerId == 55);
        });
        test("Retainer display order includes sparse live slots and ignores unused trailing bytes", () =>
        {
            using var s = new Scenario();
            s.Roster->Retainers[9].RetainerId = 56;
            s.Roster->DisplayOrder[0] = 9;
            s.Roster->DisplayOrder[1] = 0;
            s.Roster->DisplayOrder[2] = 255;
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, 0, true,
                DateTimeOffset.UtcNow, out var result, s.Memory.Copy));
            Check(result!.Roster.Entries.Select(x => x.Token).SequenceEqual([56ul, 55ul]));
            // 空槽可存在于完整排序中，但不能被解释为有效成员。
            s.Roster->DisplayOrder[0] = 4;
            s.Roster->DisplayOrder[1] = 9;
            s.Roster->DisplayOrder[2] = 0;
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, 0, true,
                DateTimeOffset.UtcNow, out result, s.Memory.Copy));
            Check(result!.Roster.Entries.Select(x => x.Token).SequenceEqual([56ul, 55ul]));
        });
        test("Invalid retainer display maps preserve every roster member and do not block inventory", () =>
        {
            using var s = new Scenario();
            s.Roster->Retainers[1].RetainerId = 56;
            foreach (var order in new byte[][]
            {
                [0, 0, 1], [255, 0, 1], [9, 9, 9]
            })
            {
                s.Roster->DisplayOrder.Fill(9);
                order.CopyTo(s.Roster->DisplayOrder);
                Check(RetainerInventoryReader.TryObserve((nint)s.Roster, 0, true,
                    DateTimeOffset.UtcNow, out var result, s.Memory.Copy));
                Check(result!.Roster.Entries.Select(x => x.Token).SequenceEqual([55ul, 56ul]));
                Check(s.Read(out var inventory) && inventory!.Token == 55);
            }
        });
        test("Retainer order changes between checked copies are deferred until the map is stable", () =>
        {
            using var s = new Scenario();
            s.Roster->Retainers[1].RetainerId = 56;
            var copies = 0;
            bool Change(nint address, Span<byte> target)
            {
                if (address == (nint)s.Roster && ++copies == 2)
                {
                    s.Roster->DisplayOrder[0] = 1;
                    s.Roster->DisplayOrder[1] = 0;
                }
                return s.Memory.Copy(address, target);
            }
            Check(!RetainerInventoryReader.TryObserve((nint)s.Roster, 0, true,
                DateTimeOffset.UtcNow, out _, Change));
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, 0, true,
                DateTimeOffset.UtcNow, out var result, s.Memory.Copy));
            Check(result!.Roster.Entries.Select(x => x.Token).SequenceEqual([56ul, 55ul]));
        });
        test("Retainer equipment contracts are isolated and full instances preserve HQ and materia", () =>
        {
            Check(RetainerEquipmentReader.LayoutVerified && RetainerEquipmentReader.StatsVerified);
            Check((uint)PlayerAttribute.Gathering == 72 && (uint)PlayerAttribute.Perception == 73);
            Check(!RetainerEquipmentReader.SupportsLayout(typeof(object), typeof(ItemFinderRetainerInventory), typeof(InventoryType)));
            Check(!RetainerEquipmentReader.SupportsStats(typeof(object)));
            using var s = new EquipmentScenario();
            Check(s.Read(out var items));
            Check(items.Length == 14 && items[0].ItemId == 10
                && items[0].Flags == InventoryItem.ItemFlags.HighQuality && items[0].Materia[0] == 1);
            s.Visit.FinderItems[0]->EquippedItemIds[0] = 1000010;
            Check(s.Read(out _));
        });
        test("Retainer equipment rejects wrong owner cache unloaded partial symbolic and invalid melds", () =>
        {
            using var s = new EquipmentScenario();
            s.Visit.FinderItems[0]->EquippedItemIds[0] = 20;
            Check(!s.Read(out _));
            s.Visit.FinderItems[0]->EquippedItemIds[0] = 10;
            s.Bag->IsLoaded = false;
            Check(!s.Read(out _));
            s.Bag->IsLoaded = true;
            s.Bag->Size = 13;
            Check(!s.Read(out _));
            s.Bag->Size = 14;
            s.Bag->Items[0].IsSymbolic = true;
            Check(!s.Read(out _));
            s.Bag->Items[0].IsSymbolic = false;
            s.Bag->Items[0].MateriaGrades[0] = 32;
            Check(!s.Read(out _));
            s.Bag->Items[0].MateriaGrades[0] = 0;
            Check(s.Read(out _));
        });
        test("Retainer equipment rejects owner changes and materia mutations between copies", () =>
        {
            using var s = new EquipmentScenario();
            var copies = 0;
            bool Copy(nint address, Span<byte> target)
            {
                if (address == (nint)s.Bag->Items && ++copies == 2)
                    s.Bag->Items[0].MateriaGrades[0] = 1;
                return s.Visit.Memory.Copy(address, target);
            }
            Check(!s.Read(out _, Copy));
            s.Visit.Roster->LastSelectedRetainerId = 56;
            Check(!s.Read(out _));
        });
        test("Keyed game search cache captures multiple retainers after rapid dismissal without loaded active bags", () =>
        {
            using var s = new Scenario();
            s.BuildFinder();
            s.Module->ActiveRetainerId = 0;
            s.Bags[0]->IsLoaded = false;
            s.FinderItems[0]->ItemIds[1] = 500010;
            s.FinderItems[0]->ItemCount[1] = 2;
            s.FinderItems[0]->CrystalQuantities[0] = 13;
            Check(s.ReadFinder(out var rows) && rows.Length == 2);
            Check(rows[0].Token == 55 && rows[1].Token == 56 && rows.All(x => !x.HasPositions && x.Order is null));
            Check(rows[0].Present(1).Single(x => x.Container == 12999).PositionKind == SlotPositionKind.Unknown);
            var held = rows[0].Containers.SelectMany(x => x.Locations).ToArray();
            Check(held.Single(x => x.Item == new ItemKey(10, true)).Quantity == 6
                && held.Single(x => x.Item == new ItemKey(2)).Quantity == 13
                && !held.Any(x => x.Item == new ItemKey(10)));
        });
        test("Keyed retainer cache association survives active A B A changes while copying", () =>
        {
            using var s = new Scenario();
            s.BuildFinder();
            var switches = 0;
            bool Copy(nint address, Span<byte> target)
            {
                if (address == (nint)s.FinderItems[0])
                    s.Module->ActiveRetainerId = ++switches % 2 == 0 ? 55ul : 56ul;
                return s.Memory.Copy(address, target);
            }
            Check(RetainerFinderReader.TryRead(s.Ui, [new(55, null), new(56, null)], DateTimeOffset.UtcNow, out var rows, Copy));
            Check(rows.Single(x => x.Token == 55).Containers.SelectMany(x => x.Locations).Single().Quantity == 6
                && rows.Single(x => x.Token == 56).Containers.SelectMany(x => x.Locations).Single().Quantity == 9);
        });
        test("Keyed cache only exposes current roster keys and bounds list and tree walks", () =>
        {
            using var s = new Scenario();
            s.BuildFinder();
            Check(RetainerFinderReader.TryRead(s.Ui, [new(55, null)], DateTimeOffset.UtcNow, out var rows, s.Memory.Copy) && rows.Length == 1);
            s.Finder->UpdatedRetainerIds.WithOps.Size = 11;
            Check(!s.ReadFinder(out _));
            s.Finder->UpdatedRetainerIds.WithOps.Size = 2;
            var head = s.Finder->UpdatedRetainerIds.WithOps.Head;
            head->Next->Next->Value = 55;
            Check(!s.ReadFinder(out _));
            head->Next->Next->Value = 56;
            s.Finder->RetainerInventories.WithOps.Tree.LongCount = 11;
            Check(!s.ReadFinder(out _));
            s.Finder->RetainerInventories.WithOps.Tree.LongCount = 2;
            var tree = s.Finder->RetainerInventories.WithOps.Tree.Head;
            tree->_Parent->_Right = tree->_Parent;
            Check(!s.ReadFinder(out _));
        });
        test("Keyed retainer cache rejects mutation and malformed ids while preserving verified empty data", () =>
        {
            using var s = new Scenario();
            s.BuildFinder();
            var reads = 0;
            bool Copy(nint address, Span<byte> target)
            {
                if (address == (nint)s.FinderItems[0] && ++reads == 2)
                    s.FinderItems[0]->ItemCount[0]++;
                return s.Memory.Copy(address, target);
            }
            Check(!RetainerFinderReader.TryRead(s.Ui, [new(55, null)], DateTimeOffset.UtcNow, out _, Copy));
            var head = s.Finder->RetainerInventories.WithOps.Tree.Head;
            reads = 0;
            bool ChangeTree(nint address, Span<byte> target)
            {
                if (address == (nint)head && ++reads == 2)
                    head->_Right = head;
                return s.Memory.Copy(address, target);
            }
            Check(!RetainerFinderReader.TryRead(s.Ui, [new(55, null), new(56, null)], DateTimeOffset.UtcNow, out _, ChangeTree));
            head->_Right = head->_Parent->_Right;
            s.FinderItems[0]->ItemIds[0] = 1_000_000;
            Check(s.ReadFinder(out var partial) && partial.Single().Token == 56);
            s.FinderItems[0]->ItemIds[0] = 0;
            Check(s.ReadFinder(out partial) && partial.Single().Token == 56);
            s.FinderItems[0]->ItemCount[0] = 0;
            Check(s.ReadFinder(out var rows) && !rows.Single(x => x.Token == 55).Containers.SelectMany(x => x.Locations).Any());
            s.Finder->UpdatedRetainerIds = default;
            Check(s.ReadFinder(out rows) && rows.Length == 2);
        });
        test("Game item search quantities include NQ HQ and crystals without a retainer visit this session", () =>
        {
            using var s = new Scenario();
            s.BuildFinder();
            s.Module->ActiveRetainerId = 0;
            s.Bags[0]->IsLoaded = false;
            s.Finder->UpdatedRetainerIds = default;
            s.FinderItems[0]->ItemIds[1] = 10;
            s.FinderItems[0]->ItemCount[1] = 3;
            s.FinderItems[0]->CrystalQuantities[7] = 8911;

            Check(s.ReadFinder(out var rows) && rows.Length == 2);
            var quantities = rows.Single(x => x.Token == 55).Containers.SelectMany(x => x.Locations).ToArray();
            Check(quantities.Single(x => x.Item == new ItemKey(10)).Quantity == 3
                && quantities.Single(x => x.Item == new ItemKey(10, true)).Quantity == 6
                && quantities.Single(x => x.Item == new ItemKey(9)).Quantity == 8911);

            var equipment = new Dictionary<ulong, uint[]>();
            Check(RetainerFinderReader.TryRead(s.Ui, [new(55, null)], DateTimeOffset.UtcNow,
                out rows, out _, s.Memory.Copy, equipment) && rows.Length == 1 && equipment.Count == 0);
            Check(RetainerFinderReader.TryRead(s.Ui, [new(99, null)], DateTimeOffset.UtcNow,
                out rows, s.Memory.Copy) && rows.Length == 0);
        });
        test("Copied full retainer roster does not depend on an active retainer or loaded inventory", () =>
        {
            using var s = new Scenario();
            for (var i = 0; i < 10; i++)
            {
                s.Roster->Retainers[i].RetainerId = (ulong)(55 + i);
                Encoding.UTF8.GetBytes("测试" + i).CopyTo(s.Roster->Retainers[i].Name);
            }
            s.Module->ActiveRetainerId = 0;
            s.Bags[0]->IsLoaded = false;
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, s.Ui, true, DateTimeOffset.UtcNow, out var observed, s.Memory.Copy));
            Check(observed!.Roster.Entries.Count == 10 && observed.ActiveToken == 0 && observed.IsListOpen && observed.Roster.Entries[^1].Name == "测试9");
            s.Module->ActiveRetainerId = 55;
            s.Roster->RetainerObjectId = 123;
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, s.Ui, true, DateTimeOffset.UtcNow, out observed, s.Memory.Copy)
                && observed!.ActiveToken == 0); // 返回列表时ActiveId可能仍为上位雇员。
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, s.Ui, false, DateTimeOffset.UtcNow, out observed, s.Memory.Copy)
                && observed!.ActiveToken == 55 && observed.ObjectId == 123 && !observed.IsListOpen);
        });
        test("Copied retainer professions keep per-owner levels reject changing fields and tolerate unknown metadata", () =>
        {
            using var s = new Scenario();
            s.Roster->Retainers[0].ClassJob = 16;
            s.Roster->Retainers[0].Level = 90;
            s.Roster->Retainers[1].RetainerId = 56;
            s.Roster->Retainers[1].ClassJob = 19;
            s.Roster->Retainers[1].Level = 100;
            s.Module->ActiveRetainerId = 0;
            s.Bags[0]->IsLoaded = false;
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, 0, true, DateTimeOffset.UtcNow, out var result, s.Memory.Copy));
            Check(result!.Roster.Entries.Single(x => x.Token == 55).Profession is { ClassJobId: 16, Level: 90 }
                && result.Roster.Entries.Single(x => x.Token == 56).Profession is { ClassJobId: 19, Level: 100 });
            var reads = 0;
            bool Change(nint address, Span<byte> target)
            {
                if (address == (nint)s.Roster && ++reads == 2)
                    s.Roster->Retainers[0].Level++;
                return s.Memory.Copy(address, target);
            }
            Check(!RetainerInventoryReader.TryObserve((nint)s.Roster, 0, true, DateTimeOffset.UtcNow, out _, Change));
            s.Roster->Retainers[0].ClassJob = 255;
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, 0, true, DateTimeOffset.UtcNow, out result, s.Memory.Copy));
            Check(result!.Roster.Entries.Single(x => x.Token == 55).Profession is null
                && result.Roster.Entries.Single(x => x.Token == 56).Profession?.Level == 100);
        });
        test("Roster observation rejects duplicate partial and changed identities while malformed names stay unknown", () =>
        {
            using var s = new Scenario();
            s.Roster->Retainers[9].RetainerId = 56;
            s.Roster->Retainers[9].Name[0] = 0xFF;
            Check(RetainerInventoryReader.TryObserve((nint)s.Roster, 0, false, DateTimeOffset.UtcNow, out var observed, s.Memory.Copy)
                && observed!.Roster.Entries.Count == 2 && observed.Roster.Entries[^1].Name is null && observed.ActiveToken == 0);
            s.Roster->Retainers[9].RetainerId = 55;
            Check(!RetainerInventoryReader.TryObserve((nint)s.Roster, s.Ui, false, DateTimeOffset.UtcNow, out _, s.Memory.Copy));
            s.Roster->Retainers[9].RetainerId = 56;
            var reads = 0;
            bool Copy(nint address, Span<byte> target)
            {
                if (address == (nint)s.Roster && ++reads == 2)
                    s.Roster->Retainers[9].RetainerId = 57;
                return s.Memory.Copy(address, target);
            }
            Check(!RetainerInventoryReader.TryObserve((nint)s.Roster, s.Ui, false, DateTimeOffset.UtcNow, out _, Copy));
            s.Roster->IsReady = false;
            Check(!RetainerInventoryReader.TryObserve((nint)s.Roster, s.Ui, false, DateTimeOffset.UtcNow, out _, s.Memory.Copy));
        });
        test("Active retainer or summon object changes during lightweight observation end the visit", () =>
        {
            using var s = new Scenario();
            var reads = 0;
            bool Copy(nint address, Span<byte> target)
            {
                if (address == (nint)s.Roster && ++reads == 2)
                    s.Roster->RetainerObjectId++;
                return s.Memory.Copy(address, target);
            }
            Check(!RetainerInventoryReader.TryObserve((nint)s.Roster, s.Ui, false, DateTimeOffset.UtcNow, out _, Copy));
            reads = 0;
            bool Switch(nint address, Span<byte> target)
            {
                if (address == (nint)s.Module && ++reads == 2)
                    s.Module->ActiveRetainerId = 0;
                return s.Memory.Copy(address, target);
            }
            Check(!RetainerInventoryReader.TryObserve((nint)s.Roster, s.Ui, false, DateTimeOffset.UtcNow, out _, Switch));
        });
        test("Retainer names decode only the selected copied roster entry and reject unstable or malformed text", () =>
        {
            using var s = new Scenario();
            s.Roster->Retainers[0].Name.Clear();
            Encoding.UTF8.GetBytes("测试雇员").CopyTo(s.Roster->Retainers[0].Name);
            s.Roster->Retainers[1].RetainerId = 56;
            Encoding.UTF8.GetBytes("其他雇员").CopyTo(s.Roster->Retainers[1].Name);
            Check(s.Read(out var sample) && sample!.Name == "测试雇员");
            var changed = false;
            bool Copy(nint address, Span<byte> target)
            {
                if (!changed && address == (nint)s.Bags[2])
                {
                    s.Roster->Retainers[0].Name[0] = (byte)'A';
                    changed = true;
                }
                return s.Memory.Copy(address, target);
            }
            Check(!RetainerInventoryReader.TryRead((nint)s.Roster, s.Ui, s.Address, DateTimeOffset.UtcNow, out _, out _, out _, Copy));
            s.Roster->Retainers[0].Name.Clear();
            s.Roster->Retainers[0].Name[0] = 0xFF;
            Check(s.Read(out sample) && sample!.Name is null && sample.Containers.Count == 8);
            s.Roster->Retainers[0].Name.Fill((byte)'A');
            Check(s.Read(out sample) && sample!.Name is null);
        });
        test("Own retainer reader accepts stable roster eight native containers and 175 display positions", () =>
        {
            using var s = new Scenario();
            Check(s.Read(out var sample) && sample is not null && sample.Containers.Count == 8 && sample.Order?.Count == 175);
            var cell = sample!.Present(1)[0].Slots[0];
            Check(cell.Item == new ItemKey(3810, true) && cell.Quantity == 6);
        });
        test("Retainer reader rejects inactive missing mismatched and duplicate roster identities", () =>
        {
            using var s = new Scenario();
            s.Module->ActiveRetainerId = 0;
            Check(!s.Read(out _));
            s.Module->ActiveRetainerId = 56;
            Check(!s.Read(out _));
            s.Module->ActiveRetainerId = 55;
            s.Roster->Retainers[0].RetainerId = 56;
            Check(!s.Read(out _));
            s.Roster->Retainers[0].RetainerId = 55;
            s.Roster->Retainers[1].RetainerId = 55;
            Check(!s.Read(out _));
            s.Roster->Retainers[1].RetainerId = 0;
            s.Roster->IsReady = false;
            Check(!s.Read(out _));
        });
        test("Retainer identity changed during copying rejects entire snapshot", () =>
        {
            using var s = new Scenario();
            var changed = false;
            bool Copy(nint address, Span<byte> target)
            {
                if (!changed && address == (nint)s.Bags[2])
                {
                    s.Module->ActiveRetainerId = 56;
                    changed = true;
                }
                return s.Memory.Copy(address, target);
            }
            Check(!RetainerInventoryReader.TryRead((nint)s.Roster, s.Ui, s.Address, DateTimeOffset.UtcNow, out _, out _, out _, Copy));
        });
        test("Retainer cross-page mutation rejects composite counts and unloaded pages fail closed", () =>
        {
            using var s = new Scenario();
            var changed = false;
            nint Address(uint type)
            {
                if (type == 12001 && !changed)
                {
                    s.Bags[6]->Items[24].Quantity++;
                    changed = true;
                }
                return s.Address(type);
            }
            Check(!RetainerInventoryReader.TryRead((nint)s.Roster, s.Ui, Address, DateTimeOffset.UtcNow, out _, out _, out _, s.Memory.Copy));
            s.Bags[0]->IsLoaded = false;
            Check(!s.Read(out _));
            s.Bags[0]->IsLoaded = true;
            s.Bags[0]->Size = 35;
            Check(!s.Read(out _));
        });
        test("Retainer broken sorting keeps own counts and raw positions without invented game order", () =>
        {
            using var s = new Scenario();
            s.Entries[1] = s.Entries[0];
            Check(s.Read(out var sample) && sample is not null && sample.Order is null);
            Check(sample!.Containers.SelectMany(x => x.Locations).Single().Quantity == 6);
            Check(sample.Present(1).Take(7).All(x => x.PositionKind == SlotPositionKind.Storage));
        });
        test("Retainer diagnostics distinguish unloaded containers from missing pointers and rejected slot layout", () =>
        {
            using var s = new Scenario();
            s.Bags[2]->IsLoaded = false;
            Check(!RetainerInventoryReader.TryRead((nint)s.Roster, s.Ui, s.Address, DateTimeOffset.UtcNow,
                out var sample, out var status, out var detail, s.Memory.Copy));
            Check(sample is null && status == RetainerReadStatus.ContainerUnavailable
                && detail is { Container: 10002, Status: InventoryContainerReadStatus.NotLoaded, Verification: false });
            s.Bags[2]->IsLoaded = true;
            var items = s.Bags[2]->Items;
            s.Bags[2]->Items = null;
            Check(!RetainerInventoryReader.TryRead((nint)s.Roster, s.Ui, s.Address, DateTimeOffset.UtcNow,
                out _, out _, out detail, s.Memory.Copy) && detail is { Container: 10002, Status: InventoryContainerReadStatus.ItemsMissing });
            s.Bags[2]->Items = items;
            items[5].Slot = 6;
            Check(!RetainerInventoryReader.TryRead((nint)s.Roster, s.Ui, s.Address, DateTimeOffset.UtcNow,
                out _, out _, out detail, s.Memory.Copy) && detail is { Container: 10002, Status: InventoryContainerReadStatus.SlotMismatch });
            items[5].Slot = 5;
            Check(RetainerInventoryReader.TryRead((nint)s.Roster, s.Ui, s.Address, DateTimeOffset.UtcNow,
                out _, out status, out detail, s.Memory.Copy) && status == RetainerReadStatus.Ready && detail is null);
        });
        test("Retainer diagnostic records verification-pass unavailability without accepting partial bags", () =>
        {
            using var s = new Scenario();
            var reads = 0;
            nint Address(uint type)
            {
                if (type == 10003 && ++reads == 2)
                    s.Bags[3]->IsLoaded = false;
                return s.Address(type);
            }
            Check(!RetainerInventoryReader.TryRead((nint)s.Roster, s.Ui, Address, DateTimeOffset.UtcNow,
                out var sample, out var status, out var detail, s.Memory.Copy));
            Check(sample is null && status == RetainerReadStatus.ContentsChanging
                && detail is { Container: 10003, Status: InventoryContainerReadStatus.NotLoaded, Verification: true });
        });
        test("Container diagnostic reports changed contents separately from a missing or invalid layout", () =>
        {
            using var s = new Scenario();
            var reads = 0;
            bool Copy(nint address, Span<byte> target)
            {
                if (address == (nint)s.Bags[6]->Items && ++reads == 2)
                    s.Bags[6]->Items[24].Quantity++;
                return s.Memory.Copy(address, target);
            }
            Check(!RetainerInventoryReader.TryRead((nint)s.Roster, s.Ui, s.Address, DateTimeOffset.UtcNow,
                out var sample, out _, out var detail, Copy));
            Check(sample is null && detail is { Container: 10006, Status: InventoryContainerReadStatus.ContentsChanged, Verification: false });
        });
        test("Retainer sort map rejects cycles excessive counts and mutation during verification", () =>
        {
            using var s = new Scenario();
            s.Module->RetainerSorter.WithOps.Tree.LongCount = 11;
            Check(!RetainerInventoryReader.TryOrder(s.Ui, 55, out _, s.Memory.Copy));
            s.Module->RetainerSorter.WithOps.Tree.LongCount = 10;
            var head = s.Module->RetainerSorter.WithOps.Tree.Head;
            head->_Parent->_Right = head->_Parent;
            s.Module->ActiveRetainerId = 56;
            Check(!RetainerInventoryReader.TryOrder(s.Ui, 56, out _, s.Memory.Copy));
            s.Module->ActiveRetainerId = 55;
            s.Module->RetainerSorter.WithOps.Tree.LongCount = 1;
            head->_Parent->_Right = head;
            var reads = 0;
            bool Copy(nint address, Span<byte> target)
            {
                if (address == (nint)head && ++reads == 2)
                    head->_Right = head;
                return s.Memory.Copy(address, target);
            }
            Check(!RetainerInventoryReader.TryOrder(s.Ui, 55, out _, Copy));
        });
    }
    private sealed class EquipmentScenario : IDisposable
    {
        public readonly Scenario Visit = new();
        public readonly InventoryContainer* Bag;
        public EquipmentScenario()
        {
            Visit.BuildFinder();
            Visit.Roster->RetainerObjectId = 123;
            Visit.Roster->Retainers[0].ClassJob = 16;
            Visit.Roster->Retainers[0].Level = 50;
            Visit.FinderItems[0]->EquippedItemIds[0] = 10;
            Bag = Visit.Memory.Alloc<InventoryContainer>();
            Bag->IsLoaded = true;
            Bag->Type = InventoryType.RetainerEquippedItems;
            Bag->Size = 14;
            Bag->Items = Visit.Memory.Alloc<InventoryItem>(14);
            for (short i = 0; i < 14; i++)
            {
                Bag->Items[i].Container = Bag->Type;
                Bag->Items[i].Slot = i;
            }
            Bag->Items[0].ItemId = 10;
            Bag->Items[0].Quantity = 1;
            Bag->Items[0].Flags = InventoryItem.ItemFlags.HighQuality;
            Bag->Items[0].Materia[0] = 1;
        }
        public bool Read(out InventoryItem[] items, GameMemoryCopy? copy = null)
            => RetainerEquipmentReader.TryRead((nint)Visit.Roster, Visit.Ui,
                type => type == 11000 ? (nint)Bag : 0, DateTimeOffset.UtcNow, out items, out _, copy ?? Visit.Memory.Copy);
        public void Dispose() => Visit.Dispose();
    }
    private sealed class Scenario : IDisposable
    {
        public readonly LocalMemory Memory = new();
        public readonly RetainerManager* Roster;
        public readonly nint Ui;
        public readonly ItemOrderModule* Module;
        public readonly InventoryContainer*[] Bags = new InventoryContainer*[8];
        public readonly ItemOrderModuleSorterItemEntry* Entries;
        public ItemFinderModule* Finder;
        public readonly ItemFinderRetainerInventory*[] FinderItems = new ItemFinderRetainerInventory*[2];
        public void BuildFinder()
        {
            var offset = typeof(UIModule).GetField("ItemFinderModule", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetCustomAttribute<FieldOffsetAttribute>()!.Value;
            Finder = (ItemFinderModule*)(Ui + offset);
            var listHead = Memory.Alloc<IStdList<ulong>.Node>();
            var first = Memory.Alloc<IStdList<ulong>.Node>();
            var second = Memory.Alloc<IStdList<ulong>.Node>();
            listHead->Next = first;
            listHead->Previous = second;
            first->Value = 55;
            first->Previous = listHead;
            first->Next = second;
            second->Value = 56;
            second->Previous = first;
            second->Next = listHead;
            Finder->UpdatedRetainerIds.WithOps.Head = listHead;
            Finder->UpdatedRetainerIds.WithOps.Size = 2;
            var head = Memory.AllocLike(Finder->RetainerInventories.WithOps.Tree.Head);
            var a = Memory.AllocLike(head);
            var b = Memory.AllocLike(head);
            head->_Isnil = true;
            head->_Parent = head->_Left = a;
            head->_Right = b;
            a->_Parent = head;
            a->_Left = head;
            a->_Right = b;
            b->_Parent = a;
            b->_Left = b->_Right = head;
            for (var i = 0; i < 2; i++)
            {
                var node = i == 0 ? a : b;
                FinderItems[i] = Memory.Alloc<ItemFinderRetainerInventory>();
                node->_Myval.Item1 = (ulong)(55 + i);
                node->_Myval.Item2 = FinderItems[i];
                FinderItems[i]->ItemIds[0] = i == 0 ? 1000010u : 20u;
                FinderItems[i]->ItemCount[0] = (ushort)(i == 0 ? 6 : 9);
            }
            Finder->RetainerInventories.WithOps.Tree.Head = head;
            Finder->RetainerInventories.WithOps.Tree.LongCount = 2;
        }
        public bool ReadFinder(out RetainerSnapshot[] rows) => RetainerFinderReader.TryRead(Ui,
            [new(55, null), new(56, null)], DateTimeOffset.UtcNow, out rows, Memory.Copy);
        public Scenario()
        {
            Roster = Memory.Alloc<RetainerManager>();
            Roster->IsReady = true;
            for (var i = 0; i < 10; i++)
                Roster->DisplayOrder[i] = (byte)i;
            Roster->LastSelectedRetainerId = 55;
            Roster->Retainers[0].RetainerId = 55;
            Ui = (nint)Memory.Alloc<UIModule>();
            var offset = typeof(UIModule).GetField("ItemOrderModule", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)!
                .GetCustomAttribute<FieldOffsetAttribute>()!.Value;
            Module = (ItemOrderModule*)(Ui + offset);
            Module->ActiveRetainerId = 55;
            var sorter = Memory.Alloc<ItemOrderModuleSorter>();
            sorter->InventoryType = InventoryType.RetainerPage1;
            sorter->ItemsPerPage = 25;
            sorter->PercentComplete = 100;
            sorter->SortFunctionIndex = -1;
            Entries = Memory.Alloc<ItemOrderModuleSorterItemEntry>(175);
            var pointers = Memory.Alloc<nint>(175);
            for (var i = 0; i < 175; i++)
            {
                var raw = 174 - i;
                Entries[i].Page = (ushort)(raw / 25);
                Entries[i].Slot = (ushort)(raw % 25);
                pointers[i] = (nint)(Entries + i);
            }
            sorter->Items.First = (FFXIVClientStructs.Interop.Pointer<ItemOrderModuleSorterItemEntry>*)pointers;
            sorter->Items.Last = sorter->Items.First + 175;
            sorter->Items.End = sorter->Items.Last;
            var head = Memory.AllocLike(Module->RetainerSorter.WithOps.Tree.Head);
            var root = Memory.AllocLike(head);
            head->_Isnil = true;
            head->_Parent = head->_Left = head->_Right = root;
            root->_Parent = head;
            root->_Left = root->_Right = head;
            root->_Myval.Item1 = 55;
            root->_Myval.Item2 = sorter;
            Module->RetainerSorter.WithOps.Tree.Head = head;
            Module->RetainerSorter.WithOps.Tree.LongCount = 1;
            for (var page = 0; page < 8; page++)
            {
                var capacity = page == 7 ? 18 : 25;
                var type = page == 7 ? 12001 : 10000 + page;
                var bag = Bags[page] = Memory.Alloc<InventoryContainer>();
                bag->Type = (InventoryType)type;
                bag->Size = capacity;
                bag->IsLoaded = true;
                bag->Items = Memory.Alloc<InventoryItem>(capacity);
                for (var slot = 0; slot < capacity; slot++)
                {
                    bag->Items[slot].Container = (InventoryType)type;
                    bag->Items[slot].Slot = (short)slot;
                }
            }
            Bags[6]->Items[24].ItemId = 3810;
            Bags[6]->Items[24].Quantity = 6;
            Bags[6]->Items[24].Flags = InventoryItem.ItemFlags.HighQuality;
            Bags[7]->Items[0].ItemId = 2; // 雇员水晶固定ID，零数量也必须是已知空格。
        }
        public nint Address(uint type) => (nint)Bags[type == 12001 ? 7 : type - 10000];
        public bool Read(out RetainerSnapshot? sample) => RetainerInventoryReader.TryRead((nint)Roster, Ui, Address,
            DateTimeOffset.UtcNow, out sample, out _, out _, Memory.Copy);
        public void Dispose() => Memory.Dispose();
    }
    private sealed class LocalMemory : IDisposable
    {
        private readonly List<(nint Address, int Bytes)> allocations = [];
        public T* Alloc<T>(int count = 1) where T : unmanaged
        {
            var size = count * sizeof(T);
            var address = (nint)NativeMemory.AllocZeroed((nuint)size);
            allocations.Add((address, size));
            return (T*)address;
        }
        public T* AllocLike<T>(T* _) where T : unmanaged => Alloc<T>();
        public bool Copy(nint address, Span<byte> destination)
        {
            var length = destination.Length;
            if (!allocations.Any(x => address >= x.Address && address - x.Address + length <= x.Bytes))
                return false;
            new ReadOnlySpan<byte>((void*)address, destination.Length).CopyTo(destination);
            return true;
        }
        public void Dispose()
        {
            foreach (var allocation in allocations)
                NativeMemory.Free((void*)allocation.Address);
        }
    }
}
