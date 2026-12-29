using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.Game;

namespace Aetherfolio.Game;

public sealed partial class LocalGameData
{
    private readonly string?[] saddlebagReadReasons = new string?[2];
    private readonly SaddlebagReadContext saddlebagReadContext = new();
    internal void ResetSaddlebagReadContext() => saddlebagReadContext.Reset();
    public string SaddlebagReadReason(SaddlebagGroup group) => saddlebagReadReasons[(int)group] ?? "none";
    private void SaddlebagReadState(SaddlebagGroup group, string reason)
    {
        if (saddlebagReadReasons[(int)group] == reason)
            return;
        saddlebagReadReasons[(int)group] = reason;
        trace.Event("inventory.saddlebag.read", $"group={group};reason={reason}");
    }
    public unsafe SaddlebagSnapshot? ReadSaddlebagInventory(SaddlebagGroup group, DateTimeOffset now)
    {
        if (!framework.IsInFrameworkUpdateThread || !IsSaddlebagCompatible || !IsLoggedIn || !IsRuntimeReady
            || InventoryManager.MemberFunctionPointers.GetInventoryContainer == null)
        {
            saddlebagReadContext.Reset();
            SaddlebagReadState(group, !IsSaddlebagCompatible ? "contractUnavailable" : "runtimeUnavailable");
            return null;
        }
        var identity = player.ContentId;
        var manager = InventoryManager.Instance();
        if (manager == null || identity == 0)
        {
            saddlebagReadContext.Reset();
            SaddlebagReadState(group, "managerUnavailable");
            return null;
        }
        // 初次读取仍须见证当前角色的可见窗口和完整容器；Loaded本身不证明归属。
        var addon = gameGui.GetAddonByName("InventoryBuddy").Address;
        if (!SaddlebagInventoryReader.Visible(addon))
            addon = gameGui.GetAddonByName("InventoryBuddy2").Address;
        var visible = SaddlebagInventoryReader.Visible(addon);
        // 关闭后短暂完成转移收尾及两秒稳定采样；隐藏读取不延长这个期限。
        var closingRead = !visible && saddlebagReadContext.CanReadClosed(group, identity, now);
        var success = SaddlebagInventoryReader.TryRead(gameGui.GetUIModule().Address, addon, group,
            type => (nint)manager->GetInventoryContainer((InventoryType)type), now, out var sample, out var status,
            allowHidden: closingRead);
        if (!IsLoggedIn || !IsRuntimeReady || player.ContentId != identity)
        {
            saddlebagReadContext.Reset();
            SaddlebagReadState(group, "identityChanged");
            return null;
        }
        if (success && visible)
            saddlebagReadContext.ObserveVisible(group, identity, now);
        else if (status == SaddlebagReadStatus.ContainerUnavailable)
            saddlebagReadContext.Forget(group);
        SaddlebagReadState(group, success && closingRead ? "ReadyAfterClose" : status.ToString());
        return success ? sample : null;
    }
}
