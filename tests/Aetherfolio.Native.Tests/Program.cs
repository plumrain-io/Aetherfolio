using System.Runtime.InteropServices;

using Aetherfolio.Core;
using Aetherfolio.Game;

using Dalamud.Game.Inventory;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

static class NativeReadTests
{
    private unsafe delegate void InventoryTest(InventoryContainer* container, InventoryItem* items);
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Native read boundary assertion failed.");
    }

    public static unsafe void Register(Action<string, Action> test)
    {
        test("Inventory reads accept only the audited container and item contracts", () =>
        {
            Check(NativeInventoryCompatibility.IsSupported(
                typeof(InventoryManager),
                typeof(InventoryContainer),
                typeof(InventoryItem),
                typeof(InventoryType),
                typeof(GameInventoryType)));
            Check(!NativeInventoryCompatibility.IsSupported(
                typeof(object),
                typeof(InventoryContainer),
                typeof(InventoryItem),
                typeof(InventoryType),
                typeof(GameInventoryType)));
        });
        test("Backpack order accepts the installed item-order fields without a global commit match", () =>
        {
            static bool Supported(Type? ui = null, Type? module = null, Type? sorter = null,
                Type? entry = null, Type? inventoryType = null)
                => NativeItemOrderCompatibility.SupportsBackpack(ui ?? typeof(UIModule),
                    module ?? typeof(ItemOrderModule), sorter ?? typeof(ItemOrderModuleSorter),
                    entry ?? typeof(ItemOrderModuleSorterItemEntry), inventoryType ?? typeof(InventoryType));

            Check(Supported());
            Check(!Supported(ui: typeof(object)) && !Supported(module: typeof(object))
                && !Supported(sorter: typeof(object)) && !Supported(entry: typeof(object))
                && !Supported(inventoryType: typeof(object)));
        });
        test("Retainer reads use an independent audited contract", () =>
        {
            Check(NativeRetainerCompatibility.IsSupported(
                typeof(RetainerManager),
                typeof(UIModule),
                typeof(ItemFinderModule),
                typeof(ItemFinderRetainerInventory),
                typeof(ItemOrderModule),
                typeof(ItemOrderModuleSorter),
                typeof(ItemOrderModuleSorterItemEntry),
                typeof(InventoryManager),
                typeof(InventoryContainer),
                typeof(InventoryItem),
                typeof(InventoryType),
                typeof(GameInventoryType)));
            Check(!NativeRetainerCompatibility.IsSupported(
                typeof(object),
                typeof(UIModule),
                typeof(ItemFinderModule),
                typeof(ItemFinderRetainerInventory),
                typeof(ItemOrderModule),
                typeof(ItemOrderModuleSorter),
                typeof(ItemOrderModuleSorterItemEntry),
                typeof(InventoryManager),
                typeof(InventoryContainer),
                typeof(InventoryItem),
                typeof(InventoryType),
                typeof(GameInventoryType)));
        });
        test("Item order mapping accepts one stable complete 140-slot permutation", () => WithOrderMap((ui, order) =>
        {
            Check(InventoryOrderReader.TryRead(ui, out var actual, Copy));
            Check(actual.Length == order.Length && actual.SequenceEqual(order));
        }));
        test("Item order mapping rejects duplicate and changing slot entries", () =>
        {
            WithOrderMap((ui, order) => Check(!InventoryOrderReader.TryRead(ui, out _, Copy)), duplicate: true);
            WithOrderMap((ui, expected) =>
            {
                var vectorAddress = (nint)ui + ItemOrderModuleOffset();
                var module = ReadStruct<ItemOrderModule>(vectorAddress, Copy);
                var sorter = ReadStruct<ItemOrderModuleSorter>((nint)module.InventorySorter, Copy);
                var firstEntry = (nint*)sorter.Items.First;
                var reads = 0;
                bool ChangeDuringVerification(nint address, Span<byte> target)
                {
                    if (address == (nint)firstEntry && ++reads == 2)
                    {
                        var changed = (ItemOrderModuleSorterItemEntry*)firstEntry[77];
                        changed->Page = 9;
                    }
                    return Copy(address, target);
                }
                Check(!InventoryOrderReader.TryRead(ui, out _, ChangeDuringVerification));
            });
        });
        test("Armoury sorters are individually mapped at their own capacities in an order independent of the module", () =>
        {
            Check(NativeItemOrderCompatibility.SupportsArmory(typeof(UIModule), typeof(ItemOrderModule),
                typeof(ItemOrderModuleSorter), typeof(ItemOrderModuleSorterItemEntry), typeof(InventoryType)));
            Check(!NativeItemOrderCompatibility.SupportsArmory(typeof(UIModule), typeof(object),
                typeof(ItemOrderModuleSorter), typeof(ItemOrderModuleSorterItemEntry), typeof(InventoryType)));
            // 合成与宿主布局相同的模块，不调用游戏排序或获取容器函数。
            uint[] fields = [3500, 3201, 3202, 3203, 3205, 3206, 3200, 3207, 3208, 3209, 3300, 3400];
            WithOrderMap((ui, _) =>
            {
                var module = (ItemOrderModule*)(ui + ItemOrderModuleOffset());
                var fieldsStart = (nint*)((byte*)module + 0x50);
                var sorter = module->InventorySorter;
                for (var field = 0; field < fields.Length; field++)
                {
                    var id = fields[field];
                    fieldsStart[field] = (nint)sorter;
                    SetArmoryOrder(sorter, id);
                    var orders = InventoryOrderReader.ReadArmory(ui, fields, Copy);
                    var capacity = ArmoryInventory.Capacity(id);
                    Check(orders.Count == 1 && orders[id].Select(x => x.Slot).SequenceEqual(Enumerable.Range(0, capacity).Reverse()));
                    fieldsStart[field] = 0;
                }
            });
        });
        test("Armoury order drops only the invalid or changing page while stable rings remain usable", () =>
            WithOrderMap((ui, expected) => WithOrderMap((second, other) =>
            {
                var offset = ItemOrderModuleOffset();
                var module = (ItemOrderModule*)(ui + offset);
                var main = module->InventorySorter;
                var rings = ((ItemOrderModule*)(second + offset))->InventorySorter;
                module->ArmouryMainHandSorter = main;
                module->ArmouryRingsSorter = rings;
                SetArmoryOrder(rings, 3300);
                SetArmoryOrder(main, 3500);
                uint[] ids = [3500, 3300, 3204];
                void OnlyRings(GameMemoryCopy copy)
                    => Check(InventoryOrderReader.ReadArmory(ui, ids, copy).Keys.Single() == 3300);
                Check(InventoryOrderReader.ReadArmory(ui, ids, Copy).Count == 2);
                main->InventoryType = InventoryType.ArmoryRings;
                OnlyRings(Copy);
                main->InventoryType = InventoryType.ArmoryMainHand;
                main->ItemsPerPage = 35;
                OnlyRings(Copy);
                main->ItemsPerPage = 50;
                main->PercentComplete = 99;
                OnlyRings(Copy);
                main->PercentComplete = 100;
                var first = (ItemOrderModuleSorterItemEntry*)((nint*)main->Items.First)[0];
                first->Slot = 48;
                OnlyRings(Copy);
                first->Slot = 49;
                first->Page = 1;
                OnlyRings(Copy);
                first->Page = 0;
                var reads = 0;
                OnlyRings((address, target) =>
                {
                    if (address == (nint)first && ++reads == 2)
                        first->Slot = 2;
                    return Copy(address, target);
                });
                first->Slot = 49;
                reads = 0;
                OnlyRings((address, target) =>
                {
                    if (address == (nint)module && ++reads == 2)
                        module->ArmouryMainHandSorter = null;
                    return Copy(address, target);
                });
            })));
        test("Checked process copy rejects low and empty ranges", () =>
        {
            Check(!CheckedGameMemory.Copy((nint)0x1000, new byte[8]));
            Check(!CheckedGameMemory.Copy((nint)0x10000, Span<byte>.Empty));
            Check(!InventoryOrderReader.TryRead(0, out _));
            Check(!InventoryOrderReader.TryRead((nint)0x1000, out _));
        });
        test("Checked inventory copies isolate marks on two identical rings and never publish rejected samples", () =>
        {
            WithInventory(0, 35, (container, items) =>
            {
                items[0] = Item(0, 0, 42, 1, InventoryItem.ItemFlags.None);
                items[1] = Item(0, 1, 42, 1, InventoryItem.ItemFlags.None);
                items[1].Stains[0] = 2;
                items[1].Materia[0] = 10;
                items[1].GlamourId = 77;
                items[1].SpiritbondOrCollectability = 10000;
                var instances = new List<ObservedEquipment>();
                Check(InventoryContainerReader.TryRead((nint)container, 0, 35, out _, out _, Copy, instances));
                if (InventoryContainerReader.SupportsInstanceMarks)
                    Check(instances.Single() == new ObservedEquipment(0, 1, new(42),
                        InstanceMark.Dyed | InstanceMark.Melded | InstanceMark.Glamoured | InstanceMark.Bonded));
                else
                    Check(instances.Count == 0);
                items[1].Slot = 2;
                instances.Clear();
                Check(!InventoryContainerReader.TryRead((nint)container, 0, 35, out _, out _, Copy, instances) && instances.Count == 0);
            });
        });
        test("Armoury page contract covers actual gear categories excluding belts and equipped gear", () =>
        {
            Check(NativeInventoryCompatibility.SupportsArmory(typeof(InventoryType))
                && !NativeInventoryCompatibility.SupportsArmory(typeof(object)));
            uint[] types = [3500, 3200, 3201, 3202, 3203, 3205, 3206, 3207, 3208, 3209, 3300, 3400];
            Check(ArmoryInventory.Containers.SequenceEqual(types));
            foreach (var type in types)
            {
                var capacity = type is 3500 or 3300 ? 50 : type == 3400 ? 26 : 35;
                WithInventory(type, capacity, (container, items) =>
                {
                    items[0] = Item(type, 0, 42, 1, InventoryItem.ItemFlags.HighQuality);
                    items[1] = Item(type, 1, 42, 1, InventoryItem.ItemFlags.Collectable);
                    Check(InventoryContainerReader.TryRead((nint)container, type, capacity, out var slots, Copy));
                    Check(slots[0].Item == new ItemKey(42, true) && slots[1].Excluded);
                    Check(!InventoryContainerReader.TryRead((nint)container, type, capacity + 1, out _, Copy));
                    container->IsLoaded = false;
                    Check(!InventoryContainerReader.TryRead((nint)container, type, capacity, out _, Copy));
                });
            }
            Check(!InventoryContainerReader.TryRead(0, 3204, 35, out _, out var reason) && reason == InventoryContainerReadStatus.UnsupportedLayout);
            Check(ArmoryInventory.Capacity(1000) == 0);
        });
        test("Equipped container uses only the local character's 14 fixed slots and original item quality", () =>
        {
            Check(NativeInventoryCompatibility.SupportsEquipped(typeof(InventoryType))
                && !NativeInventoryCompatibility.SupportsEquipped(typeof(object))
                && !NativeInventoryCompatibility.SupportsEquipped(typeof(InventoryItem.ItemFlags)));
            Check(!InventoryContainerReader.TryRead(0, 11000, 14, out _, out var status)
                && status == InventoryContainerReadStatus.UnsupportedLayout);
            Check(!InventoryContainerReader.TryRead(0, 1000, 13, out _, out status)
                && status == InventoryContainerReadStatus.UnsupportedLayout);
            WithInventory(1000, 14, (container, items) =>
            {
                items[0] = Item(1000, 0, 42, 1, InventoryItem.ItemFlags.None);
                items[5] = Item(1000, 5, 43, 1, InventoryItem.ItemFlags.None);
                items[7] = Item(1000, 7, 44, 1, InventoryItem.ItemFlags.Collectable);
                items[11] = Item(1000, 11, 45, 1, InventoryItem.ItemFlags.HighQuality);
                items[13] = Item(1000, 13, 46, 1, InventoryItem.ItemFlags.None);
                Check(InventoryContainerReader.TryRead((nint)container, 1000, 14, out var slots, Copy));
                var equipped = new StorageContainer("equipped", 0, 1000, 14, DataQuality.Fresh, true, SlotPositionKind.Display, slots);
                Check(equipped.Locations.Select(x => x.Item).SequenceEqual([new ItemKey(42), new(45, true), new(46)]));
                Check(slots[5].Excluded && slots[7].Excluded && slots[12].Item is null);
            });
        });
        test("Unloaded, stacked or changing equipped slots are not published as holdings", () => WithInventory(1000, 14, (container, items) =>
        {
            container->IsLoaded = false;
            Check(!InventoryContainerReader.TryRead((nint)container, 1000, 14, out _, out var status, Copy)
                && status == InventoryContainerReadStatus.NotLoaded);
            container->IsLoaded = true;
            items[0] = Item(1000, 0, 42, 2, InventoryItem.ItemFlags.None);
            Check(!InventoryContainerReader.TryRead((nint)container, 1000, 14, out _, out status, Copy)
                && status == InventoryContainerReadStatus.QuantityInvalid);
            items[0].Quantity = 1;
            var reads = 0;
            bool EquipAnother(nint address, Span<byte> target)
            {
                if (address == (nint)items && ++reads == 2)
                    items[0].ItemId = 43;
                return Copy(address, target);
            }
            Check(!InventoryContainerReader.TryRead((nint)container, 1000, 14, out var cells, out status, EquipAnother)
                && status == InventoryContainerReadStatus.ContentsChanged && cells.Length == 0);
        }));
        test("Container reader returns stable slot data without virtual calls", () => WithInventory(0, 35, (container, items) =>
        {
            items[4] = Item(0, 4, 3810, 12, InventoryItem.ItemFlags.HighQuality);
            Check(InventoryContainerReader.TryRead((nint)container, 0, 35, out var slots, Copy));
            Check(slots.Length == 35 && slots[4].Item == new Aetherfolio.Core.ItemKey(3810, true) && slots[4].Quantity == 12);
            Check(slots[3].Item is null && slots[3].Quantity == 0);
        }));
        test("Unloaded and inconsistent containers fail closed", () =>
        {
            WithInventory(0, 35, (container, items) =>
            {
                container->IsLoaded = false;
                Check(!InventoryContainerReader.TryRead((nint)container, 0, 35, out var slots, Copy) && slots.Length == 0);
                container->IsLoaded = true;
                items[1] = Item(0, 2, 33, 1, InventoryItem.ItemFlags.None);
                Check(!InventoryContainerReader.TryRead((nint)container, 0, 35, out slots, Copy));
                Check(!InventoryContainerReader.TryRead((nint)container, 99, 35, out slots, Copy));
            });
        });
        test("Crystal fixed item with zero quantity is a known empty slot", () => WithInventory((uint)InventoryType.Crystals, 18, (container, items) =>
        {
            items[0] = Item((uint)InventoryType.Crystals, 0, 2, 0, InventoryItem.ItemFlags.None);
            Check(InventoryContainerReader.TryRead((nint)container, (uint)InventoryType.Crystals, 18, out var slots, Copy));
            Check(slots.Length == 18 && slots[0].Item is null && slots[0].Quantity == 0);
        }));
        test("Malformed item records and changing snapshots are rejected", () =>
        {
            WithInventory(0, 35, (container, items) =>
            {
                items[0] = Item(0, 0, 0, 1, InventoryItem.ItemFlags.None);
                Check(!InventoryContainerReader.TryRead((nint)container, 0, 35, out _, Copy));
            });
            WithInventory(0, 35, (container, items) =>
            {
                items[0] = Item(0, 0, 8, 1, InventoryItem.ItemFlags.None);
                var reads = 0;
                bool MutateBetweenCopies(nint address, Span<byte> target)
                {
                    if (address == (nint)items)
                    {
                        if (reads++ == 1)
                            items[0].Quantity++;
                    }
                    return Copy(address, target);
                }
                Check(!InventoryContainerReader.TryRead((nint)container, 0, 35, out _, MutateBetweenCopies));
            });
        });
        if (OperatingSystem.IsWindows())
            test("Windows ReadProcessMemory path copies only the requested local span", () =>
        {
            var source = stackalloc byte[8];
            for (var i = 0; i < 8; i++)
                source[i] = (byte)(i * 13);
            Span<byte> destination = stackalloc byte[8];
            Check(CheckedGameMemory.Copy((nint)source, destination));
            for (var i = 0; i < 8; i++)
                Check(destination[i] == source[i]);
            Check(!CheckedGameMemory.Copy(unchecked((nint)0x7FFFFFFFFFFF), destination));
        });
        else
            Console.WriteLine("SKIP Windows ReadProcessMemory success path: run this suite on Windows to validate it.");
    }

    private static unsafe InventoryItem Item(uint container, short slot, uint id, int quantity, InventoryItem.ItemFlags flags)
        => new()
        {
            Container = (InventoryType)container,
            Slot = slot,
            ItemId = id,
            Quantity = quantity,
            Flags = flags
        };

    private static unsafe int ItemOrderModuleOffset()
        => typeof(FFXIVClientStructs.FFXIV.Client.UI.UIModule)
            .GetField("ItemOrderModule", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)!
            .GetCustomAttributes(typeof(FieldOffsetAttribute), false).Cast<FieldOffsetAttribute>().Single().Value;

    private static unsafe T ReadStruct<T>(nint address, GameMemoryCopy copy) where T : unmanaged
    {
        Check(CheckedGameMemory.Read(address, out T value, copy));
        return value;
    }

    private static unsafe bool Copy(nint address, Span<byte> destination)
    {
        if (address == 0 || destination.Length == 0)
            return false;
        new ReadOnlySpan<byte>((void*)address, destination.Length).CopyTo(destination);
        return true;
    }

    private static unsafe void WithInventory(uint type, int capacity, InventoryTest body)
    {
        var container = (InventoryContainer*)NativeMemory.AllocZeroed((nuint)sizeof(InventoryContainer));
        var items = (InventoryItem*)NativeMemory.AllocZeroed((nuint)(capacity * sizeof(InventoryItem)));
        try
        {
            container->Items = items;
            container->Type = (InventoryType)type;
            container->Size = capacity;
            container->IsLoaded = true;
            for (var i = 0; i < capacity; i++)
                items[i] = Item(type, (short)i, 0, 0, InventoryItem.ItemFlags.None);
            body(container, items);
        }
        finally
        {
            NativeMemory.Free(items);
            NativeMemory.Free(container);
        }
    }

    private static unsafe void SetArmoryOrder(ItemOrderModuleSorter* sorter, uint id)
    {
        var capacity = ArmoryInventory.Capacity(id);
        sorter->InventoryType = (InventoryType)id;
        sorter->ItemsPerPage = capacity;
        sorter->Items.Last = sorter->Items.First + capacity;
        for (var i = 0; i < capacity; i++)
        {
            var entry = (ItemOrderModuleSorterItemEntry*)((nint*)sorter->Items.First)[i];
            entry->Page = 0;
            entry->Slot = (ushort)(capacity - 1 - i);
        }
    }

    private static unsafe void WithOrderMap(Action<nint, InventorySlotAddress[]> body, bool duplicate = false)
    {
        const int count = 140;
        var moduleOffset = ItemOrderModuleOffset();
        var ui = (byte*)NativeMemory.AllocZeroed((nuint)(moduleOffset + sizeof(ItemOrderModule)));
        var sorter = (ItemOrderModuleSorter*)NativeMemory.AllocZeroed((nuint)sizeof(ItemOrderModuleSorter));
        var entries = (ItemOrderModuleSorterItemEntry*)NativeMemory.AllocZeroed((nuint)(count * sizeof(ItemOrderModuleSorterItemEntry)));
        var pointers = (nint*)NativeMemory.AllocZeroed((nuint)(count * sizeof(nint)));
        try
        {
            var expected = new InventorySlotAddress[count];
            for (var i = 0; i < count; i++)
            {
                var page = (ushort)(i / 35);
                var slot = (ushort)(i % 35);
                entries[i].Page = page;
                entries[i].Slot = slot;
                pointers[i] = (nint)(entries + i);
                expected[i] = new(page, slot);
            }
            if (duplicate)
                entries[count - 1].Slot = entries[0].Slot;
            sorter->InventoryType = InventoryType.Inventory1;
            sorter->ItemsPerPage = 35;
            sorter->SortFunctionIndex = -1;
            sorter->PercentComplete = 100;
            sorter->Items.First = (FFXIVClientStructs.Interop.Pointer<ItemOrderModuleSorterItemEntry>*)pointers;
            sorter->Items.Last = sorter->Items.First + count;
            sorter->Items.End = sorter->Items.Last;
            var module = new ItemOrderModule { InventorySorter = sorter };
            MemoryMarshal.Write(new Span<byte>(ui + moduleOffset, sizeof(ItemOrderModule)), in module);
            body((nint)ui, expected);
        }
        finally
        {
            NativeMemory.Free(pointers);
            NativeMemory.Free(entries);
            NativeMemory.Free(sorter);
            NativeMemory.Free(ui);
        }
    }
}

