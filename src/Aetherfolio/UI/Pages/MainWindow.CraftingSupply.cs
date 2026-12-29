using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private readonly Dictionary<uint, CraftingSupplyGoal> supplyDraft = [];
    private long supplyListRevision = -1;
    private void DrawSupplyPreview(CraftingListDefinition list)
    {
        if (!ImGui.CollapsingHeader(Label("supply.open", "supply.open")))
            return;
        if (supplyListRevision != state.CraftingListRevision || supplyDraft.Count == 0)
        {
            supplyListRevision = state.CraftingListRevision;
            supplyDraft.Clear();
            foreach (var entry in list.Entries)
                supplyDraft[entry.RecipeId] = new(entry.RecipeId, CraftingGoalKind.AdditionalCrafts, entry.Crafts);
        }
        Theme.Wrapped(T("supply.scope"), true);
        Child("supply.inputs", new(0, Theme.Space(126)), true, () =>
        {
            foreach (var entry in list.Entries)
            {
                var goal = supplyDraft[entry.RecipeId];
                var kind = (int)goal.Kind;
                var quantity = (int)goal.Quantity;
                ImGui.PushID((int)entry.RecipeId);
                try
                {
                    ImGui.TextUnformatted(state.Game.FindRecipe(entry.RecipeId)?.Output.Name ?? $"#{entry.RecipeId}");
                    ImGui.SetNextItemWidth(Theme.Space(165));
                    var changed = ImGui.Combo("###kind", ref kind, [T("supply.crafts"), T("supply.items"), T("supply.stock")], 3);
                    ImGui.SameLine();
                    changed |= NumberInput.DrawInt("###quantity", ref quantity, 1, UserInputLimits.MaximumCrafts);
                    if (changed)
                    {
                        supplyDraft[entry.RecipeId] = new(entry.RecipeId, (CraftingGoalKind)kind, quantity);
                        state.ReleaseSupply();
                    }
                }
                finally { ImGui.PopID(); }
            }
        });
        if (!state.SupplyBusy && Button("supply.calculate", "supply.calculate"))
            state.PreviewSupply(supplyDraft.Values.ToArray());
        if (state.SupplyBusy || state.SupplyError != null)
            Theme.Wrapped(T(state.SupplyError ?? "common.loading"), true);
        if (state.SupplyResult is not { } plan)
            return;
        string Name(ItemKey item) => (state.Game.FindItem(item.ItemId)?.Name ?? $"#{item.ItemId}") + QualityMark(item);
        Child("supply.results", new(0, Theme.Space(152)), true, () =>
        {
            foreach (var batch in plan.Batches)
                Theme.Wrapped(T("supply.output", new
                {
                    name = Name(batch.Output),
                    amount = batch.Requested,
                    used = batch.Allocated,
                    crafts = batch.Crafts,
                    extra = batch.Extra
                }));
            foreach (var m in plan.Materials.Requirements)
                Theme.Wrapped(T("supply.material", new
                {
                    name = Name(m.Item),
                    amount = m.RequiredQuantity,
                    used = m.RequiredQuantity - m.MissingQuantity,
                    missing = m.MissingQuantity,
                    action = m.Crafts.HasValue ? T("supply.batches", new
                    {
                        count = m.Crafts
                    }) : T("supply.source")
                }));
        });
        if (Button("supply.prepare", "supply.prepare"))
        {
            var items = plan.Materials.Procurement.Where(m => m.MissingQuantity > 0)
                .Select(m => new RetainerWithdrawalItem(m.Item.ItemId, m.MissingQuantity!.Value, m.Item.IsHQ)).ToArray();
            if (items.Length == 0)
                state.NoticeKey = "retainer.withdraw.noShortfall";
            else if (items.Length > RetainerWithdrawalList.MaximumEntries || items.Any(x => x.ItemId < 2 || x.Quantity > RetainerWithdrawalList.MaximumQuantity))
                state.NoticeKey = "retainer.withdraw.invalid";
            else
                PreviewRetainerWithdrawalItems(items);
        }
    }
}
