using Aetherfolio.Core;

using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

/// <summary>从原生笔记列表和秘籍关联读取分类，不使用首次制作资格或名称猜用途。</summary>
internal static class RecipeNotebookCategoryReader
{
    internal static RecipeNotebookCategory Read(uint recipeNotebookList, uint secretRecipeBook, bool hasNotebook)
    {
        if (!hasNotebook)
            return RecipeNotebookCategory.Unknown;
        if (secretRecipeBook != 0)
            return RecipeNotebookCategory.Master;
        // 原生分级列表在1000以下；1000以上为特殊列表，秘籍须先按明确的书关联分开。
        // 一级分类与分区解析分离；即使分区数据缺失也不能把宇宙探索误归入秘籍。
        return recipeNotebookList < 1000 ? RecipeNotebookCategory.LevelBased : RecipeNotebookCategory.Special;
    }
}

/// <summary>目录加载时提取的笔记标签；宇宙探索没有可展示的原生分区名。</summary>
public sealed record RecipeSpecialSection(RecipeSpecialFilter Key, string Category, string Division, byte Order)
{
    public static readonly RecipeSpecialSection Cosmic = new(new(uint.MaxValue), "", "", byte.MaxValue);
}

internal sealed class RecipeSpecialIndex
{
    private readonly Dictionary<uint, RecipeSpecialSection> byList = [];
    private readonly HashSet<uint> cosmicRecipes = [];

    internal void ReadDivisions(IEnumerable<NotebookDivision> divisions)
    {
        // 特殊笔记列表从 1000 重新按八职业排布，不能直接对整个列表 ID 除八。
        // 中庸工艺馆等按职业拆成多个同名分区；选最小分区 ID 作为同一分类内的共同键。
        var shared = new Dictionary<(uint Category, string Name), RecipeSpecialSection>();
        foreach (var division in divisions.Where(x => x.RowId >= 1000).OrderBy(x => x.RowId))
        {
            var parent = division.NotebookDivisionCategory;
            if (parent.RowId is 0 or 1 || !parent.IsValid || division.AllowedCraftTypes.Count != 8)
                continue;
            var name = division.Name.ToString().Trim();
            var category = parent.Value.Name.ToString().Trim();
            if (name.Length == 0 || category.Length == 0)
                continue;
            if (!shared.TryGetValue((parent.RowId, name), out var section))
            {
                section = new(new(parent.RowId, division.RowId), category, name, parent.Value.Index);
                shared.Add((parent.RowId, name), section);
            }
            for (var job = 0; job < 8; job++)
                if (division.AllowedCraftTypes[job])
                    byList[checked(1000 + (division.RowId - 1000) * 8 + (uint)job)] = section;
        }
    }

    internal void ReadCosmicRecipes(IEnumerable<WKSMissionRecipe> missions)
    {
        // 不把未命名/搜索排除分区一概当作宇宙探索，须有该配方本身的任务关联。
        foreach (var mission in missions)
            foreach (var recipe in mission.Recipe)
                if (recipe.RowId != 0)
                    cosmicRecipes.Add(recipe.RowId);
    }

    internal RecipeSpecialSection? Find(uint recipeId, uint list, uint job)
    {
        if (list < 1000 || list % 8 != job)
            return null;
        return cosmicRecipes.Contains(recipeId) ? RecipeSpecialSection.Cosmic : byList.GetValueOrDefault(list);
    }
}
