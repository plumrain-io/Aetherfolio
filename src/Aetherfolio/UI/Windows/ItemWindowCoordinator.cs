using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

namespace Aetherfolio.UI;

/// <summary>只调度当前单个详情与来源窗口；业务查询仍属于 Workspace 的既有服务。</summary>
public sealed class ItemWindowCoordinator : IDisposable
{
    private readonly WindowSystem windows;
    private readonly Workspace services;
    private readonly ItemInformationWindow information;
    private readonly VendorLocationWindow sources;
    private readonly Action resumeDrawing;
    private bool disposed;
    public ItemInformationWindow Information => information;

    public ItemWindowCoordinator(WindowSystem windows, Workspace services, ITextureProvider textures, Action openMain, Action resumeDrawing)
    {
        this.windows = windows;
        this.services = services;
        this.resumeDrawing = resumeDrawing;
        sources = new(services);
        information = new(services, textures, OpenSources, openMain);
        try
        {
            windows.AddWindow(sources);
            windows.AddWindow(information);
            services.ItemInformationRequested += OpenInformation;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public bool HasOpenWindows => information.IsOpen || information.IsInline || sources.IsOpen;

    // 不依赖 Window.Draw；折叠、绘制熔断时也必须处理角色失效。
    public void Synchronize()
    {
        if (disposed)
            return;
        information.Synchronize();
        sources.Synchronize();
    }

    public void OpenInformation()
    {
        if (!disposed)
        {
            resumeDrawing();
            information.Open();
        }
    }

    public void OpenSources(ItemKey key)
    {
        if (!disposed && services.Game.FindItem(key.ItemId) is { } item)
        {
            resumeDrawing();
            sources.Open(item, key);
        }
    }

    public void StopDrawing()
    {
        information.StopDrawing();
        sources.IsOpen = false;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        services.ItemInformationRequested -= OpenInformation;
        ExceptionBoundary.Run("window.information.remove", () => windows.RemoveWindow(information), (operation, error) => services.Trace.Fault(operation, error));
        ExceptionBoundary.Run("window.sources.remove", () => windows.RemoveWindow(sources), (operation, error) => services.Trace.Fault(operation, error));
        ExceptionBoundary.Run("window.information.dispose", information.Dispose, (operation, error) => services.Trace.Fault(operation, error));
        ExceptionBoundary.Run("window.sources.dispose", sources.Dispose, (operation, error) => services.Trace.Fault(operation, error));
    }
}
