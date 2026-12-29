using System.Globalization;

using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace Aetherfolio.Game;

public sealed partial class LocalGameData
{
    private static readonly bool nativeCraftingNotebookCompatible =
        NativeNotebookCompatibility.SupportsCrafting(typeof(AgentRecipeNote));
    private static readonly bool nativeGatheringNotebookCompatible =
        NativeNotebookCompatibility.SupportsGathering(typeof(AgentGatheringNote));

    public bool IsNativeNotebookCompatible(NotebookKind kind)
        => IsCompatible && NotebookAgentReader.Supports(kind) && (kind switch
        {
            NotebookKind.Crafting => nativeCraftingNotebookCompatible,
            NotebookKind.Gathering => nativeGatheringNotebookCompatible,
            _ => false
        });

    public enum GatheringProgressChunkStatus
    {
        Unavailable, InProgress, Complete
    }
    public GatheringNotebookIndex ReadGatheringNotebookIndex(CancellationToken token)
        => GatheringNotebookReader.Read(data.Excel, token, ex => trace.Fault("notebook.recordability", ex));

    private GatheringNotebookFact[] gatheringNotebookFacts = [];
    private GatheringNotebookIndex? gatheringNotebookProgressIndex;
    private GatheringCompletionAccumulator? gatheringNotebookProgressDraft;
    private int gatheringNotebookProgressCursor;
    private ulong gatheringNotebookProgressOwner;

    public IReadOnlyList<GatheringNotebookFact> GatheringNotebookFacts => gatheringNotebookFacts;
    public int GatheringNotebookProgressReadCount => gatheringNotebookProgressCursor;

    public void SetGatheringNotebookFacts(GatheringNotebookIndex index, IReadOnlyList<ItemGatheringSource> sources,
        Func<uint, string?> name)
    {
        gatheringNotebookProgressIndex = index;
        gatheringNotebookFacts = CreateGatheringNotebookFacts(index, sources, name);
        gatheringNotebookProgressDraft = null;
        gatheringNotebookProgressCursor = 0;
        gatheringNotebookProgressOwner = 0;
    }

    public void SetGatheringNotebookSources(IReadOnlyList<ItemGatheringSource> sources)
    {
        var members = gatheringNotebookFacts.Select(x => x.ItemId).ToHashSet();
        var grouped = sources.Where(x => members.Contains(x.ItemId)).GroupBy(x => x.ItemId)
            .ToDictionary(x => x.Key, x => (IReadOnlyList<ItemGatheringSource>)Array.AsReadOnly(x.ToArray()));
        gatheringNotebookFacts = gatheringNotebookFacts
            .Select(fact => fact with { Sources = grouped.GetValueOrDefault(fact.ItemId) ?? [] })
            .ToArray();
    }

    private static GatheringNotebookFact[] CreateGatheringNotebookFacts(GatheringNotebookIndex index,
        IReadOnlyList<ItemGatheringSource> sources, Func<uint, string?> name)
    {
        var ids = index.ItemIds.ToArray();
        var members = ids.ToHashSet();
        var grouped = sources.Where(x => members.Contains(x.ItemId)).GroupBy(x => x.ItemId)
            .ToDictionary(x => x.Key, x => (IReadOnlyList<ItemGatheringSource>)x.ToArray());
        return ids
            .Select(id => new GatheringNotebookFact(id, name(id) ?? id.ToString(CultureInfo.InvariantCulture),
                grouped.GetValueOrDefault(id) ?? [], index.Completion(id))).ToArray();
    }

    public void ResetGatheringNotebookProgress()
    {
        gatheringNotebookFacts = gatheringNotebookFacts
            .Select(x => x with { Completion = gatheringNotebookProgressIndex?.Completion(x.ItemId) ?? GatheringCompletion.Unknown }).ToArray();
        gatheringNotebookProgressDraft = null;
        gatheringNotebookProgressCursor = 0;
        gatheringNotebookProgressOwner = 0;
    }

    public void ClearGatheringNotebookFacts()
    {
        gatheringNotebookFacts = [];
        gatheringNotebookProgressIndex = null;
        gatheringNotebookProgressDraft = null;
        gatheringNotebookProgressCursor = 0;
        gatheringNotebookProgressOwner = 0;
    }

