using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

using Dalamud.Interface.Windowing;

// 链接真实 Coordinator；宿主注册和窗口绘制为有限替身，不证明 Dalamud 焦点和实际窗口绘制。
internal static class ItemWindowCoordinatorTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Coordinator reuses registered windows and routes information without main navigation", () =>
        {
            var windows = new WindowSystem();
            var state = new Workspace();
            var resumes = 0;
            var mainOpens = 0;
            using var coordinator = new ItemWindowCoordinator(windows, state, new TestTextures(), () => mainOpens++, () => resumes++);
            Check(windows.Registered.Count == 2 && !coordinator.HasOpenWindows);
            var information = windows.Registered.OfType<ItemInformationWindow>().Single();
            var source = windows.Registered.OfType<VendorLocationWindow>().Single();
            state.Query = "preserve";
            var page = state.Page;
            state.OpenItemInformation(new ItemFact(10, "原木", "材料", true));
            state.OpenItemInformation(new ItemFact(10, "原木", "材料", true));
            Check(information.Opens == 2 && windows.Registered.Count == 2 && mainOpens == 0);
            Check(state.Query == "preserve" && state.Page == page && resumes == 2);
            coordinator.OpenSources(new(10, true));
            state.OpenItemInformation(new ItemFact(20, "木材", "材料", false));
            Check(source.Key == new ItemKey(10, true) && source.IsOpen);
            information.IsOpen = false;
            Check(coordinator.HasOpenWindows && source.IsOpen);
            coordinator.Synchronize();
            Check(information.Synchronizations == 1 && source.Synchronizations == 1);
            coordinator.StopDrawing();
            Check(!coordinator.HasOpenWindows);
            coordinator.Dispose();
            state.OpenItemInformation(new ItemFact(10, "原木", "材料", true));
            coordinator.OpenSources(new(20));
            Check(information.Opens == 3 && source.Opens == 1 && information.Disposals == 1 && source.Disposals == 1);
            Check(windows.Registered.Count == 0);
        });
        test("Coordinator cleanup continues after removal failure and partial registration", () =>
        {
            var state = new Workspace();
            var windows = new WindowSystem { FailAddAt = 2 };
            var threw = false;
            try
            {
                _ = new ItemWindowCoordinator(windows, state, new TestTextures(), () => { }, () => { });
            }
            catch (InvalidOperationException) { threw = true; }
            Check(threw && windows.Registered.Count == 0 && windows.Attempted.Count == 2);
            Check(windows.Attempted.OfType<ItemInformationWindow>().Single().Disposals == 1);
            Check(windows.Attempted.OfType<VendorLocationWindow>().Single().Disposals == 1);
            windows = new WindowSystem { FailRemoval = true };
            var coordinator = new ItemWindowCoordinator(windows, state, new TestTextures(), () => { }, () => { });
            coordinator.Dispose();
            coordinator.Dispose();
            Check(windows.RemovalAttempts == 2 && windows.Attempted.OfType<ItemInformationWindow>().Single().Disposals == 1);
            Check(windows.Attempted.OfType<VendorLocationWindow>().Single().Disposals == 1);
        });
    }

    private sealed class TestTextures : Dalamud.Plugin.Services.ITextureProvider;
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Coordinator orchestration assertion failed.");
    }
}

namespace Dalamud.Plugin.Services
{
    public interface ITextureProvider;
}

namespace Dalamud.Interface.Windowing
{
    public sealed class WindowSystem
    {
        public List<object> Registered { get; } = [];
        public List<object> Attempted { get; } = [];
        public int FailAddAt;
        public bool FailRemoval;
        public int RemovalAttempts;
        public void AddWindow(object window)
        {
            Attempted.Add(window);
            if (Attempted.Count == FailAddAt)
                throw new InvalidOperationException("registration failed");
            Registered.Add(window);
        }
        public void RemoveWindow(object window)
        {
            RemovalAttempts++;
            if (FailRemoval)
                throw new InvalidOperationException("removal failed");
            Registered.Remove(window);
        }
    }
}

namespace Aetherfolio.UI
{
    public sealed class ItemInformationWindow : IDisposable
    {
        public ItemInformationWindow(Workspace services, Dalamud.Plugin.Services.ITextureProvider textures,
            Action<ItemKey> openSources, Action openMain)
        {
        }
        public bool IsOpen;
        public bool IsInline;
        public int Opens, Synchronizations, Disposals;
        public void Open()
        {
            IsOpen = true;
            Opens++;
        }
        public void Synchronize() => Synchronizations++;
        public void StopDrawing()
        {
            IsOpen = false;
            IsInline = false;
        }
        public void Dispose() => Disposals++;
    }
    public sealed class VendorLocationWindow : IDisposable
    {
        public VendorLocationWindow(Workspace services)
        {
        }
        public bool IsOpen;
        public ItemKey Key;
        public int Opens, Synchronizations, Disposals;
        public void Open(ItemFact item, ItemKey key)
        {
            IsOpen = true;
            Key = key;
            Opens++;
        }
        public void Synchronize() => Synchronizations++;
        public void Dispose() => Disposals++;
    }
}