static class Program
{
    public static int Main()
    {
        var tests = new List<(string Name, Action Run)>();
        LocalTableImGuiTests.Register((name, run) => tests.Add((name, run)));
        AdaptiveWorkspaceTests.Register((name, run) => tests.Add((name, run)));
        ItemListTableImGuiTests.Register((name, run) => tests.Add((name, run)));
        InputControlImGuiTests.Register((name, run) => tests.Add((name, run)));
        ActionFeedbackTests.Register((name, run) => tests.Add((name, run)));
        TooltipLifecycleImGuiTests.Register((name, run) => tests.Add((name, run)));
        ItemNameGestureImGuiTests.Register((name, run) => tests.Add((name, run)));
        TextChoiceImGuiTests.Register((name, run) => tests.Add((name, run)));
        ItemDetailLayoutImGuiTests.Register((name, run) => tests.Add((name, run)));
        WorkspaceWindowTests.Register((name, run) => tests.Add((name, run)));
        SettingsAboutImGuiTests.Register((name, run) => tests.Add((name, run)));
        FloatingLauncherImGuiTests.Register((name, run) => tests.Add((name, run)));
        CollectionReaderTests.Register((name, run) => tests.Add((name, run)));
        NativeReadTests.Register((name, run) => tests.Add((name, run)));
        NativeItemTooltipTests.Register((name, run) => tests.Add((name, run)));
        DiagnosticTraceTests.Register((name, run) => tests.Add((name, run)));
        AchievementProgressReaderTests.Register((name, run) => tests.Add((name, run)));
        NativeAchievementCompatibilityTests.Register((name, run) => tests.Add((name, run)));
        NativeNotebookProgressCompatibilityTests.Register((name, run) => tests.Add((name, run)));
        NativeNotebookCompatibilityTests.Register((name, run) => tests.Add((name, run)));
        RetainerReadTests.Register((name, run) => tests.Add((name, run)));
        RetainerMarketReadTests.Register((name, run) => tests.Add((name, run)));
        SaddlebagReadTests.Register((name, run) => tests.Add((name, run)));
        GatheringScheduleReaderTests.Register((name, run) => tests.Add((name, run)));
        GatheringNodePositionTests.Register((name, run) => tests.Add((name, run)));
        VendorEntryGraphTests.Register((name, run) => tests.Add((name, run)));
        VendorScriptLinkTests.Register((name, run) => tests.Add((name, run)));
        SpecialShopCostReaderTests.Register((name, run) => tests.Add((name, run)));
        tests.Add(("Company rank names use localized singular fallback and preserve distinct gender forms", () =>
        {
            if (VendorConditionReader.RankName("", "二等漩兵", "", "二等漩兵") != "二等漩兵"
                || VendorConditionReader.RankName(" Male ", "ignored", "Female", "ignored") != "Male / Female"
                || VendorConditionReader.RankName(null, null, "", " Female ") != "Female"
                || VendorConditionReader.RankName("", "", "", "") != ""
                || VendorConditionReader.FestivalName("庆典", 0) != "庆典"
                || VendorConditionReader.FestivalName("庆典", 3) != "庆典 #3"
                || VendorConditionReader.FestivalName("", 3) != "#3")
                throw new Exception("Company rank localization failed.");
        }
        ));
        tests.Add(("Collectable currency identifiers resolve to scrip items and unknown values stay unresolved", () =>
        {
            if (CollectableRewardReader.ScripItemId(2) != 33913 || CollectableRewardReader.ScripItemId(4) != 33914
                || CollectableRewardReader.ScripItemId(6) != 41784 || CollectableRewardReader.ScripItemId(7) != 41785
                || CollectableRewardReader.ScripItemId(0) is not null || CollectableRewardReader.ScripItemId(5) is not null
                || CollectableRewardReader.ScripItemId(65535) is not null)
                throw new Exception("Collectable currency resolution failed.");
        }
        ));
        tests.Add(("Unknown collectable reward types and absent rows do not query an unrelated sheet", () =>
        {
            if (CollectableRewardReader.Read(null!, 0, 1) is not null || CollectableRewardReader.Read(null!, 3, 1) is not null
                || CollectableRewardReader.Read(null!, 1, 0) is not null || CollectableRewardReader.Read(null!, 2, 0) is not null)
                throw new Exception("Unknown reward type or absent row was accepted.");
        }
        ));
        RecipeProgressReaderTests.Register((name, run) => tests.Add((name, run)));
        RecipeNotebookCategoryReaderTests.Register((name, run) => tests.Add((name, run)));
        EquipmentJobReaderTests.Register((name, run) => tests.Add((name, run)));
        NotebookAgentReaderTests.Register((name, run) => tests.Add((name, run)));
        RetainerInteractionTests.Register((name, run) => tests.Add((name, run)));
        RetainerAutomationFlowTests.Register((name, run) => tests.Add((name, run)));
        SqliteStaticGameIndexTests.Register((name, run) => tests.Add((name, run)));
        var failures = 0;
        foreach (var test in tests)
        {
            try
            {
                test.Run();
                Console.WriteLine($"PASS {test.Name}");
            }
            catch (Exception exception)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {test.Name}: {exception.GetType().Name} {exception.Message}");
            }
        }
        Console.WriteLine($"{tests.Count - failures}/{tests.Count} passed; runtime={RuntimeInformation.FrameworkDescription}.");
        return failures == 0 ? 0 : 1;
    }
}
