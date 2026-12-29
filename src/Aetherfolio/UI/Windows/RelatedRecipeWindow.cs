using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Plugin.Services;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>Explicit, exact-ID directed search. Reuses RecipeBrowser without changing the workbench's query, selection or history.</summary>
public sealed class RelatedRecipeWindow(Workspace state)
    : WorkspaceWindow(state.Text, "detail.searchUses", "Aetherfolio.RelatedRecipes"), IDisposable
{
    private readonly RecipeBrowserViewModel view = new();
    private readonly IntegerRangeDraft levelDraft = new();
    private readonly ExceptionCircuitBreaker drawing = new();
    private StyleScope? windowStyle;
    private uint itemId;
    private bool uses;
    private long scope;
    private int catalog = -1, progress = -1;
    private IReadOnlyList<RecipeBrowserRow> rows = [];
    private IReadOnlyList<ItemRecipeInfo> relations = [];
    private IReadOnlyDictionary<uint, ItemRecipeInfo> recipesById = new Dictionary<uint, ItemRecipeInfo>();
    private WeakReference<ItemKnowledgeIndex>? observedKnowledge;
    private uint treeRecipe;
    private RecipeTreeNode? tree;
    public override string RecoveryTitle => (state.Game.FindItem(itemId)?.Name ?? "") + " · " + state.Text.T(uses ? "detail.craftingUse" : "detail.craftingSource");

    public void Open(uint targetItem, bool ingredient)
    {
        drawing.Reset();
        itemId = targetItem;
        uses = ingredient;
        scope = state.PersonalScopeRevision;
        view.Reset();
        levelDraft.Reset();
        view.Progress = (int)RecipeProgressFilter.Any;
        view.Notebook = (int)RecipeNotebookFilter.All;
        catalog = progress = -1;
        rows = [];
        relations = [];
        recipesById = new Dictionary<uint, ItemRecipeInfo>();
        observedKnowledge = null;
        tree = null;
        treeRecipe = 0;
        Size = new(760, 520);
        SizeCondition = ImGuiCond.FirstUseEver;
        state.EnsureRecipeCatalog();
        Restore();
    }

    public void Synchronize()
    {
        if (scope != state.PersonalScopeRevision)
        {
            IsOpen = false;
            Release();
        }
    }

    public override void OnClose() => ExceptionBoundary.Run("ui.relatedRecipes.close", Close, Report);
    private void Close()
    {
        IsOpen = false;
        Release();
    }
    private void Report(string operation, Exception error) => state.Trace.Fault(operation, error);
    public override void PreDraw() => drawing.Run("ui.relatedRecipes.preDraw", () =>
    {
        if (scope == state.PersonalScopeRevision)
            SetWindowTitle(RecoveryTitle);
        windowStyle = Theme.Window();
    }, Report, Close);
    public override void PostDraw()
    {
        var style = windowStyle;
        windowStyle = null;
        ExceptionBoundary.Run("ui.relatedRecipes.postDraw", () => style?.Dispose(), Report, Close);
    }
    private void Release()
    {
        rows = [];
        relations = [];
        recipesById = new Dictionary<uint, ItemRecipeInfo>();
        observedKnowledge = null;
        view.Reset();
        tree = null;
        treeRecipe = 0;
        itemId = 0;
    }

    public override void Draw() => drawing.Run("ui.relatedRecipes.draw", DrawCore, Report, Close);

    private void DrawCore()
    {
        RepairRestoredBounds();
        using var content = Theme.Content();
        using var tooltip = Theme.TooltipArea();
        if (scope != state.PersonalScopeRevision)
        {
            Close();
            return;
        }
        state.UseKnowledge();
        var index = state.Knowledge;
        if (index is null || state.Game.Recipes.Count == 0)
        {
            var failed = index is null && state.KnowledgeFailed
                || state.Game.Recipes.Count == 0 && state.RecipeCatalogFailed;
            ImGui.TextColored(failed ? Theme.Warning : Theme.Muted,
                state.Text.T(failed ? state.KnowledgeFailed ? "info.failed" : "goals.catalogFailed" : "common.loading"));
            if (failed && ImGui.Button(state.Text.T("browse.retry") + "###related.retry"))
            {
                if (state.KnowledgeFailed)
                    state.RetryKnowledge();
                if (state.RecipeCatalogFailed)
                    state.LoadRecipes();
            }
            return;
        }
        if (catalog != state.Game.RecipeCatalogRevision || progress != state.RecipeProgressRevision
            || observedKnowledge?.TryGetTarget(out var previous) != true || !ReferenceEquals(previous, index))
        {
            catalog = state.Game.RecipeCatalogRevision;
            progress = state.RecipeProgressRevision;
            relations = uses ? index.Uses(itemId) : index.Sources(itemId);
            recipesById = relations.ToDictionary(x => x.Id);
            observedKnowledge = new(index);
            tree = null;
            treeRecipe = 0;
            rows = state.RecipeBrowserRows(relations.Select(x => x.Id).ToHashSet());
            view.Dirty = true;
        }
        ImGui.SetNextItemWidth(-1);
        view.Dirty |= TextInput.WithHint("###related.query", state.Text.T("related.search"), ref view.Text, UserInputLimits.SearchExpression);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(state.Text.T("related.searchHint"));
        view.Dirty |= IntegerRangeInput.Draw("related.level", state.Text.T("goals.levelRange"),
            state.Text.T("filter.range.minimum"), state.Text.T("filter.range.maximum"), levelDraft,
            ref view.MinimumLevel, ref view.MaximumLevel, 1, 100);
        ImGui.TextUnformatted(state.Text.T("detail.job"));
        ImGui.SetNextItemWidth(Math.Min(Theme.Space(180), ImGui.GetContentRegionAvail().X));
        var jobPreview = view.CraftTypes.Count == 0 ? state.Text.T("browse.all")
            : rows.FirstOrDefault(x => view.CraftTypes.Contains(x.CraftType)) is { } current
                ? JobFilterSelection.CraftLabel(state.Text, current.CraftType, current.CraftName) : "";
        if (ImGui.BeginCombo("###related.job", jobPreview))
        {
            try
            {
                if (ImGui.Selectable(state.Text.T("browse.all"), view.CraftTypes.Count == 0))
                {
                    view.CraftTypes.Clear();
                    view.Dirty = true;
                }
                foreach (var job in rows.DistinctBy(x => x.CraftType))
                    if (TextChoice.Draw("related.job." + job.CraftType,
                        JobFilterSelection.CraftLabel(state.Text, job.CraftType, job.CraftName, compact: false),
                        view.CraftTypes.Contains(job.CraftType)))
                    {
                        view.CraftTypes.Clear();
                        view.CraftTypes.Add(job.CraftType);
                        view.Dirty = true;
                    }
            }
            finally
            {
                ImGui.EndCombo();
            }
        }
        if (view.Dirty)
        {
            view.Dirty = false;
            try
            {
                view.Results = RecipeBrowser.Query(rows, new(Text: view.Text, CraftTypes: view.CraftTypes.Count == 0 ? null : view.CraftTypes,
                    MinLevel: Math.Min(view.MinimumLevel, view.MaximumLevel), MaxLevel: Math.Max(view.MinimumLevel, view.MaximumLevel),
                    Progress: RecipeProgressFilter.Any, Notebook: RecipeNotebookFilter.All));
                view.Error = null;
            }
            catch (RecipeQueryException error)
            {
                view.Error = error.Message;
                view.Results = new([], 0);
            }
            if (tree is not null && !view.Results.Rows.Any(row => row.RecipeId == treeRecipe))
            {
                tree = null;
                treeRecipe = 0;
            }
        }
        if (view.Error is not null)
            ImGui.TextColored(Theme.Warning, state.Text.T(view.Error));
        ImGui.TextDisabled(state.FormatCount(view.Results.Total));
        var reservedTreeSpace = tree is not null;
        if (!RelatedRecipeLayout.BeginTable(view.Results.Rows.Count, reservedTreeSpace))
            return;
        try
        {
            ImGui.TableSetupColumn(state.Text.T("item.name"));
            ImGui.TableSetupColumn(state.Text.T("detail.job"));
            ImGui.TableSetupColumn("Lv.");
            ImGui.TableSetupColumn(state.Text.T("detail.consumed"));
            ImGui.TableSetupColumn(state.Text.T("detail.recipeMaterials"));
            ImGui.TableHeadersRow();
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(view.Results.Rows.Count);
                while (clipper.Step())
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    {
                        var row = view.Results.Rows[i];
                        ImGui.PushID((int)row.RecipeId);
                        try
                        {
                            ImGui.TableNextRow();
                            ImGui.TableNextColumn();
                            if (TextChoice.Draw("output", row.Name, false) && state.Game.FindItem(row.Output.ItemId) is { } item)
                                state.OpenItemInformation(item, related: true);
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(JobFilterSelection.CraftLabel(state.Text, row.CraftType, row.CraftName));
                            if (ImGui.IsItemHovered())
                                Theme.Tooltip(JobFilterSelection.CraftLabel(state.Text, row.CraftType, row.CraftName, compact: false));
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(row.RecipeLevel.ToString(state.Text.Culture));
                            ImGui.TableNextColumn();
                            var relation = recipesById[row.RecipeId];
                            ImGui.TextUnformatted(uses ? "×" + state.FormatCount(relation.Ingredients.Where(x => x.ItemId == itemId).Sum(x => x.Quantity)) : "×" + relation.Yield);
                            ImGui.TableNextColumn();
                            if (ImGui.SmallButton(state.Text.T("detail.recipeMaterials")))
                            {
                                if (treeRecipe == row.RecipeId)
                                {
                                    tree = null;
                                    treeRecipe = 0;
                                }
                                else
                                {
                                    treeRecipe = row.RecipeId;
                                    tree = RecipeTreeModel.Build(relation, id => index.Sources(id));
                                }
                            }
                        }
                        finally
                        {
                            ImGui.PopID();
                        }
                    }
            }
            finally
            {
                try
                {
                    clipper.End();
                }
                finally
                {
                    clipper.Destroy();
                }
            }
        }
        finally
        {
            ImGui.EndTable();
        }
        // 本帧刚点开长列表中的配方时，下一帧再分配树区域，避免父窗临时溢出。
        if (tree is null || (!reservedTreeSpace && ImGui.GetContentRegionAvail().Y < ImGui.GetTextLineHeight()))
            return;
        var visible = RelatedRecipeLayout.BeginTree(treeRecipe);
        try
        {
            if (visible)
                RecipeTreeRenderer.Draw("related.selected.tree", tree, true, true, id => state.Game.FindItem(id)?.Name ?? "#" + id,
                    n => state.FormatCount(n), (key, args) => state.Text.T(key, args), (_, _) => { });
        }
        finally
        {
            ImGui.EndChild();
        }
    }

    public void Dispose()
    {
        IsOpen = false;
        Release();
    }
}
