using System.Runtime.InteropServices;
using System.Text;

using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Integrations;

using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;

using InteropGenerator.Runtime;

using Lumina.Text.ReadOnly;

static unsafe class RetainerInteractionTests
{
    private static int callbackCalls;
    private static bool callbackPayloadValid, callbackClosesUnit;
    private static byte callbackResult;

    [UnmanagedCallersOnly]
    private static byte Callback(AtkUnitBase* unit, uint count, AtkValue* values, byte close)
    {
        callbackCalls++;
        callbackPayloadValid = count == 4 && close == 1 && values[0].Type == AtkValueType.Int && values[0].Int == 2
            && values[1].Type == AtkValueType.UInt && values[1].UInt == 1
            && values[2].Type == AtkValueType.Undefined && values[3].Type == AtkValueType.Undefined;
        if (callbackClosesUnit)
            unit->IsVisible = false;
        return callbackResult;
    }

    private static nint CallbackPointer => (nint)(delegate* unmanaged<AtkUnitBase*, uint, AtkValue*, byte, byte>)&Callback;

    private static AtkValue[] Selection() => [new() { Type = AtkValueType.Int, Int = 2 },
        new() { Type = AtkValueType.UInt, UInt = 1 }, default, default];

    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Retainer interaction assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Retainer callback return is dispatch only and delayed UI observation never repeats selection", () =>
        {
            foreach (var result in new byte[] { 0, 1 })
            {
                using var memory = new Memory();
                var unit = memory.Alloc<AtkUnitBase>();
                Ready(unit);
                callbackCalls = 0;
                callbackResult = result;
                callbackClosesUnit = false;
                var at = DateTimeOffset.UnixEpoch;
                var run = new RetainerRefreshRun();
                Check(run.Start(1, [55], at));
                var list = new RetainerRefreshObservation(1, true, true, false, false, 0, null, false, false);
                Check(run.Next(list, at.AddMilliseconds(300)) == RetainerRefreshAction.Select);
                Check(RetainerUiCallback.TryDispatch((nint)unit, Selection(), CallbackPointer, memory.Copy));
                Check(callbackCalls == 1 && callbackPayloadValid);
                run.Sent(RetainerRefreshAction.Select, at.AddMilliseconds(300), 0);
                for (var i = 1; i <= 100; i++)
                    Check(run.Next(list, at.AddMilliseconds(300 + i * 100)) is null);
                Check(run.Phase == RetainerRefreshPhase.WaitingForMenu && run.Completed == 0 && callbackCalls == 1);
                var menu = list with
                {
                    ListOpen = false,
                    MenuReady = true,
                    ActiveToken = 55
                };
                Check(run.Next(menu, at.AddSeconds(11)) == RetainerRefreshAction.OpenInventory);
                run.Sent(RetainerRefreshAction.OpenInventory, at.AddSeconds(11), 0);
                Check(run.Next(menu, at.AddSeconds(12)) is null && callbackCalls == 1);
            }
        });
        test("Retainer dispatched selection times out without observed transition instead of retrying", () =>
        {
            using var memory = new Memory();
            var unit = memory.Alloc<AtkUnitBase>();
            Ready(unit);
            callbackCalls = 0;
            callbackResult = 0;
            callbackClosesUnit = false;
            var at = DateTimeOffset.UnixEpoch;
            var run = new RetainerRefreshRun();
            Check(run.Start(1, [55], at));
            Check(RetainerUiCallback.TryDispatch((nint)unit, Selection(), CallbackPointer, memory.Copy));
            run.Sent(RetainerRefreshAction.Select, at, 0);
            var list = new RetainerRefreshObservation(1, true, true, false, false, 0, null, false, false);
            Check(run.Next(list, at.AddSeconds(29)) is null && run.Active);
            Check(run.Next(list, at.AddSeconds(30)) is null && run.FailureKey == "retainer.refresh.timeout");
            Check(run.Next(list, at.AddSeconds(31)) is null && callbackCalls == 1);
        });
        test("Retainer callback rejects invalid preflight and does not reread a window destroyed during dispatch", () =>
        {
            using var memory = new Memory();
            var unit = memory.Alloc<AtkUnitBase>();
            Ready(unit);
            callbackCalls = 0;
            Check(!RetainerUiCallback.TryDispatch(123, Selection(), CallbackPointer, memory.Copy));
            Check(!RetainerUiCallback.TryDispatch((nint)unit, Selection(), 0, memory.Copy));
            Check(!RetainerUiCallback.TryDispatch((nint)unit, Selection(), (nint)unit, memory.Copy));
            unit->IsVisible = false;
            Check(!RetainerUiCallback.TryDispatch((nint)unit, Selection(), CallbackPointer, memory.Copy));
            Check(callbackCalls == 0);
            Ready(unit);
            var reads = 0;
            bool BeforeDispatchOnly(nint address, Span<byte> target)
            {
                reads++;
                return callbackCalls == 0 && memory.Copy(address, target);
            }
            callbackClosesUnit = true;
            callbackResult = 0;
            try
            {
                Check(RetainerUiCallback.TryDispatch((nint)unit, Selection(), CallbackPointer, BeforeDispatchOnly));
                Check(callbackCalls == 1 && reads == 1 && !unit->IsVisible);
            }
            finally { callbackClosesUnit = false; }
        });
        test("Loaded idle retainer plugins allow actions and query only actual busy IPC", () =>
        {
            var channels = new List<string>();
            var interlock = new RetainerAutomationInterlock(_ => new(true, "1.0"), channel =>
            {
                channels.Add(channel);
                if (channel is not ("Artisan.IsBusy" or "AutoRetainer.PluginState.IsBusy"))
                    throw new Exception("Unexpected non-activity IPC query.");
                return false;
            });
            Check(interlock.Check() is null);
            Check(channels.SequenceEqual(["Artisan.IsBusy", "AutoRetainer.PluginState.IsBusy"]));
            Check(new RetainerAutomationInterlock(_ => null, _ => throw new Exception()).Check() is null);
        });
        test("Panel probes only two busy channels and never grants a later action", () =>
        {
            object? value = false;
            var calls = 0;
            var guard = new RetainerAutomationInterlock(_ => new(true, "9.9"), _ => { calls++; return value; });
            var rows = guard.ReadPanel();
            Check(rows is [{ Name: "Artisan", Busy: false }, { Name: "AutoRetainer", Busy: false }] && calls == 2);
            value = true;
            Check(guard.Check() == "retainer.refresh.otherPlugin" && rows[0].Busy == false);
            foreach (var incompatible in new object?[] { null, "false", 0 })
            {
                value = incompatible;
                Check(guard.ReadPanel().All(x => x.State == IntegrationState.Incompatible && x.Busy == null));
                Check(guard.Check() == "retainer.refresh.ipcUnavailable");
            }
            var absent = new RetainerAutomationInterlock(name => name == "Artisan" ? null : new(false, "1"), _ => throw new Exception());
            Check(absent.ReadPanel() is [{ State: IntegrationState.NotInstalled }, { State: IntegrationState.DisabledOrUnavailable }]);
            Check(absent.Check() is null);
            var failing = new RetainerAutomationInterlock(_ => new(true, "1"),
                channel => channel == "Artisan.IsBusy" ? throw new InvalidOperationException() : false);
            Check(failing.ReadPanel() is [{ State: IntegrationState.Error, Busy: null }, { Busy: false }]);
            Check(failing.Check() == "retainer.refresh.ipcUnavailable");
        });
        test("Retainer plugin activity is checked fresh and only actual busy tasks block", () =>
        {
            foreach (var busyChannel in new[] { "Artisan.IsBusy", "AutoRetainer.PluginState.IsBusy" })
            {
                var busy = true;
                var interlock = new RetainerAutomationInterlock(_ => new(true, "1.0"), channel => busy && channel == busyChannel);
                Check(interlock.Check() == "retainer.refresh.otherPlugin");
                busy = false;
                Check(interlock.Check() is null);
                busy = true;
                Check(interlock.Check() == "retainer.refresh.otherPlugin");
            }
        });
        test("Unavailable activity IPC fails explicitly without modifying another plugin", () =>
        {
            var interlock = new RetainerAutomationInterlock(name => name == "AutoRetainer" ? new(true, "1.0") : null,
                _ => throw new InvalidOperationException("Unavailable IPC"));
            Check(interlock.Check() == "retainer.refresh.ipcUnavailable");
        });
        test("Retainer interaction validates installed UI layout separately from passive inventory contracts", () =>
        {
            Check(NativeRetainerRefreshCompatibility.IsSupported(typeof(AtkUnitBase), typeof(AddonSelectString), typeof(PopupMenu), typeof(AtkValue)));
            Check(!NativeRetainerRefreshCompatibility.IsSupported(typeof(object), typeof(AddonSelectString), typeof(PopupMenu), typeof(AtkValue)));
            Check(NativeRetainerTransferCompatibility.Supported);
            Check(NativeRetainerTransferCompatibility.TalkSupported);
        });
        test("Retainer list maps live UI order to stable identities and rejects duplicate or unknown names", () =>
        {
            using var memory = new Memory();
            var unit = memory.Alloc<AtkUnitBase>();
            Ready(unit);
            unit->AtkValuesCount = 103;
            unit->AtkValues = memory.Alloc<AtkValue>(103);
            unit->AtkValues[3] = String(memory, "Second");
            unit->AtkValues[13] = String(memory, "First");
            unit->AtkValues[11] = new()
            {
                Type = AtkValueType.Bool,
                Bool = true
            };
            unit->AtkValues[21] = new()
            {
                Type = AtkValueType.Bool,
                Bool = true
            };
            RetainerRosterEntry[] roster = [new(55, "First"), new(56, "Second")];
            Check(RetainerRefreshUiReader.Choices((nint)unit, roster, out var result, memory.Copy));
            Check(result.Select(x => x.Token).SequenceEqual([56ul, 55ul]) && result[1].Index == 1);
            unit->AtkValues[13] = String(memory, "Unknown");
            Check(!RetainerRefreshUiReader.Choices((nint)unit, roster, out _, memory.Copy));
            unit->AtkValues[13] = unit->AtkValues[3];
            Check(!RetainerRefreshUiReader.Choices((nint)unit, roster, out _, memory.Copy));
        });
        test("Retainer list rejects changing or disabled rows without trusting the cached roster", () =>
        {
            using var memory = new Memory();
            var unit = memory.Alloc<AtkUnitBase>();
            Ready(unit);
            unit->AtkValuesCount = 103;
            unit->AtkValues = memory.Alloc<AtkValue>(103);
            unit->AtkValues[3] = String(memory, "First");
            unit->AtkValues[11] = new()
            {
                Type = AtkValueType.Bool,
                Bool = false
            };
            Check(RetainerRefreshUiReader.Choices((nint)unit, [new(55, "First")], out var result, memory.Copy)
                && !result[0].Enabled);
            var reads = 0;
            bool Changing(nint address, Span<byte> target)
            {
                if (address == (nint)unit && ++reads == 2)
                    unit->Id++;
                return memory.Copy(address, target);
            }
            Check(!RetainerRefreshUiReader.Choices((nint)unit, [new(55, "First")], out _, Changing));
        });
        test("Retainer menu verifies both exact localized labels together and rejects duplicates", () =>
        {
            using var memory = new Memory();
            var addon = memory.Alloc<AddonSelectString>();
            Ready(&addon->AtkUnitBase);
            var menu = &addon->PopupMenu.PopupMenu;
            menu->EntryCount = 2;
            menu->EntryNames = memory.Alloc<CStringPointer>(2);
            menu->EntryNames[0] = (byte*)String(memory, "物品栏").String.Value;
            menu->EntryNames[1] = (byte*)String(memory, "退出").String.Value;
            Check(RetainerRefreshUiReader.Menu((nint)addon, Label("物品栏"), Label("退出"), out var selection, memory.Copy)
                && selection.Inventory == 0 && selection.Leave == 1);
            Check(!RetainerRefreshUiReader.Menu((nint)addon, Label("物品栏"), Label("退"), out _, memory.Copy));
            menu->EntryNames[0] = menu->EntryNames[1];
            Check(!RetainerRefreshUiReader.Menu((nint)addon, Label("退出"), Label("退出"), out _, memory.Copy));
            var invalid = memory.Alloc<byte>(2);
            invalid[0] = 0xFF;
            Check(!RetainerRefreshUiReader.ReadText((nint)invalid, out _, memory.Copy));
            Check(!RetainerRefreshUiReader.ReadText(123, out _, memory.Copy));
        });
        test("Installed retainer count template matches rendered slots and advances the production run", () =>
        {
            // 本机Addon2378原始内容；ExtractText会把kilo占位符整个丢掉。
            var template = new ReadOnlySeString(Convert.FromHexString(
                "E98193E585B7E7AEA1E79086E380805BE78EB0E4BDBFE794A8E6A08FE4BD8DEFBC9A022206E802FF022C035D"));
            var label = RetainerMenuLabel.Create(template.AsSpan());
            Check(label is not null && !label.Matches(template.ToString()));
            using var memory = new Memory();
            var addon = Menu(memory, "其他功能", "道具管理　[现使用栏位：144]", "让雇员返回");
            Check(RetainerRefreshUiReader.Menu((nint)addon, label, Label("让雇员返回"), out var selection, memory.Copy)
                && selection.Inventory == 1 && selection.Leave == 2);

            var at = DateTimeOffset.UnixEpoch;
            var run = new RetainerRefreshRun();
            Check(run.Start(1, [55], at));
            run.Sent(RetainerRefreshAction.Select, at, 0);
            var view = new RetainerRefreshObservation(1, true, false, true, false, 55, null, false, false);
            Check(run.Next(view, at.AddMilliseconds(300)) == RetainerRefreshAction.OpenInventory);
            run.Sent(RetainerRefreshAction.OpenInventory, at.AddMilliseconds(300), 0);
            Check(run.Next(view with { InventoryOpen = true }, at.AddMilliseconds(600)) is null
                && run.Phase == RetainerRefreshPhase.Reading);
        });
        test("Retainer menu reads SeString formatting and localized count templates without hardcoded labels", () =>
        {
            using var memory = new Memory();
            var addon = Menu(memory, "Other plugin", "", "");
            addon->PopupMenu.PopupMenu.EntryNames[1] = (byte*)Encoded(memory,
                "<colortype(500)>Store Items　[Slots Used: <colortype(0)>1,144]").String.Value;
            addon->PopupMenu.PopupMenu.EntryNames[2] = (byte*)Encoded(memory, "<italic(1)>Quit<italic(0)>").String.Value;
            Check(RetainerRefreshUiReader.Menu((nint)addon, Label(@"Store Items　[Slots Used: <kilo(lnum1,\,)>]"),
                Label("Quit"), out var selection, memory.Copy) && selection.Inventory == 1 && selection.Leave == 2);
        });
        test("Retainer count matching rejects missing counts altered suffixes and similar menu names", () =>
        {
            using var memory = new Memory();
            var label = Label(@"道具管理　[现使用栏位：<kilo(lnum1,\,)>]");
            foreach (var invalid in new[] { "道具管理", "道具管理帮助　[现使用栏位：144]", "道具管理　[现使用栏位：]",
                "道具管理　[现使用栏位：-1]", "道具管理　[现使用栏位：144条]", "道具管理　[现使用栏位：144]帮助",
                "道具管理　[现使用栏位：,144]", "道具管理　[现使用栏位：144,]", "道具管理　[现使用栏位：1,,144]",
                "道具管理　[现使用栏位：123456789012345]" })
            {
                var addon = Menu(memory, invalid, "让雇员返回");
                Check(!RetainerRefreshUiReader.Menu((nint)addon, label, Label("让雇员返回"), out _, memory.Copy));
            }
            foreach (var count in new[] { "0", "1", "144", "175" })
            {
                var addon = Menu(memory, $"道具管理　[现使用栏位：{count}]", "让雇员返回");
                Check(RetainerRefreshUiReader.Menu((nint)addon, label, Label("让雇员返回"), out _, memory.Copy));
            }
        });
        test("Retainer menu accepts the game warning icon on unrelated unavailable sale or equipment entries", () =>
        {
            using var memory = new Memory();
            var addon = Menu(memory, "道具管理　[现使用栏位：144]", "", "让雇员返回");
            // Addon2389等在无主手或不可出售时保留icon(63)，不能阻断道具管理。
            addon->PopupMenu.PopupMenu.EntryNames[1] = (byte*)Encoded(memory,
                "设置雇员装备　[<icon(63)>主手无装备]").String.Value;
            Check(RetainerRefreshUiReader.Menu((nint)addon, Label(@"道具管理　[现使用栏位：<kilo(lnum1,\,)>]"),
                Label("让雇员返回"), out var selection, memory.Copy) && selection.Inventory == 0 && selection.Leave == 2);
        });
        test("Retainer menu rejects duplicate dynamic choices and missing leave without choosing the first match", () =>
        {
            using var memory = new Memory();
            var label = Label(@"道具管理　[现使用栏位：<kilo(lnum1,\,)>]");
            var addon = Menu(memory, "道具管理　[现使用栏位：144]", "道具管理　[现使用栏位：145]", "让雇员返回");
            Check(!RetainerRefreshUiReader.Menu((nint)addon, label, Label("让雇员返回"), out _, memory.Copy));
            addon = Menu(memory, "道具管理　[现使用栏位：144]", "其他功能");
            Check(!RetainerRefreshUiReader.Menu((nint)addon, label, Label("让雇员返回"), out _, memory.Copy));
            addon = Menu(memory, "道具管理　[现使用栏位：144]", "让雇员返回", "");
            addon->PopupMenu.PopupMenu.EntryNames[2] = (byte*)Encoded(memory, "<colortype(500)>让雇员返回<colortype(0)>").String.Value;
            Check(!RetainerRefreshUiReader.Menu((nint)addon, label, Label("让雇员返回"), out _, memory.Copy));
        });
        test("Retainer menu rejects unreadable unterminated invalid UTF8 and malformed SeString entries", () =>
        {
            using var memory = new Memory();
            var addon = Menu(memory, "物品栏", "退出", "");
            foreach (var invalid in new byte[][] { [0xFF], [0x02, 0x48, 0x03, 0x01], [0x02, 0xFF, 0x01, 0x03] })
            {
                addon->PopupMenu.PopupMenu.EntryNames[2] = (byte*)String(memory, invalid).String.Value;
                Check(!RetainerRefreshUiReader.Menu((nint)addon, Label("物品栏"), Label("退出"), out _, memory.Copy));
            }
            addon->PopupMenu.PopupMenu.EntryNames[2] = (byte*)String(memory, new string('x', 512)).String.Value;
            Check(!RetainerRefreshUiReader.Menu((nint)addon, Label("物品栏"), Label("退出"), out _, memory.Copy));
            addon->PopupMenu.PopupMenu.EntryNames[2] = (byte*)123;
            Check(!RetainerRefreshUiReader.Menu((nint)addon, Label("物品栏"), Label("退出"), out _, memory.Copy));
        });
        test("Retainer menu rejects changed format payloads and text pointers even when visible text is unchanged", () =>
        {
            foreach (var replacePointer in new[] { false, true })
            {
                using var memory = new Memory();
                var addon = Menu(memory, "物品栏", "退出");
                var text = Encoded(memory, "<colortype(1)>物品栏<colortype(0)>");
                addon->PopupMenu.PopupMenu.EntryNames[0] = (byte*)text.String.Value;
                var reads = 0;
                bool Changing(nint address, Span<byte> target)
                {
                    if (address == (nint)addon + 0x238 && ++reads == 2)
                    {
                        if (replacePointer)
                            addon->PopupMenu.PopupMenu.EntryNames[0] = (byte*)Encoded(memory, "<colortype(2)>物品栏<colortype(0)>").String.Value;
                        else
                            ((byte*)text.String.Value)[3] = 3;
                    }
                    return memory.Copy(address, target);
                }
                Check(!RetainerRefreshUiReader.Menu((nint)addon, Label("物品栏"), Label("退出"), out _, Changing));
            }
        });
        test("Retainer menu rechecks window identity after all strings have been verified", () =>
        {
            using var memory = new Memory();
            var addon = Menu(memory, "物品栏", "退出");
            var reads = 0;
            bool Changing(nint address, Span<byte> target)
            {
                if (address == (nint)addon && target.Length == sizeof(AtkUnitBase) && ++reads == 3)
                    addon->Id++;
                return memory.Copy(address, target);
            }
            Check(!RetainerRefreshUiReader.Menu((nint)addon, Label("物品栏"), Label("退出"), out _, Changing));
        });
        test("Retainer menu rejects unproven template expressions instead of guessing a prefix", () =>
        {
            foreach (var invalid in new[] { "", " ", @"Items <kilo(lnum1,\,)> / <kilo(lnum1,\,)>",
                @"Items <kilo(lnum2,\,)>", @"Items <kilo(lnum1,x)>", "Items <string(lstr1)>", "Items <num(lnum1)>" })
                Check(Label(invalid) is null);
            using var memory = new Memory();
            var addon = Menu(memory, "物品栏", "退出");
            Check(!RetainerRefreshUiReader.Menu((nint)addon, null, Label("退出"), out _, memory.Copy));
            Check(!RetainerRefreshUiReader.Menu((nint)addon, Label("物品栏"), null, out _, memory.Copy));
        });
        test("Retainer context menu finds the current visual row after other plugins add entries", () =>
        {
            using var memory = new Memory();
            var unit = memory.Alloc<AtkUnitBase>();
            Ready(unit);
            unit->AtkValuesCount = 12;
            unit->AtkValues = memory.Alloc<AtkValue>(12);
            unit->AtkValues[0] = new()
            {
                Type = AtkValueType.UInt,
                UInt = 3
            };
            unit->AtkValues[8] = String(memory, "Other plugin");
            unit->AtkValues[9] = String(memory, "Retrieve quantity");
            unit->AtkValues[10] = String(memory, "Retrieve");
            Check(RetainerRefreshUiReader.ContextEntry((nint)unit, "Retrieve quantity", out var index, memory.Copy) && index == 1);
            unit->AtkValues[10] = unit->AtkValues[9];
            Check(!RetainerRefreshUiReader.ContextEntry((nint)unit, "Retrieve quantity", out _, memory.Copy));
            unit->AtkValues[0].UInt = 1000;
            Check(!RetainerRefreshUiReader.ContextEntry((nint)unit, "Retrieve quantity", out _, memory.Copy));
        });
    }

    private static void Ready(AtkUnitBase* unit)
    {
        unit->Id = 7;
        unit->IsVisible = true;
        unit->Flags1A1 = 1;
    }

    private static AtkValue String(Memory memory, string text)
        => String(memory, Encoding.UTF8.GetBytes(text));

    private static RetainerMenuLabel? Label(string macro)
        => RetainerMenuLabel.Create(ReadOnlySeString.FromMacroString(macro).AsSpan());

    private static AtkValue Encoded(Memory memory, string macro)
        => String(memory, ReadOnlySeString.FromMacroString(macro).Data.Span);

    private static AddonSelectString* Menu(Memory memory, params string[] entries)
    {
        var addon = memory.Alloc<AddonSelectString>();
        Ready(&addon->AtkUnitBase);
        addon->PopupMenu.PopupMenu.EntryCount = (ushort)entries.Length;
        addon->PopupMenu.PopupMenu.EntryNames = memory.Alloc<CStringPointer>(entries.Length);
        for (var i = 0; i < entries.Length; i++)
            addon->PopupMenu.PopupMenu.EntryNames[i] = (byte*)String(memory, entries[i]).String.Value;
        return addon;
    }

    private static AtkValue String(Memory memory, ReadOnlySpan<byte> bytes)
    {
        var address = memory.Alloc<byte>(bytes.Length + 1);
        bytes.CopyTo(new Span<byte>(address, bytes.Length));
        return new()
        {
            Type = AtkValueType.String,
            String = address
        };
    }

    private sealed class Memory : IDisposable
    {
        private readonly List<(nint Address, int Size)> allocations = [];
        public T* Alloc<T>(int count = 1) where T : unmanaged
        {
            var size = sizeof(T) * count;
            var address = (nint)NativeMemory.AllocZeroed((nuint)size);
            allocations.Add((address, size));
            return (T*)address;
        }
        public bool Copy(nint address, Span<byte> target)
        {
            var count = target.Length;
            if (!allocations.Any(x => address >= x.Address && address - x.Address + count <= x.Size))
                return false;
            new ReadOnlySpan<byte>((void*)address, count).CopyTo(target);
            return true;
        }
        public void Dispose()
        {
            foreach (var entry in allocations)
                NativeMemory.Free((void*)entry.Address);
        }
    }
}
