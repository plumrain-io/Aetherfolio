using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private void RestorePlanningSelection()
    {
        SelectedRecipes.Clear();
        SelectedRecipes.UnionWith(Personal.RecipeTargets);
        DirectPurchase.Clear();
        DirectPurchase.UnionWith(Personal.DirectPurchaseItems);
        RecipeSelectionRevision++;
        InvalidatePlan();
    }

    public void SetRecipeTargets(IEnumerable<uint> recipeIds, bool selected)
    {
        if (disposed || updatesPaused || selected && (!RecipeProgressReady || RecipeProgressInProgress))
            return;
        var ids = recipeIds.ToHashSet();
        // 点击时按当前托管目录再次核验，旧结果不能把已经完成/锁定/未知的配方加入目标。
        var next = RecipeTargetSelection.Apply(RecipeBrowserRows().Where(row => ids.Contains(row.RecipeId)), SelectedRecipes, selected);
        if (SelectedRecipes.SetEquals(next) || !PersistPlanningSelection(next, DirectPurchase))
            return;
        SelectedRecipes.Clear();
        SelectedRecipes.UnionWith(next);
        RecipeSelectionRevision++;
        InvalidatePlan();
        Trace.Event("goals.selection", $"scope={ids.Count};selected={selected};targets={SelectedRecipes.Count}");
    }

    public void ClearRecipeTargets()
    {
        if (disposed || updatesPaused || SelectedRecipes.Count == 0 && DirectPurchase.Count == 0)
            return;
        if (!PersistPlanningSelection([], []))
            return;
        SelectedRecipes.Clear();
        DirectPurchase.Clear();
        RecipeSelectionRevision++;
        InvalidatePlan();
        Trace.Event("goals.selection.clear");
    }

    public void SetDirectPurchase(ItemKey item, bool selected)
    {
        if (disposed || updatesPaused || item.ItemId == 0)
            return;
        var next = DirectPurchase.ToHashSet();
        if (selected)
            next.Add(item);
        else
            next.Remove(item);
        if (DirectPurchase.SetEquals(next) || !PersistPlanningSelection(SelectedRecipes, next))
            return;
        DirectPurchase.Clear();
        DirectPurchase.UnionWith(next);
        InvalidatePlan();
        if (SelectedRecipes.Count > 0)
            BuildPlan();
        Trace.Event("plan.purchase", $"itemId={item.ItemId};hq={item.IsHQ};selected={selected}");
    }

    private void PruneCompletedTargets()
    {
        var retained = GoalSelection.Reconcile(SelectedRecipes, CurrentRecipeGoals());
        if (SelectedRecipes.SetEquals(retained) || !PersistPlanningSelection(retained, DirectPurchase))
            return;
        RecipeSelectionRevision++;
        SelectedRecipes.Clear();
        SelectedRecipes.UnionWith(retained);
    }

    private bool PersistPlanningSelection(IEnumerable<uint> recipeTargets, IEnumerable<ItemKey> directPurchase)
    {
        if (!CanSave || store is null || !session.CanRead || PolicyDirty)
        {
            NoticeKey = "goals.saveUnavailable";
            return false;
        }
        try
        {
            var targets = recipeTargets.Distinct().Order().ToList();
            var purchases = directPurchase.Distinct().OrderBy(x => x.ItemId).ThenBy(x => x.IsHQ).ToList();
            Personal = PersonalDataEditor.SaveChanges(Personal, data =>
            {
                data.RecipeTargets = targets;
                data.DirectPurchaseItems = purchases;
            }, store.Save);
            Recovered = false;
            NoticeKey = null;
            Trace.Event("goals.selection.persist", $"targets={targets.Count};purchaseOverrides={purchases.Count}");
            return true;
        }
        catch (Exception ex)
        {
            Fail("goals.selection.persist", ex);
            return false;
        }
    }
}
