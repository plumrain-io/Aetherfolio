using System.Reflection;

using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;
using Aetherfolio.Integrations;

using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;

// 只替换游戏窗口/原生动作，执行产品Workspace控制器、采集源、保存队列和Core状态机。
namespace Aetherfolio.Game
{
    public sealed class LocalGameData
    {
        public readonly Dictionary<ulong, (ItemKey Item, long Quantity)[]> Items = new()
        {
            [55] = [(new(100), 2), (new(101), 1)],
            [56] = [(new(100), 2)]
        };
        public readonly Dictionary<ItemKey, long> Bag = [];
        public InventorySnapshot Snapshot => new("current", "test", DataQuality.Fresh, Bag, true);
        public readonly List<RetainerRefreshAction> Actions = [];
        public readonly List<RetainerWithdrawalTransfer> Transfers = [];
        public RetainerInteractionView Ui = new(1, true, false, false, false, 0, 0, 0, [55, 56]);
        public bool IsRuntimeReady = true, CanInteractWithRetainers = true, CanWithdrawFromRetainers = true;
        public bool ConfirmTransfers = true, MissingMapping, MissingCapture;
        public bool NumericOpen, ContextOpen;
        private IReadOnlyList<RetainerSnapshot>? finder;

        public RetainerSnapshot Sample(ulong token, DateTimeOffset at)
        {
            var items = Items[token];
            return new(token, at, Enumerable.Range(0, 8).Select(page => new StorageContainer("retainer", 0,
                page == 7 ? 12001u : (uint)(10000 + page), page == 7 ? 18 : 25, DataQuality.Stale, true,
                SlotPositionKind.Storage, Enumerable.Range(0, page == 7 ? 18 : 25).Select(slot =>
                    page == 0 && slot < items.Length && items[slot].Quantity > 0
                        ? new StorageSlot(slot, items[slot].Item, items[slot].Quantity)
                        : new StorageSlot(slot, null, 0)))),
                MissingMapping ? null : Enumerable.Range(0, 175).Select(i => new InventorySlotAddress(i / 25, i % 25)));
        }

        public RetainerRosterEntry[] Roster = [new(55, null), new(56, null)];
        public RetainerObservation Observe(DateTimeOffset at) => new(new(at, Roster),
            Ui.ActiveToken, Ui.ObjectId, Ui.ListOpen);

        public RetainerSnapshot? Capture(DateTimeOffset at)
            => MissingCapture || !Ui.InventoryOpen ? null : Sample(Ui.ActiveToken, at);

        public IReadOnlyList<RetainerSnapshot> Finder(DateTimeOffset at, IReadOnlyList<RetainerRosterEntry> _)
        {
            // 模拟数量缓存始终停在取出前；不能依赖它推进取出后的现场重新采样。
            finder ??= Items.Keys.Select(token =>
            {
                var raw = Sample(token, at);
                return new RetainerSnapshot(token, at,
                [
                    new("retainer", 0, 12999, 175, DataQuality.Stale, true, SlotPositionKind.Unknown,
                        raw.Containers.Take(7).SelectMany(c => c.Slots).Select((s, i) => s with { Index = i })),
                    new("retainer", 0, 12001, 18, DataQuality.Stale, true, SlotPositionKind.Unknown, raw.Containers[^1].Slots)
                ]);
            }).ToArray();
            // 与原生读取器一致：查询内容可以滞后，但时间戳是本次双读时刻。
            return finder.Select(x => new RetainerSnapshot(x.Token, at, x.Containers)).ToArray();
        }

        public RetainerInteractionView ReadRetainerInteraction(DateTimeOffset _) => Ui;
        public bool RetainerDialogOpen(string name) => name == "ContextMenu" && ContextOpen || name == "InputNumeric" && NumericOpen;
        public RetainerWithdrawalView? ReadRetainerWithdrawal(ulong token, ulong owner, DateTimeOffset at)
            => MissingCapture || !Ui.InventoryOpen || token != Ui.ActiveToken || owner != Ui.Owner ? null
                : new(Sample(token, at), [], new Dictionary<ItemKey, long>(Bag));
        public long WithdrawalCapacity(RetainerWithdrawalView _, ItemKey __) => 999;

