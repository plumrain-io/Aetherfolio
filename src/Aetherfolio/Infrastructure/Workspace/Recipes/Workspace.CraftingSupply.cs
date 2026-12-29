using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private sealed record SupplyInput(long Scope, long List, int Catalog, InventorySnapshot Bag, HashSet<ItemKey> Direct);
    private SupplyInput? supplyInput;
    private Task<CraftingSupplyPlan>? supplyTask;
    private BackgroundOperationCancellation? supplyCancellation;
    private CraftingSupplyPlan? supplyResult;
    public string? SupplyError
    {
        get; private set;
    }
    public bool SupplyBusy => supplyTask != null;
    public CraftingSupplyPlan? SupplyResult => SupplyCurrent ? supplyResult : null;
    private bool SupplyCurrent => supplyInput is { } input && input.Scope == PersonalScopeRevision
        && input.List == CraftingListRevision && Page == WorkspacePage.CraftingList && !updatesPaused && !InventoryCacheResetBusy
        && input.Catalog == Game.RecipeCatalogRevision && ReferenceEquals(input.Bag, Game.Snapshot)
        && input.Direct.SetEquals(DirectPurchase);

    public void ReleaseSupply()
    {
        supplyCancellation?.Cancel();
        supplyInput = null;
        supplyResult = null;
        SupplyError = null;
    }

    public void PreviewSupply(IReadOnlyList<CraftingSupplyGoal> goals)
    {
        if (disposed || updatesPaused || SupplyBusy || InventoryCacheResetBusy || !session.CanRead)
            return;
        ReleaseSupply();
        var bag = Game.Snapshot;
        if (bag.Quality != DataQuality.Fresh || !bag.IsComplete)
        {
            SupplyError = "retainer.withdraw.freshBagRequired";
            return;
        }
        var direct = DirectPurchase.ToHashSet();
        var recipes = Game.Recipes;
        var frozen = goals.ToArray();
        supplyInput = new(PersonalScopeRevision, CraftingListRevision, Game.RecipeCatalogRevision, bag, direct);
        supplyTask = background.RunCancelable(out supplyCancellation, token => CraftingSupplyPlan.Build(frozen, recipes.Select(x => x.Definition), bag, direct, token));
    }

    private void UpdateCraftingSupply()
    {
        if (supplyInput != null && !SupplyCurrent)
        {
            ReleaseSupply();
            SupplyError = "sim.stale";
        }
        if (supplyTask?.IsCompleted != true)
            return;
        var task = supplyTask;
        supplyTask = null;
        supplyCancellation = null;
        try
        {
            var result = task.GetAwaiter().GetResult();
            if (SupplyCurrent)
                supplyResult = result;
        }
        catch (OperationCanceledException) when (!SupplyCurrent)
        {
            // 已撤销的预览不回写错误。
        }
        catch (Exception ex)
        {
            if (SupplyCurrent)
                SupplyError = "supply.invalid";
            Trace.Fault("crafting.supply", ex);
        }
    }
}
