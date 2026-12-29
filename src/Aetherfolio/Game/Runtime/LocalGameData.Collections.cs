using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Aetherfolio.Game;

public sealed partial class LocalGameData
{
    private readonly bool cabinetLayout = NativeCollectionCompatibility.CabinetSupported(typeof(UIState), typeof(Cabinet), typeof(AtkUnitBase));
    private readonly bool gearLayout = NativeCollectionCompatibility.GearSupported(typeof(UIModule), typeof(RaptureGearsetModule));
    public bool CabinetCompatible => IsCompatible && cabinetLayout;
    public bool GearRegistrationCompatible => IsCompatible && gearLayout;
    private bool gearFault, cabinetFault;
    private HashSet<uint>? ReadGearRegistrations()
    {
        if (!GearRegistrationCompatible || gearFault || !framework.IsInFrameworkUpdateThread || !IsRuntimeReady
            || !IsLoggedIn || player.ContentId != OwnerToken)
            return null;
        try
        {
            var ui = gameGui.GetUIModule().Address;
            return CollectionReader.TryGear(ui, OwnerToken, out var ids) && IsLoggedIn && player.ContentId == OwnerToken
                && gameGui.GetUIModule().Address == ui ? ids : null;
        }
        catch (Exception ex)
        {
            gearFault = true;
            trace.Fault("inventory.gear.registration", ex);
            return null;
        }
    }

    public CabinetObservation CabinetObservation { get; } = new();
    private readonly HashSet<uint> cabinetItems = [];
    private int cabinetCursor;
    private uint cabinetWindow;
    private byte[]? cabinetImage;
    private DateTimeOffset nextCabinetRead, cabinetStarted;
    private CabinetIndex? observedIndex;
    private ulong cabinetOwner;

    internal void ResetCabinet()
    {
        SuspendCabinet();
        CabinetObservation.Reset();
        cabinetOwner = 0;
        cabinetFault = gearFault = false;
    }

    internal void SuspendCabinet()
    {
        CabinetObservation.Suspend();
        cabinetCursor = 0;
        cabinetWindow = 0;
        cabinetImage = null;
        observedIndex = null;
        cabinetItems.Clear();
        nextCabinetRead = default;
    }

    // 同一调用内复核窗口地址与 ID；跨帧只保留窗口种类和 ID，不保留指针。
    private (nint Address, uint Key) CabinetWindow()
    {
        var address = gameGui.GetAddonByName("Cabinet").Address;
        if (address != 0 && RetainerRefreshUiReader.Ready(address, out var unit))
            return (address, unit.Id);
        address = gameGui.GetAddonByName("CabinetWithdraw").Address;
        return address != 0 && RetainerRefreshUiReader.Ready(address, out unit) ? (address, 0x10000u + unit.Id) : default;
    }

    internal unsafe void ObserveCabinet(ulong owner, DateTimeOffset now)
    {
        if (owner != cabinetOwner)
        {
            ResetCabinet();
            cabinetOwner = owner;
        }
        try
        {
            var index = Volatile.Read(ref cabinetIndex);
            if (cabinetFault || !CabinetCompatible || !framework.IsInFrameworkUpdateThread || !IsRuntimeReady
                || owner == 0 || !IsLoggedIn || player.ContentId != owner || index == null)
            {
                SuspendCabinet();
                return;
            }
            if (observedIndex != null && !ReferenceEquals(index, observedIndex))
                SuspendCabinet();
            if (cabinetWindow == 0 && now < nextCabinetRead)
                return;
            var window = CabinetWindow();
            if (window.Key == 0)
            {
                SuspendCabinet();
                nextCabinetRead = now.AddMilliseconds(500);
                return;
            }
            if (window.Key != cabinetWindow || now < cabinetStarted || now - cabinetStarted > TimeSpan.FromSeconds(4))
                SuspendCabinet();
            if (now < nextCabinetRead)
                return;
            if (cabinetCursor == 0)
            {
                cabinetWindow = window.Key;
                cabinetStarted = now;
                observedIndex = index;
            }
            var ui = (nint)UIState.StaticAddressPointers.pInstance;
            var function = (nint)Cabinet.MemberFunctionPointers.IsItemInCabinet;
            var address = ui + NativeCollectionCompatibility.CabinetOffset;
            var length = Math.Min(256, index.Order.Length - cabinetCursor);
            // 每轮逐行调用已核实的只读查询；相同向量不是跳过重读的可靠令牌。
            if (ui == 0 || !NotebookAgentReader.Executable(function)
                || !CollectionReader.TryCabinet(address, index.Order.AsSpan(cabinetCursor, length), cabinetItems,
                    row => ((Cabinet*)address)->IsItemInCabinet(row), out var image)
                || !IsLoggedIn || player.ContentId != owner || CabinetWindow() != window
                || (nint)UIState.StaticAddressPointers.pInstance != ui || (nint)Cabinet.MemberFunctionPointers.IsItemInCabinet != function
                || !ReferenceEquals(index, Volatile.Read(ref cabinetIndex))
                || cabinetImage != null && !image.AsSpan().SequenceEqual(cabinetImage))
            {
                SuspendCabinet();
                nextCabinetRead = now.AddMilliseconds(250);
                return;
            }
            cabinetImage = image;
            cabinetCursor += length;
            if (cabinetCursor != index.Order.Length)
                return;
            CabinetObservation.Observe(window.Key, index.Rows, cabinetItems, now);
            cabinetCursor = 0;
            cabinetItems.Clear();
            nextCabinetRead = now.AddMilliseconds(CabinetObservation.Current == null ? 250 : 1000);
        }
        catch (Exception ex)
        {
            SuspendCabinet();
            cabinetFault = true;
            trace.Fault("inventory.cabinet.read", ex);
        }
    }
}
