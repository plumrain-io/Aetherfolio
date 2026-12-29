using Aetherfolio.Core;

using Lumina.Excel.Sheets;

using QuestManager = FFXIVClientStructs.FFXIV.Client.Game.QuestManager;

namespace Aetherfolio.Game;

public sealed partial class LocalGameData
{
    /// <summary>只查当前物品的最多八个公开Lookup关联，不扫描配方表、不改变目录进度。</summary>
    public unsafe ItemFirstCraftStatus? ReadItemFirstCraft(uint itemId)
    {
        if (!framework.IsInFrameworkUpdateThread || itemId == 0)
            return null;

        var lookupSheet = data.GetExcelSheet<RecipeLookup>();
        if (!lookupSheet.TryGetRow(itemId, out var lookup))
            return null;

        Span<uint> ids = [lookup.CRP.RowId, lookup.BSM.RowId, lookup.ARM.RowId, lookup.GSM.RowId,
            lookup.LTW.RowId, lookup.WVR.RowId, lookup.ALC.RowId, lookup.CUL.RowId];
        var recipes = data.GetExcelSheet<Lumina.Excel.Sheets.Recipe>();
        var total = 0;
        var completed = 0;
        var uncrafted = 0;
        var owner = player.ContentId;
        var function = (nint)QuestManager.MemberFunctionPointers.IsRecipeComplete;
        var canRead = IsNativeRecipeProgressCompatible && IsLoggedIn && IsRuntimeReady
            && NotebookAgentReader.Executable(function);
        for (var i = 0; i < ids.Length; i++)
        {
            var id = ids[i];
            if (id == 0 || ids[..i].Contains(id) || !recipes.TryGetRow(id, out var recipe)
                || recipe.ItemResult.RowId != itemId || recipe.AmountResult == 0)
                continue;
            total++;
            if (!canRead)
                continue;
            var result = RecipeProgressReader.ReadFirstCraft(RecipeProgressReader.Facts(recipe), QuestManager.IsRecipeComplete);
            if (result is true)
                completed++;
            else if (result is false)
                uncrafted++;
        }
        if (total == 0)
            return null;
        if (!canRead || !IsLoggedIn || !IsRuntimeReady || player.ContentId != owner
            || (nint)QuestManager.MemberFunctionPointers.IsRecipeComplete != function)
            return new(total, 0, 0);
        return new(total, completed, uncrafted);
    }
}
