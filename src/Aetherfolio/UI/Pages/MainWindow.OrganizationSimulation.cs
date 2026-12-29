using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private void DrawOrganizationSimulation()
    {
        var mode = (int)state.OrganizationMode;
        ImGui.SetNextItemWidth(Theme.Space(210));
        if (ImGui.Combo("###sim.mode", ref mode, [T("opt.lossless"), T("sim.freeBag"), T("sim.existing")], 3))
            state.OrganizationMode = (OrganizationMode)mode;
        DrawSavedOrganizationRules();
        var all = state.OrganizationChecklist.Entries;
        var visible = ApplyChecklistTable(all);
        var count = all.Count(x => !x.Completed);
        var hidden = count - visible.Count(x => !x.Completed);
        ImGui.BeginDisabled(state.SimulationBusy || count == 0);
        try
        {
            if (ImGui.Button(T("sim.run", new
            {
                count,
                hidden
            }) + "###sim.run"))
                state.RequestSimulation();
        }
        finally { ImGui.EndDisabled(); }
        if (state.SimulationBusy)
            Theme.Wrapped(T("sim.busy"), true);
        else if (state.SimulationStale || state.SimulationError != null)
            Theme.Wrapped(T(state.SimulationError ?? "sim.stale"), color: Theme.Warning);
        else if (state.Simulation is { } result)
        {
            var included = result.Rows.Count(x => x.Included);
            var verify = result.Rows.Count(x => !x.Included && (x.Historical || x.Shortage > 0));
            Theme.Wrapped(T("sim.summary", new
            {
                included,
                verify,
                skipped = result.Rows.Count - included - verify,
                bag = Signed(result.BagReleased),
                net = Signed(result.NetReleased),
                retainers = result.Retainers,
                peak = result.Peak,
                shortage = result.MissingSlots
            }));
            if (ImGui.CollapsingHeader(Label("sim.stores", "sim.stores"), Wide ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None))
                foreach (var change in result.Changes)
                {
                    var before = change.Before;
                    Theme.Wrapped(T("sim.store", new
                    {
                        name = OptimizationStorageLabel(before.Storage),
                        used = before.Occupied,
                        after = change.Occupied,
                        free = before.Empty,
                        left = change.Empty,
                        diff = Signed(change.Released),
                        quality = T("ui.inventoryQuality." + before.Quality.ToString().ToLowerInvariant()),
                        unknown = before.Unknown
                    }));
                }
        }
    }

    private string Signed(int value) => value.ToString("+0;-0;0", state.Text.Culture);

    private void DrawAllocation(Allocation row)
    {
        var reason = T("sim.reason." + row.Reason.ToString().ToLowerInvariant());
        if (row.Target is not { } target)
        {
            Theme.Wrapped(reason, color: Theme.Warning);
            return;
        }
        if (row.Requested == 0 && row.LocalReleased > 0)
        {
            Theme.Wrapped(T("sim.local", new
            {
                target = OptimizationStorageLabel(target),
                local = row.LocalReleased,
                reason
            }),
                color: row.Included ? Theme.Text : Theme.Warning);
            return;
        }
        var sources = row.Sources.Count == 0 ? T("common.unknown")
            : string.Join(" / ", row.Sources.Select(OptimizationStorageLabel));
        Theme.Wrapped(T("sim.row", new
        {
            sources,
            target = OptimizationStorageLabel(target),
            moved = row.Moved,
            requested = row.Requested,
            left = row.Remaining,
            stock = row.SourceLeft,
            local = row.LocalReleased,
            moves = row.Transfers,
            bag = Signed(row.BagReleased),
            net = Signed(row.NetReleased),
            splits = row.Splits,
            shortage = row.Shortage,
            reason,
            scope = T(row.Included ? "sim.plan" : "sim.potential")
        }), color: row.Included ? Theme.Text : Theme.Warning);
    }
}
