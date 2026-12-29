using Aetherfolio.Core;
using Aetherfolio.Infrastructure;
using Aetherfolio.Integrations;

using Dalamud.Game.Gui.ContextMenu;

// 宿主公开契约替身；真正的菜单识别、回调与Workspace导航均编译产品源码。
namespace Dalamud.Game.Gui.ContextMenu
{
    public enum ContextMenuType
    {
        Default, Inventory, Unknown
    }
    public abstract class MenuTarget;
    public sealed class MenuTargetInventory : MenuTarget
    {
        public InventoryItem? TargetItem
        {
            get; init;
        }
    }
    public sealed record InventoryItem(uint ItemId, uint BaseItemId, bool IsHq = false, bool IsCollectable = false);
    public sealed class MenuTargetDefault : MenuTarget
    {
        public ulong TargetContentId
        {
            get; init;
        }
        public ulong TargetObjectId
        {
            get; init;
        }
        public object? TargetObject
        {
            get; init;
        }
        public object? TargetCharacter
        {
            get; init;
        }
    }
    public interface IMenuOpenedArgs
    {
        ContextMenuType MenuType
        {
            get;
        }
        MenuTarget Target
        {
            get;
        }
        void AddMenuItem(MenuItem item);
    }
    public sealed record MenuItem
    {
        public Dalamud.Game.Text.SeStringHandling.SeString? Name
        {
            get; init;
        }
        public Action<object?>? OnClicked
        {
            get; init;
        }
    }
}
namespace Dalamud.Plugin.Services
{
    public interface IContextMenu
    {
        event Action<IMenuOpenedArgs> OnMenuOpened;
    }
    public interface IGameGui
    {
        ulong HoveredItem
        {
            get;
        }
    }
}
namespace Dalamud.Game.Text.SeStringHandling
{
    public sealed class SeString(params object[] payloads)
    {
        public object[] Payloads { get; } = payloads;
    }
}
namespace Dalamud.Game.Text.SeStringHandling.Payloads
{
    public sealed record TextPayload(string Text);
}
namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public TextLocalizer Text { get; } = new(UiText.LoadAll());
    }
}

