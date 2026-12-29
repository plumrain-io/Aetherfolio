using Aetherfolio.Core;
using Aetherfolio.Game;

internal static class RecipeNotebookCategoryReaderTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Recipe notebook classification follows native sections independently of first-craft eligibility", () =>
        {
            for (uint job = 0; job < 8; job++)
            {
                if (RecipeNotebookCategoryReader.Read(job, 0, true) != RecipeNotebookCategory.LevelBased
                    || RecipeNotebookCategoryReader.Read(1000 + job, 1, true) != RecipeNotebookCategory.Master
                    || RecipeNotebookCategoryReader.Read(1136 + job, 0, true) != RecipeNotebookCategory.Special)
                    throw new Exception("Notebook categories must remain consistent across all crafting jobs.");
            }
        });
        test("Cosmic recipe notebook lists remain special and missing references remain unknown", () =>
        {
            if (RecipeNotebookCategoryReader.Read(1496, 0, true) != RecipeNotebookCategory.Special
                || RecipeNotebookCategoryReader.Read(999, 0, true) != RecipeNotebookCategory.LevelBased
                || RecipeNotebookCategoryReader.Read(1000, 0, true) != RecipeNotebookCategory.Special
                || RecipeNotebookCategoryReader.Read(uint.MaxValue, 0, false) != RecipeNotebookCategory.Unknown
                || RecipeNotebookCategoryReader.Read(1000, 1, false) != RecipeNotebookCategory.Unknown)
                throw new Exception("Activity lists must not be inferred as master books or valid missing lists.");
        });
    }
}
