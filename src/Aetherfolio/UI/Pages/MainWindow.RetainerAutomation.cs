using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private void DrawRetainerRefreshActions()
    {
        var busy = state.RetainerAutomationBusy;
        ImGui.BeginDisabled(busy || state.RetainerStartBlock is not null);
        try
        {
            if (Button("retainer.refresh.start", "retainer.refresh.start", true))
                state.RequestRetainerRefresh();
        }
        finally { ImGui.EndDisabled(); }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T(state.RetainerStartBlock ?? "retainer.refresh.hint"));
        if (!busy && state.RetainerStartBlock is { } block)
            Theme.StatusLine(T(block), T("retainer.refresh.hint"), Theme.Muted);
    }

    private void DrawRetainerAutomationStatus()
    {
        var run = state.RetainerRun;
        var status = state.RetainerAutomationStatus ?? run.FailureKey;
        if (run.Phase == RetainerRefreshPhase.Idle && status is null)
            return;
        if (state.RetainerAutomationBusy)
        {
            if (Button("retainer.refresh.cancel", "retainer.refresh.cancel"))
                state.RequestCancelRetainerRefresh();
            ImGui.SameLine();
        }
        var text = status is not null ? T(status) : T("retainer.refresh.progress", new
        {
            done = run.Completed,
            total = run.Total,
            phase = T("retainer.refresh.phase." + run.Phase.ToString().ToLowerInvariant())
        });
        if (status == "retainer.refresh.timeout" && run.FailurePhase is { } failurePhase)
            text = T("retainer.refresh.timeoutAt", new
            {
                phase = T("retainer.refresh.phase." + failurePhase.ToString().ToLowerInvariant())
            });
        if (state.RetainerWithdrawalRunning)
            text += " · " + T("retainer.withdraw.result", new
            {
                count = state.RetainerRetrievedQuantity
            });
        if (state.RetainerWithdrawalRunning)
            text += " · " + T(state.RunMode == WithdrawalMode.TopUp ? "visit.topUp" : "visit.fixed")
                + " · " + T("visit.result", new
                {
                    left = state.RetainerWithdrawalRemaining.Values.Sum(),
                    skipped = state.WithdrawalNotVisited
                });
        Theme.StatusLine(text, text, status is not null || run.Phase == RetainerRefreshPhase.Failed ? Theme.Warning : Theme.Accent,
            spinning: state.RetainerAutomationBusy);
    }

    private void PrepareCraftingListWithdrawal()
    {
        var list = state.ActiveCraftingList;
        var inventory = state.Game.Snapshot;
        if (list is null || inventory.Quality != DataQuality.Fresh || !inventory.IsComplete)
        {
            state.NoticeKey = "retainer.withdraw.freshBagRequired";
            return;
        }
        var analysis = EnsureCraftingMaterials(list.Entries);
        if (!analysis.IsComplete)
        {
            state.NoticeKey = "craftingList.catalogUnavailable";
            return;
        }
        var items = analysis.Requirements.Select(x => new RetainerWithdrawalItem(x.Item.ItemId,
            Math.Max(0, x.RequiredQuantity - inventory.GetCount(x.Item).Quantity!.Value), x.Item.IsHQ))
            .Where(x => x.Quantity > 0).ToArray();
        if (items.Length == 0)
        {
            state.NoticeKey = "retainer.withdraw.noShortfall";
            return;
        }
        if (items.Length > 200 || items.Any(x => x.Quantity > 999999))
        {
            state.NoticeKey = "retainer.withdraw.invalid";
            return;
        }
        PreviewRetainerWithdrawalItems(items);
    }
}
