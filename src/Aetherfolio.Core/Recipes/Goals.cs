namespace Aetherfolio.Core;

public enum GoalProgress
{
    Unknown, Incomplete, Complete, Locked
}

public sealed record RecipeGoal(uint RecipeId, ItemKey Output, long Yield, GoalProgress Progress);

public sealed class AmbiguousGoalException(ItemKey output, IReadOnlyList<uint> recipeIds)
    : Exception($"Multiple selected recipes produce {output}: {string.Join(", ", recipeIds)}. Select one recipe per output before planning.")
{
    public ItemKey Output { get; } = output;
    public IReadOnlyList<uint> RecipeIds { get; } = recipeIds;
}

public static class GoalSelection
{
    public static HashSet<uint> Reconcile(IEnumerable<uint> selectedIds, IEnumerable<RecipeGoal> goals)
    {
        ArgumentNullException.ThrowIfNull(selectedIds);
        ArgumentNullException.ThrowIfNull(goals);
        var selected = selectedIds.ToHashSet();
        var beforeCount = selected.Count;
        // 仅权威回读明确完成时移除；读取失败、缺行与锁定都不能被解释为已完成。
        selected.ExceptWith(goals.Where(x => x.Progress == GoalProgress.Complete).Select(x => x.RecipeId));
        CoreTrace.Verbose(3000, $"goals.reconciled; before={beforeCount}; retained={selected.Count}; removed={beforeCount - selected.Count}");
        return selected;
    }

    public static IReadOnlyList<RecipeGoal> Actionable(IEnumerable<uint> selectedIds, IEnumerable<RecipeGoal> goals)
    {
        ArgumentNullException.ThrowIfNull(selectedIds);
        ArgumentNullException.ThrowIfNull(goals);
        var selected = selectedIds.ToHashSet();
        var actionable = goals.Where(x => selected.Contains(x.RecipeId) && x.Progress == GoalProgress.Incomplete)
            .OrderBy(x => x.RecipeId).ToArray();
        // 材料展开按产物选配方；同产物的两个首次制作目标不能静默合并为其中一个配方。
        var conflict = actionable.GroupBy(x => x.Output).Where(x => x.Count() > 1)
            .OrderBy(x => x.Key.ItemId).ThenBy(x => x.Key.IsHQ).FirstOrDefault();
        if (conflict is not null)
        {
            CoreTrace.Warning(3090, $"goals.ambiguousOutput; output={conflict.Key}; count={conflict.Count()}");
            throw new AmbiguousGoalException(conflict.Key, conflict.Select(x => x.RecipeId).ToArray());
        }
        CoreTrace.Verbose(3001, $"goals.actionable; selected={selected.Count}; actionable={actionable.Length}");
        return actionable;
    }
}

/// <summary>批量选择只修改本次筛选内的目标；特殊、未知、锁定或完成配方不能新增为材料目标。</summary>
public static class RecipeTargetSelection
{
    public static bool CanSelect(RecipeBrowserRow row) => row.IsSelectable && row.Progress == GoalProgress.Incomplete;

    public static HashSet<uint> Apply(IEnumerable<RecipeBrowserRow> filteredRows, IReadOnlySet<uint> selectedIds, bool selected)
    {
        ArgumentNullException.ThrowIfNull(filteredRows);
        ArgumentNullException.ThrowIfNull(selectedIds);
        var result = selectedIds.ToHashSet();
        foreach (var row in filteredRows)
        {
            if (!selected)
                result.Remove(row.RecipeId);
            else if (CanSelect(row))
                result.Add(row.RecipeId);
        }
        return result;
    }
}