internal static class ItemContextMenuTests
{
    private static Workspace WithVendorKnowledge()
    {
        var state = new Workspace();
        state.Knowledge = new([], new uint[] { 10, 500_010, 1_000_010 }.SelectMany(id =>
            new[] { false, true }.Select(hq => new ItemVendorOffer(1, "NPC", 1, "Shop", VendorKind.Gil,
                [new(new(id, hq), 1)], [new(1, 10, "gil")], [], false))));
        return state;
    }
    private sealed class Host : Dalamud.Plugin.Services.IContextMenu, Dalamud.Plugin.Services.IGameGui
    {
        public event Action<IMenuOpenedArgs>? OnMenuOpened;
        public ulong HoveredItem
        {
            get; set;
        }
        public Args Open(ContextMenuType type = ContextMenuType.Default, MenuTarget? target = null)
        {
            var args = new Args(type, target ?? new MenuTargetDefault());
            OnMenuOpened?.Invoke(args);
            return args;
        }
    }
    private sealed class Args(ContextMenuType type, MenuTarget target) : IMenuOpenedArgs
    {
        public ContextMenuType MenuType => type;
        public MenuTarget Target => target;
        public List<MenuItem> Items { get; } = [];
        public void AddMenuItem(MenuItem item) => Items.Add(item);
    }
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item context menu boundary failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Native menu keeps general details but only offers purchasing when that quality has evidence", () =>
        {
            var state = new Workspace();
            var host = new Host { HoveredItem = 10 };
            using var menu = new ItemInformationMenu(host, host, state, new(true), () => { }, (_, _) => { });
            try
            {
                Check(host.Open().Items.Count == 1);
                state.Knowledge = new([], []);
                Check(host.Open().Items.Count == 1);
                state.Knowledge = new([], [new(1, "NPC", 1, "Shop", VendorKind.Gil,
                    [new(new(10), 1)], [new(1, 10, "gil")], [], false)], vendorDataAvailable: false);
                Check(host.Open().Items.Count == 2);
                host.HoveredItem = 1_000_010;
                Check(host.Open().Items.Count == 1);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Native menu recognizes inventory targets and default hovered items without addon restrictions", () =>
        {
            var state = WithVendorKnowledge();
            var host = new Host();
            var opened = 0;
            ItemKey? vendor = null;
            using var menu = new ItemInformationMenu(host, host, state, new(true), () => opened++, (_, key) => vendor = key);
            try
            {
                host.HoveredItem = 20;
                var inventory = host.Open(ContextMenuType.Inventory, new MenuTargetInventory { TargetItem = new(10, 10, true) });
                Check(inventory.Items.Count == 2);
                inventory.Items[1].OnClicked!(null);
                Check(vendor == new ItemKey(10, true));
                host.HoveredItem = 1_000_010;
                var normal = host.Open();
                Check(normal.Items.Count == 2);
                normal.Items[0].OnClicked!(null);
                Check(opened == 1 && state.Page == WorkspacePage.Overview && state.SelectedKey == new ItemKey(10, true));
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Native menu never reuses last hover or narrows invalid event collectible and overflow IDs", () =>
        {
            var state = WithVendorKnowledge();
            var host = new Host();
            using var menu = new ItemInformationMenu(host, host, state, new(true), () => { }, (_, _) => { });
            try
            {
                host.HoveredItem = 10;
                Check(host.Open().Items.Count == 2);
                foreach (var raw in new ulong[] { 0, 500_010, 999_999, 1_500_010, 2_000_010, ulong.MaxValue, 999, 1_000_020 })
                {
                    host.HoveredItem = raw;
                    Check(host.Open().Items.Count == 0);
                }
                host.HoveredItem = 10;
                Check(host.Open(ContextMenuType.Inventory, new MenuTargetInventory()).Items.Count == 0);
                Check(host.Open(ContextMenuType.Inventory, new MenuTargetInventory { TargetItem = new(500_010, 10, IsCollectable: true) }).Items.Count == 0);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Native menu rejects character object and unknown targets despite a valid hovered item", () =>
        {
            var state = WithVendorKnowledge();
            var host = new Host { HoveredItem = 10 };
            using var menu = new ItemInformationMenu(host, host, state, new(true), () => { }, (_, _) => { });
            try
            {
                foreach (var target in new[] { new MenuTargetDefault { TargetContentId = 1 }, new() { TargetObjectId = 123 },
                    new() { TargetObject = new() }, new() { TargetCharacter = new() } })
                    Check(host.Open(target: target).Items.Count == 0);
                Check(host.Open(ContextMenuType.Unknown).Items.Count == 0);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Native menu validates exact item IDs before trying HQ encoding without obsolete ID ceilings", () =>
        {
            var state = WithVendorKnowledge();
            var host = new Host();
            ItemKey? selected = null;
            state.Game.ReadCatalog = () => [new(10, "普通道具", "材料", true),
                new(500_010, "高编号道具", "材料", true), new(1_000_010, "精确编号道具", "材料", false)];
            using var menu = new ItemInformationMenu(host, host, state, new(true), () => { }, (_, key) => selected = key);
            try
            {
                foreach (var expected in new[] { new ItemKey(500_010), new ItemKey(1_000_010), new ItemKey(500_010, true) })
                {
                    host.HoveredItem = expected.IsHQ ? expected.ItemId + 1_000_000ul : expected.ItemId;
                    var args = host.Open();
                    Check(args.Items.Count == 2);
                    args.Items[1].OnClicked!(null);
                    Check(selected == expected);
                }
                state.Game.IsLoggedIn = false;
                Check(host.Open().Items.Count == 0);
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
        test("Native menu opt-in gates injection and invalidates callbacks on scope toggle replacement and disposal", () =>
        {
            var state = WithVendorKnowledge();
            var host = new Host { HoveredItem = 10 };
            var enabled = new BooleanPreference(false);
            var calls = 0;
            var menu = new ItemInformationMenu(host, host, state, enabled, () => calls++, (_, _) => calls++);
            try
            {
                Check(host.Open().Items.Count == 0);
                enabled.Set(true);
                var args = host.Open();
                enabled.Set(false);
                args.Items[0].OnClicked!(null);
                Check(calls == 0);
                enabled.Set(true);
                args = host.Open();
                state.PersonalScopeRevision++;
                args.Items[1].OnClicked!(null);
                Check(calls == 0);
                args = host.Open();
                host.Open();
                args.Items[0].OnClicked!(null);
                Check(calls == 0);
                args = host.Open();
                menu.Dispose();
                args.Items[1].OnClicked!(null);
                Check(calls == 0 && host.Open().Items.Count == 0);
            }
            finally
            {
                menu.Dispose();
                state.StopAchievementTests();
            }
        });
        test("Native menu resolution and action failures stay within managed exception boundaries", () =>
        {
            var state = WithVendorKnowledge();
            var host = new Host { HoveredItem = 10 };
            using var menu = new ItemInformationMenu(host, host, state, new(true), () => throw new IOException(), (_, _) => throw new IOException());
            try
            {
                var args = host.Open();
                args.Items[0].OnClicked!(null);
                args.Items[1].OnClicked!(null);
                state.Game.ReadCatalog = () => throw new IOException();
                Check(host.Open().Items.Count == 0);
                Check(state.Trace.Events.Contains("items.context.open") && state.Trace.Events.Contains("items.context.select") && state.Trace.Events.Contains("items.context.vendor"));
            }
            finally
            {
                state.StopAchievementTests();
            }
        });
    }
}