        public bool InteractWithRetainer(RetainerRefreshAction action, ulong token, ulong _, DateTimeOffset __)
        {
            Actions.Add(action);
            Ui = action switch
            {
                RetainerRefreshAction.Select => Ui with
                {
                    ListOpen = false,
                    MenuReady = true,
                    ActiveToken = token,
                    SelectedToken = token,
                    ObjectId = (uint)token + 100
                },
                RetainerRefreshAction.OpenInventory => Ui with { MenuReady = false, InventoryOpen = true },
                RetainerRefreshAction.CloseInventory => Ui with { InventoryOpen = false, MenuReady = true },
                RetainerRefreshAction.Leave => Ui with
                {
                    ListOpen = true,
                    MenuReady = false,
                    ActiveToken = 0,
                    SelectedToken = 0,
                    ObjectId = 0
                },
                _ => Ui
            };
            return true;
        }

        public bool OpenWithdrawalContext(ulong _, ulong __, RetainerWithdrawalTransfer transfer, DateTimeOffset ___)
        {
            ContextOpen = true;
            Transfers.Add(transfer);
            return true;
        }

        public bool ChooseWithdrawal(ulong _, ulong __, RetainerWithdrawalTransfer transfer, DateTimeOffset ___)
        {
            ContextOpen = false;
            if (transfer.RequiresQuantityInput)
                NumericOpen = true;
            else
                Apply(transfer);
            return true;
        }

        public bool EnterWithdrawalQuantity(ulong _, ulong __, RetainerWithdrawalTransfer transfer, DateTimeOffset ___)
        {
            NumericOpen = false;
            Apply(transfer);
            return true;
        }

        private void Apply(RetainerWithdrawalTransfer transfer)
        {
            if (!ConfirmTransfers)
                return;
            var slots = Items[Ui.ActiveToken];
            slots[transfer.Source.Slot].Quantity -= transfer.Quantity;
            Bag[transfer.Source.Item] = Bag.GetValueOrDefault(transfer.Source.Item) + transfer.Quantity;
        }
    }
}

namespace Aetherfolio.Infrastructure
{
    public enum WorkspacePage
    {
        Retainers
    }

    public sealed partial class Workspace : IDisposable
    {
        private bool disposed, updatesPaused, refreshRequested;
        private readonly CharacterSessionTracker session = new();
        private readonly InventoryRefreshGate inventoryRefresh = new();
        private readonly TestConditions conditions = new();
        public readonly LocalGameData Game = new();
        public readonly DiagnosticTrace Trace = new(DispatchProxy.Create<IPluginLog, CapturingPluginLog>());
        public readonly RetainerInventorySource RetainerInventory;
        public bool InventoryCacheResetBusy => false;
        public WorkspacePage Page => WorkspacePage.Retainers;
        public string? NoticeKey;
        public DateTimeOffset Now { get; private set; } = DateTimeOffset.UtcNow;

        public Workspace(string root)
        {
            session.Observe(true, true, 1);
            retainerInterlock = new(_ => new(true, "1"), _ => OtherBusy);
            RetainerInventory = new(Trace, new(root), Game.Capture, Game.Observe, Game.Finder);
            RetainerInventory.SwitchScope(1);
            RetainerInventory.Refresh(Now);
            Now += TimeSpan.FromMilliseconds(100);
            RetainerInventory.Refresh(Now);
        }

        private InventoryActivityBlock ReadInventoryRefreshActivity(bool _) => InventoryActivityBlock.None;
        public void Advance(int milliseconds = 100)
        {
            Now += TimeSpan.FromMilliseconds(milliseconds);
            RetainerInventory.Refresh(Now);
            RetainerInventory.Tick(Now);
            UpdateRetainerAutomation(Now);
        }

        public bool OtherBusy
        {
            get; set;
        }
        public void CloseBell() => conditions.Bell = false;
        public void FailReadingForTests()
        {
            retainerRun.Fail("retainer.refresh.timeout");
            FinishRetainerAutomation();
        }

        public void Dispose()
        {
            disposed = true;
            updatesPaused = true;
            StopRetainerAutomation(true);
            RetainerInventory.Dispose();
            Trace.Dispose();
            _ = refreshRequested;
        }