    public unsafe GatheringProgressChunkStatus RefreshGatheringNotebookProgress()
    {
        if (!framework.IsInFrameworkUpdateThread || !IsNativeGatheringProgressCompatible || !IsLoggedIn || !IsRuntimeReady
            || gatheringNotebookProgressIndex is not { HasRecordableEntries: true })
            return GatheringProgressChunkStatus.Unavailable;
        var function = (nint)FFXIVClientStructs.FFXIV.Client.Game.QuestManager.MemberFunctionPointers.IsGatheringItemGathered;
        if (!NotebookAgentReader.Executable(function))
        {
            ResetGatheringNotebookProgress();
            return GatheringProgressChunkStatus.Unavailable;
        }
        try
        {
            var owner = player.ContentId;
            if (gatheringNotebookProgressOwner != 0 && gatheringNotebookProgressOwner != owner)
                ResetGatheringNotebookProgress();
            gatheringNotebookProgressOwner = owner;
            const int batch = 64;
            var facts = gatheringNotebookFacts;
            if (gatheringNotebookProgressCursor == 0 || gatheringNotebookProgressDraft?.Count != facts.Length)
                gatheringNotebookProgressDraft = new(facts.Length);
            var end = Math.Min(gatheringNotebookFacts.Length, gatheringNotebookProgressCursor + batch);
            for (var i = gatheringNotebookProgressCursor; i < end; i++)
            {
                var completion = gatheringNotebookProgressIndex.Completion(facts[i].ItemId,
                    FFXIVClientStructs.FFXIV.Client.Game.QuestManager.IsGatheringItemGathered);
                gatheringNotebookProgressDraft.Set(i, completion);
            }
            if (!IsLoggedIn || !IsRuntimeReady || player.ContentId != owner
                || (nint)FFXIVClientStructs.FFXIV.Client.Game.QuestManager.MemberFunctionPointers.IsGatheringItemGathered != function)
            {
                ResetGatheringNotebookProgress();
                return GatheringProgressChunkStatus.Unavailable;
            }
            gatheringNotebookProgressCursor = end;
            if (end < facts.Length)
                return GatheringProgressChunkStatus.InProgress;
            var completed = gatheringNotebookProgressDraft.Complete();
            gatheringNotebookFacts = facts.Select((fact, index) => fact with { Completion = completed[index] }).ToArray();
            gatheringNotebookProgressDraft = null;
            gatheringNotebookProgressCursor = 0;
            gatheringNotebookProgressOwner = 0;
            return GatheringProgressChunkStatus.Complete;
        }
        catch
        {
            ResetGatheringNotebookProgress();
            return GatheringProgressChunkStatus.Unavailable;
        }
    }

    public unsafe NotebookBlockReason ReadNotebookState(NotebookKind kind)
        => TryNotebookAgent(kind, out _);

    private unsafe NotebookBlockReason TryNotebookAgent(NotebookKind kind, out NotebookAgent agent)
    {
        agent = default;
        if (!framework.IsInFrameworkUpdateThread || !IsRuntimeReady)
            return NotebookBlockReason.Unavailable;
        if (!IsNativeNotebookCompatible(kind))
            return NotebookBlockReason.Incompatible;
        if (!IsLoggedIn)
            return NotebookBlockReason.LoggedOut;
        var function = NotebookFunction(kind);
        if (!NotebookAgentReader.Executable(function)
            || !NotebookAgentReader.TryRead(gameGui.GetUIModule().Address, kind, out agent))
            return NotebookBlockReason.Unavailable;
        // 不再用CanActivate预先禁用动作；除已知制作冲突外，让原生Open调用及游戏自行处理资格。
        return NotebookBlockReason.None;
    }

    public unsafe NotebookBlockReason OpenNotebook(NotebookKind kind, uint itemId, uint recipeId, GatheringNotebookIndex? gatheringIndex = null)
    {
        if (!framework.IsInFrameworkUpdateThread || !IsRuntimeReady)
            return NotebookBlockReason.Unavailable;
        if (!IsNativeNotebookCompatible(kind))
            return NotebookBlockReason.Incompatible;
        if (!IsLoggedIn)
            return NotebookBlockReason.LoggedOut;
        if (kind == NotebookKind.Crafting)
        {
            // 详情配方不一定属于保守规划目录；从实际Recipe表验证，不依赖FindRecipe的子集。
            if (recipeId == 0 || recipeId > uint.MaxValue - 0x10000
                || !data.GetExcelSheet<Lumina.Excel.Sheets.Recipe>().TryGetRow(recipeId, out var recipe)
                || recipe.ItemResult.RowId != itemId || itemId == 0)
                return NotebookBlockReason.NotApplicable;
        }
        else if (kind != NotebookKind.Gathering || recipeId != 0 || gatheringIndex?.Contains(itemId) != true)
            return NotebookBlockReason.NotApplicable;
        var owner = player.ContentId;
        var function = NotebookFunction(kind);
        var reason = TryNotebookAgent(kind, out var agent);
        if (reason != NotebookBlockReason.None)
            return reason;
        // 资格检查后再次复制，避免资格函数期间变更了目标；不保留这些地址到下一帧。
        if (!IsLoggedIn || player.ContentId != owner || !IsRuntimeReady
            || NotebookFunction(kind) != function || !NotebookAgentReader.Executable(function)
            || !NotebookAgentReader.TryRead(gameGui.GetUIModule().Address, kind, out var checkedAgent)
            || checkedAgent != agent)
            return NotebookBlockReason.Unavailable;
        if (kind == NotebookKind.Crafting)
            ((AgentRecipeNote*)agent.Address)->OpenRecipeByRecipeIdInternal(recipeId + 0x10000);
        else
            ((AgentGatheringNote*)agent.Address)->OpenGatherableByItemId((ushort)itemId);
        return NotebookBlockReason.None;
    }

    private static unsafe nint NotebookFunction(NotebookKind kind) => kind switch
    {
        NotebookKind.Crafting => (nint)AgentRecipeNote.MemberFunctionPointers.OpenRecipeByRecipeIdInternal,
        NotebookKind.Gathering => (nint)AgentGatheringNote.MemberFunctionPointers.OpenGatherableByItemId,
        _ => 0
    };
}
