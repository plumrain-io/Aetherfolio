using FFXIVClientStructs.FFXIV.Component.GUI;

namespace Aetherfolio.Game;

/// <summary>返回值只表示回调已发送；动作效果由控制器后续观察窗口和库存确认。</summary>
internal static unsafe class RetainerUiCallback
{
    internal static bool TryDispatch(nint address, ReadOnlySpan<AtkValue> arguments,
        nint callback, GameMemoryCopy? copy = null)
    {
        if (!RetainerRefreshUiReader.Ready(address, out _, copy) || !NotebookAgentReader.Executable(callback))
            return false;

        fixed (AtkValue* values = arguments)
        {
            // 与FFCS FireCallback相同签名。其bool不是雇员选择/物品转移的业务确认。
            var fire = (delegate* unmanaged<AtkUnitBase*, uint, AtkValue*, bool, bool>)callback;
            _ = fire((AtkUnitBase*)address, (uint)arguments.Length, values, true);
        }
        // 回调可能已经销毁窗口；这里不再读取传入地址。
        return true;
    }
}
