using System.Runtime.InteropServices;

using Aetherfolio.Core;

using Dalamud.Hooking;
using Dalamud.Plugin.Services;

using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace Aetherfolio.Game;

/// <summary>仅把原生进度回调复制为托管标量，并始终调用游戏原函数。</summary>
internal sealed unsafe class AchievementProgressHook : IDisposable
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ReceiveDelegate(Achievement* achievement, uint id, uint current, uint maximum);

    private readonly Hook<ReceiveDelegate> hook;
    private readonly Action<uint, uint, uint> receive;
    private bool disposed;

    public AchievementProgressHook(IGameInteropProvider interop, nint address, Action<uint, uint, uint> receive)
    {
        this.receive = receive;
        hook = interop.HookFromAddress<ReceiveDelegate>(address, Detour);
        hook.Enable();
    }

    private void Detour(Achievement* achievement, uint id, uint current, uint maximum)
    {
        try
        {
            receive(id, current, maximum);
        }
        catch { /* 不允许托管观察器异常越过原生回调边界。 */ }
        hook.Original(achievement, id, current, maximum);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        hook.Dispose();
    }
}
