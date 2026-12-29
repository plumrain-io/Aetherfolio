using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

public enum RecipeCompletion
{
    Unknown, Incomplete, Complete, Locked
}

/// <summary>只读制作记录与首次制作材料规划分离；不保存游戏行、回调或原生指针。</summary>
internal static class RecipeProgressReader
{
    internal static RecipeProgressFacts Facts(Recipe recipe) => new(recipe.RowId, recipe.CraftType.RowId,
        recipe.RecipeLevelTable.Value.ClassJobLevel, recipe.Number, recipe.ExpRewarded,
        recipe.IsExpert, recipe.SecretRecipeBook.RowId, recipe.Quest.RowId, recipe.CollectableMetadataKey);

    internal static RecipeCompletion Read(RecipeProgressFacts recipe, int crafterLevel,
        Func<uint, bool> readComplete, Func<uint, bool?> readUnlocked)
    {
        if (recipe.Id == 0 || recipe.CraftType >= 8 || recipe.Level < 1 || recipe.Number < 1 || crafterLevel < 0)
            return RecipeCompletion.Unknown;

        var firstCraft = ReadFirstCraft(recipe, readComplete);
        if (firstCraft is true)
            return RecipeCompletion.Complete;
        if (firstCraft is null)
            return RecipeCompletion.Unknown;
        var unlocked = readUnlocked(recipe.Id);
        if (unlocked is null)
            return RecipeCompletion.Unknown;
        return unlocked.Value && crafterLevel >= recipe.Level ? RecipeCompletion.Incomplete : RecipeCompletion.Locked;
    }

    internal static bool? ReadFirstCraft(RecipeProgressFacts recipe, Func<uint, bool> readComplete)
    {
        if (recipe.Id == 0 || recipe.CraftType >= 8 || recipe.Level < 1 || recipe.Number < 1)
            return null;
        // 公开函数接收Recipe.RowId；首次制作记录不依赖当前职业、等级或解锁情况。
        if (readComplete(recipe.Id))
            return true;
        // 秘籍不在当前游戏首制位图覆盖范围内，false不能作为未制作证据；
        // 其他特殊配方同样保留未知，不以解锁状态代替制作记录。
        return !recipe.ExpRewarded || recipe.IsExpert || recipe.SecretBook != 0
            || recipe.Quest != 0 || recipe.Collectable != 0 ? null : false;
    }
}

internal readonly record struct RecipeProgressFacts(uint Id, uint CraftType, int Level, int Number,
    bool ExpRewarded, bool IsExpert, uint SecretBook, uint Quest, uint Collectable);