        private sealed class TestConditions
        {
            public bool Bell = true;
            public bool this[ConditionFlag flag] => flag == ConditionFlag.OccupiedSummoningBell && Bell;
        }
    }
}

static class RetainerAutomationFlowTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Retainer automation flow assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Top-up freezes the two-item limit and a later consumption does not authorize more", () => WithWorkspace(state =>
        {
            state.Game.Bag[new(100)] = 8;
            RetainerWithdrawalItem[] items = [new(100, 10)];
            state.PreviewWithdrawal(items, mode: WithdrawalMode.TopUp);
            Check(state.WithdrawalPreview is { Quantity: 2 });
            state.Game.Bag[new(100)] = 7;
            Check(state.StartPreviewedWithdrawal(items));
            Finish(state);
            Check(state.Game.Bag[new(100)] == 9 && state.RetainerRetrievedQuantity == 2);
            Check(state.RetainerAutomationStatus == "visit.cap" && state.RetainerWithdrawalRemaining[new(100)] == 1);
        }));
        test("Top-up does not dispatch if the live bag already reaches the preview target", () => WithWorkspace(state =>
        {
            state.Game.Bag[new(100)] = 8;
            RetainerWithdrawalItem[] items = [new(100, 10)];
            state.PreviewWithdrawal(items, mode: WithdrawalMode.TopUp);
            state.Game.Bag[new(100)] = 10;
            Check(state.StartPreviewedWithdrawal(items));
            Finish(state);
            Check(state.Game.Transfers.Count == 0 && state.RetainerWithdrawalRemaining[new(100)] == 0);
        }));
        test("Retired alias cannot keep a preview current or authorize the remaining retainer", () => WithWorkspace(state =>
        {
            RetainerWithdrawalItem[] list = [new(100, 1)];
            state.PreviewWithdrawal(list, new HashSet<ulong> { 55 });
            Check(state.WithdrawalPreviewCurrent(list));
            state.Game.Roster = [new(56, null)];
            state.Advance();
            state.Advance();
            Check(state.RetainerInventory.AliasFor(55) > 0 && !state.WithdrawalPreviewCurrent(list));
            Check(!state.StartPreviewedWithdrawal(list));
            state.PreviewWithdrawal(list, state.WithdrawalPreview!.Allowed);
            Check(state.WithdrawalPreview is { Allowed.Count: 0 } && !state.StartPreviewedWithdrawal(list));
            Check(state.Game.Actions.Count == 0 && !state.RetainerAutomationBusy);
        }));
        test("Preview limits access and successful demand stops only after returning to the list", () => WithWorkspace(state =>
        {
            RetainerWithdrawalItem[] list = [new(100, 2)];
            state.PreviewWithdrawal(list);
            Check(state.WithdrawalPreview is { Allowed.Count: 2, Plan.Visits.Count: 1 });
            Check(state.Game.Actions.Count == 0 && !state.StartPreviewedWithdrawal([new(100, 3)]));
            Check(state.StartPreviewedWithdrawal(list));
            Finish(state);
            Check(state.RetainerRun.Phase == RetainerRefreshPhase.Completed && state.Game.Ui.ListOpen);
            Check(state.RetainerRun.Completed == 1 && state.WithdrawalNotVisited == 1);
            Check(state.Game.Actions.Count(x => x == RetainerRefreshAction.Select) == 1);
            Check(state.Game.Actions.Last() == RetainerRefreshAction.Leave && state.RetainerRetrievedQuantity == 2);
        }));
        test("A restricted preview cannot visit another matching retainer for the residual", () => WithWorkspace(state =>
        {
            RetainerWithdrawalItem[] list = [new(100, 3)];
            state.PreviewWithdrawal(list, new HashSet<ulong> { 56 });
            Check(state.StartPreviewedWithdrawal(list));
            Finish(state);
            Check(state.Game.Items[55][0].Quantity == 2 && state.Game.Items[56][0].Quantity == 0);
            Check(state.RetainerRetrievedQuantity == 2 && state.RetainerAutomationStatus == "retainer.withdraw.shortfall");
        }));
        test("Inventory refresh still visits the entire list", () => WithWorkspace(state =>
        {
            Check(state.RequestRetainerRefresh());
            Finish(state);
            Check(state.RetainerRun.Phase == RetainerRefreshPhase.Completed && state.RetainerRun.Completed == 2);
            Check(state.Game.Transfers.Count == 0 && state.Game.Ui.ListOpen);
        }));
        test("Production controller withdraws consecutive items and changes retainers while Finder stays stale", () => WithWorkspace(state =>
        {
            Check(state.RequestRetainerRefresh([new(100, 4), new(101, 1)]));
            Finish(state);
            Check(state.RetainerRun.Phase == RetainerRefreshPhase.Completed && state.RetainerRun.Completed == 2);
            Check(state.RetainerRetrievedQuantity == 5 && state.RetainerWithdrawalRemaining.Values.All(q => q == 0));
            Check(state.Game.Transfers.Count == 3 && state.Game.Actions.Count(x => x == RetainerRefreshAction.CloseInventory) == 2);
            Check(state.Game.Actions.Count(x => x == RetainerRefreshAction.Leave) == 2 && state.Game.Ui.ListOpen);
            Check(state.RetainerInventory.Snapshot(55)!.Containers.SelectMany(c => c.Locations).Any() == false);
            Check(!state.RetainerInventory.CacheWritePending && state.RetainerAutomationStatus is null);
        }));
        test("Production controller uses numeric input then continues to the next item with stale Finder", () => WithWorkspace(state =>
        {
            Check(state.RequestRetainerRefresh([new(100, 1), new(101, 1)]));
            Finish(state);
            Check(state.RetainerRun.Phase == RetainerRefreshPhase.Completed && state.RetainerRetrievedQuantity == 2);
            Check(state.Game.Transfers.Count == 2 && state.Game.Transfers[0].RequiresQuantityInput);
            Check(!state.Game.NumericOpen && !state.Game.ContextOpen);
        }));
        test("Busy after dispatch verifies the existing transfer but never sends another action", () => WithWorkspace(state =>
        {
            Check(state.RequestRetainerRefresh([new(100, 4), new(101, 1)]));
            for (var i = 0; i < 200 && state.Game.Bag.Count == 0; i++)
                state.Advance();
            Check(state.Game.Bag.Count == 1 && state.RetainerRetrievedQuantity == 0);
            state.OtherBusy = true;
            state.Advance();
            state.OtherBusy = false;
            Finish(state);
            Check(state.RetainerRetrievedQuantity > 0 && state.Game.Transfers.Count == 1);
            Check(state.RetainerRun.FailureKey == "retainer.refresh.otherPlugin" && state.Game.Ui.InventoryOpen);
        }));
        test("An unconfirmed native transfer times out without dispatching a duplicate withdrawal", () => WithWorkspace(state =>
        {
            state.Game.ConfirmTransfers = false;
            Check(state.RequestRetainerRefresh([new(101, 1)]));
            Finish(state);
            Check(state.RetainerRun.Phase == RetainerRefreshPhase.Failed && state.Game.Transfers.Count == 1);
            Check(state.RetainerRetrievedQuantity == 0 && state.RetainerAutomationStatus == "retainer.withdraw.unconfirmed");
        }));
        test("An unavailable mapped inventory cannot complete a visit or dispatch a withdrawal", () => WithWorkspace(state =>
        {
            state.Game.MissingMapping = true;
            Check(state.RequestRetainerRefresh([new(101, 1)]));
            Finish(state);
            Check(state.RetainerRun.Phase == RetainerRefreshPhase.Failed && state.Game.Transfers.Count == 0);
            Check(state.RetainerRun.FailureKey == "retainer.refresh.timeout"
                && state.RetainerRun.FailurePhase == RetainerRefreshPhase.Reading);
        }));
        test("A rejected restart retains the previous failure and confirmed count and reports the new prerequisite separately", () => WithWorkspace(state =>
        {
            Check(state.RequestRetainerRefresh([new(101, 1)]));
            for (var i = 0; i < 200 && state.RetainerRetrievedQuantity == 0; i++)
                state.Advance();
            Check(state.RetainerRetrievedQuantity == 1);
            state.FailReadingForTests();
            state.CloseBell();
            Check(state.RequestRetainerRefresh([new(101, 1)]));
            Check(state.RetainerAutomationStatus == "retainer.refresh.timeout");
            state.Advance();
            Check(state.RetainerAutomationStatus == "retainer.refresh.timeout" && state.RetainerRetrievedQuantity == 1);
            Check(state.RetainerRun.FailurePhase == RetainerRefreshPhase.Reading && state.NoticeKey == "retainer.refresh.openBell");
        }));
        test("Cancellation during post-withdrawal recapture stops without closing a user window or dispatching more items", () => WithWorkspace(state =>
        {
            Check(state.RequestRetainerRefresh([new(100, 4), new(101, 1)]));
            for (var i = 0; i < 200 && state.RetainerRetrievedQuantity == 0; i++)
                state.Advance();
            Check(state.RetainerRetrievedQuantity == 2 && state.RetainerInventory.PositionReceipt is null);
            state.RequestCancelRetainerRefresh();
            state.Advance();
            Check(state.RetainerRun.Phase == RetainerRefreshPhase.Cancelled && state.Game.Transfers.Count == 1);
            Check(!state.Game.Actions.Contains(RetainerRefreshAction.CloseInventory));
        }));
        test("A no-source restart preserves the previous run and a valid restart clears its old failure", () => WithWorkspace(state =>
        {
            Check(state.RequestRetainerRefresh([new(101, 1)]));
            for (var i = 0; i < 200 && state.RetainerRetrievedQuantity == 0; i++)
                state.Advance();
            Check(state.RetainerRetrievedQuantity == 1);
            state.FailReadingForTests();
            state.Game.Ui = state.Game.Ui with
            {
                ListOpen = true,
                InventoryOpen = false,
                ActiveToken = 0,
                ObjectId = 0
            };
            Check(state.RequestRetainerRefresh([new(999, 1)]));
            state.Advance();
            Check(state.RetainerAutomationStatus == "retainer.refresh.timeout" && state.RetainerRetrievedQuantity == 1);
            Check(state.RetainerRun.Phase == RetainerRefreshPhase.Failed && state.NoticeKey == "retainer.withdraw.noSources");
            Check(state.RequestRetainerRefresh([new(100, 1)]));
            state.Advance();
            Check(state.RetainerAutomationBusy && state.RetainerAutomationStatus is null && state.RetainerRetrievedQuantity == 0);
            Check(state.RetainerRun.FailureKey is null && state.RetainerRun.FailurePhase is null);
        }));
        test("Losing display mapping after a confirmed transfer cannot falsely finish the visit", () => WithWorkspace(state =>
        {
            Check(state.RequestRetainerRefresh([new(100, 4), new(101, 1)]));
            for (var i = 0; i < 200 && state.RetainerRetrievedQuantity == 0; i++)
                state.Advance();
            Check(state.RetainerRetrievedQuantity == 2);
            state.Game.MissingMapping = true;
            Finish(state);
            Check(state.RetainerRun.Phase == RetainerRefreshPhase.Failed && state.Game.Transfers.Count == 1);
            Check(state.RetainerRun.Completed == 0 && state.RetainerRun.FailurePhase == RetainerRefreshPhase.Reading);
            Check(!state.Game.Actions.Contains(RetainerRefreshAction.CloseInventory));
        }));
    }

    private static void Finish(Workspace state)
    {
        for (var i = 0; i < 900 && state.RetainerAutomationBusy; i++)
        {
            state.Advance();
            // 保存为真实异步IO，虚拟时钟不应在writer调度前耗尽30秒。
            if (state.RetainerRun.Phase == RetainerRefreshPhase.Saving)
                Check(SpinWait.SpinUntil(() => !state.RetainerInventory.CacheWritePending, TimeSpan.FromSeconds(3)));
        }
        Check(!state.RetainerAutomationBusy);
    }

    private static void WithWorkspace(Action<Workspace> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-retainer-flow-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var state = new Workspace(root);
            run(state);
        }
        finally
        {
            var cleanup = System.Diagnostics.Stopwatch.StartNew();
            while (Directory.Exists(root))
            {
                try
                {
                    Directory.Delete(root, true);
                }
                catch (IOException) when (cleanup.Elapsed < TimeSpan.FromSeconds(3))
                {
                    Thread.Sleep(10);
                }
            }
        }
    }
}
