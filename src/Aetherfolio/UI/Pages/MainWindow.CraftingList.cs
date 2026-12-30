using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private string newCraftingListName = "";
    private string? newCraftingListError;
    private Guid renamingCraftingListId;
    private long renamingCraftingListScope;
    private string renamingCraftingListName = "";
    private string? renamingCraftingListError;
    private bool renameCraftingListPopup;
    private bool focusCraftingListName;
    private Guid deletingCraftingListId;
    private long deletingCraftingListScope;
    private bool deleteCraftingListPopup;
    private string? deleteCraftingListError;
    private DirectMaterialAnalysis? craftingMaterials;
    private long observedCraftingMaterialsRevision = -1;
    private int observedCraftingMaterialsCatalogRevision = -1;
    private readonly LocalTableState craftingTable;
    private readonly LocalTableState craftingMaterialsTable;
    private readonly LocalTableProjection<CraftingListEntry> craftingListProjection = new();
    private readonly LocalTableProjection<DirectMaterialRequirement> craftingMaterialsProjection = new();
    private readonly Dictionary<(Guid ListId, uint RecipeId), IntegerInputDraft> craftingQuantityDrafts = [];
    private Guid? observedCraftingQuantityListId;

    private void ResetCraftingListEditor()
    {
        renamingCraftingListId = deletingCraftingListId = Guid.Empty;
        renamingCraftingListScope = 0;
        renamingCraftingListError = deleteCraftingListError = newCraftingListError = null;
        renamingCraftingListName = newCraftingListName = "";
        focusCraftingListName = renameCraftingListPopup = deleteCraftingListPopup = _newCraftingListPopup = false;
    }

    private void ReleaseCraftingListCaches()
    {
        state.ReleaseSupply();
        supplyDraft.Clear();
        craftingListProjection.Release();
        craftingQuantityDrafts.Clear();
        observedCraftingQuantityListId = null;
        ReleaseCraftingMaterials();
    }

    private void ReleaseCraftingMaterials()
    {
        craftingMaterialsProjection.Release();
        craftingMaterials = null;
        observedCraftingMaterialsRevision = -1;
        observedCraftingMaterialsCatalogRevision = -1;
    }

    private void DrawCraftingList()
    {
        state.EnsureRecipeCatalog();
        DrawCraftingListSelector("craftingList.page");
        ActionFlow.Next("(?)");
        Theme.HelpMarker(T("craftingList.hint"));
        var activeList = state.ActiveCraftingList;
        if (activeList is null)
        {
            craftingQuantityDrafts.Clear();
            observedCraftingQuantityListId = null;
            Theme.Wrapped(T("craftingList.noActive"), color: Theme.Warning);
            return;
        }
        if (observedCraftingQuantityListId != activeList.Id)
        {
            craftingQuantityDrafts.Clear();
            observedCraftingQuantityListId = activeList.Id;
        }
        var writeBlock = !state.CanSave ? "settings.readOnly"
            : state.PolicyDirty ? "browse.unsaved" : null;
        ActionFlow.Next(T("craftingList.copyArtisan"));
        // 剪贴板导出只读取已保存的配方ID和次数，不依赖个人数据写入权限或目录。
        ImGui.BeginDisabled(activeList.Entries.Count == 0);
        try
        {
            if (Button("craftingList.copyArtisan", "craftingList.copyArtisan", true))
            {
                var json = ArtisanImportSerializer.Serialize(DisplayCraftingListName(activeList), activeList.Entries);
                if (json.Length > 0)
                {
                    ImGui.SetClipboardText(json);
                    state.NoticeKey = "craftingList.copiedArtisan";
                }
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T(activeList.Entries.Count == 0
                ? "craftingList.empty" : "craftingList.artisanHint"));
        ActionFlow.Next(T("craftingList.clear"));
        ImGui.BeginDisabled(activeList.Entries.Count == 0 || !state.CanSave || state.PolicyDirty);
        try
        {
            if (Button("craftingList.clear", "craftingList.clear"))
                state.ClearActiveCraftingList();
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T(writeBlock ?? "craftingList.clearHint"));
        ActionFlow.Next(T("craftingList.copyMaterials"));
        var materialsBlock = activeList.Entries.Count == 0 ? "craftingList.empty"
            : state.Game.Recipes.Count == 0 ? "craftingList.catalogUnavailable" : null;
        ImGui.BeginDisabled(materialsBlock is not null);
        try
        {
            if (Button("craftingList.copyMaterials", "craftingList.copyMaterials"))
            {
                var analysis = EnsureCraftingMaterials(entries: activeList.Entries);
                if (analysis.Requirements.Count > 0 || !analysis.IsComplete)
                {
                    ImGui.SetClipboardText(CreateDirectMaterialExport(analysis));
                    state.NoticeKey = "craftingList.copiedMaterials";
                }
                else
                    state.NoticeKey = "craftingList.materialsEmpty";
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T(materialsBlock ?? "craftingList.materialHint"));
        if (state.SelectedCraftingRecipes.Count > 0)
        {
            ActionFlow.Next(T("craftingList.addSelected"));
            ImGui.BeginDisabled(writeBlock is not null);
            try
            {
                if (Button("craftingList.addSelected", "craftingList.addSelected"))
                {
                    if (state.AddCraftingRecipes(state.SelectedCraftingRecipes))
                        state.ClearCraftingRecipeSelection();
                }
            }
            finally
            {
                ImGui.EndDisabled();
            }
            if (writeBlock is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                Theme.Tooltip(T(writeBlock));
            var selectedLabel = T("craftingList.selected", new
            {
                count = state.SelectedCraftingRecipes.Count
            });
            ActionFlow.Next(selectedLabel, Theme.Space(18));
            Theme.Pill(selectedLabel, Theme.Accent);
        }
        var entries = activeList.Entries;
        if (state.Game.Recipes.Count == 0)
        {
            Theme.Wrapped(T(state.RecipeCatalogFailed ? "goals.catalogFailed" : "common.loading"), true);
            if (entries.Count > 0)
                Theme.Wrapped(T("craftingList.catalogUnavailable"), color: Theme.Warning);
        }
        if (entries.Count == 0)
        {
            ReleaseCraftingListCaches();
            Theme.Wrapped(T("craftingList.empty"), true);
            return;
        }
        DrawSupplyPreview(activeList);
        if (ImGui.CollapsingHeader(Label("craftingList.materials", "craftingList.materials")))
            DrawDirectMaterialsPanel();
        else
            ReleaseCraftingMaterials();
        var availableWidth = ImGui.GetContentRegionAvail().X;
        if (!ImGui.BeginTable("craftingList.rows", ItemListTable.Crafting.Count, ItemListTable.Flags,
            new(0, Math.Max(1, ImGui.GetContentRegionAvail().Y))))
            return;
        try
        {
            ItemListTable.SetupColumns(ItemListTable.Crafting, key => T(key), availableWidth);
            ItemListTable.DrawHeaders(ItemListTable.Crafting, craftingTable);
            var displayEntries = ApplyCraftingListTable(entries);
            if (displayEntries.Count == 0)
                LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
            HashSet<uint>? removed = null;
            List<CraftingListEntry>? next = null;
            var rowLayout = new TableRowLayout(Theme.Space(20));
            foreach (var entry in displayEntries)
            {
                var recipe = state.Game.FindRecipe(entry.RecipeId);
                ImGui.PushID((int)entry.RecipeId);
                try
                {
                    ImGui.TableNextRow(ImGuiTableRowFlags.None, rowLayout.Height);
                    ImGui.TableNextColumn();
                    if (recipe is null)
                    {
                        rowLayout.AlignText();
                        ImGui.TextDisabled(T("craftingList.unknownRecipe", new
                        {
                            id = entry.RecipeId.ToString(state.Text.Culture)
                        }));
                    }
                    else
                    {
                        DrawTableItemIcon(recipe.Output.IconId, rowLayout);
                        ImGui.TextUnformatted(recipe.Output.Name);
                        ItemNameInteraction.Draw(state, recipe.Output.Name, recipe.Output.Id);
                        if (ImGui.IsItemHovered())
                            ItemTooltip.Show(state, textures, recipe.Output, recipe.Output.Name);
                        DrawItemContextMenu(recipe.Output, new(recipe.Output.Id), includeInspect: true, recipeId: recipe.Id);
                    }
                    ImGui.TableNextColumn();
                    rowLayout.AlignText();
                    ImGui.TextUnformatted(recipe is null ? T("common.unknown")
                        : JobFilterSelection.CraftLabel(state.Text, recipe.CraftType, recipe.CraftName));
                    if (recipe is not null && ImGui.IsItemHovered())
                        Theme.Tooltip(JobFilterSelection.CraftLabel(state.Text, recipe.CraftType, recipe.CraftName, compact: false));
                    ImGui.TableNextColumn();
                    rowLayout.AlignText();
                    ImGui.TextUnformatted(recipe is null
                        ? T("common.unknown")
                        : RecipeNotebookLabel.Display(state.Text, recipe.NotebookCategory, recipe.NotebookName));
                    ImGui.TableNextColumn();
                    rowLayout.AlignText();
                    DrawAlignedNumber(recipe is null
                        ? T("common.unknown")
                        : recipe.Level.ToString(state.Text.Culture));
                    ImGui.TableNextColumn();
                    var crafts = entry.Crafts;
                    var quantityDraftKey = (activeList.Id, entry.RecipeId);
                    if (!craftingQuantityDrafts.TryGetValue(quantityDraftKey, out var quantityDraft))
                        quantityDraft = new();
                    var craftsChanged = false;
                    ImGui.BeginDisabled(writeBlock is not null);
                    try
                    {
                        if (writeBlock is null)
                            craftsChanged = NumberInput.DrawIntOnSubmit("###crafts", quantityDraft, ref crafts,
                                1, UserInputLimits.MaximumCrafts);
                        else
                        {
                            quantityDraft.Reset(entry.Crafts);
                            NumberInput.DrawInt("###crafts", ref crafts, 1, UserInputLimits.MaximumCrafts);
                        }
                    }
                    finally
                    {
                        ImGui.EndDisabled();
                    }
                    if (writeBlock is null && quantityDraft.IsDirty)
                        craftingQuantityDrafts[quantityDraftKey] = quantityDraft;
                    else
                        craftingQuantityDrafts.Remove(quantityDraftKey);
                    if (writeBlock is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        Theme.Tooltip(T(writeBlock));
                    ImGui.TableNextColumn();
                    ImGui.BeginDisabled(writeBlock is not null);
                    try
                    {
                        if (Button("common.remove", "craftingList.remove"))
                            (removed ??= []).Add(entry.RecipeId);
                    }
                    finally
                    {
                        ImGui.EndDisabled();
                    }
                    if (writeBlock is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                        Theme.Tooltip(T(writeBlock));
                    if (craftsChanged)
                    {
                        next ??= entries.ToList();
                        var index = next.FindIndex(x => x.RecipeId == entry.RecipeId);
                        if (index >= 0)
                            next[index] = entry with
                            {
                                Crafts = crafts
                            };
                    }
                }
                finally
                {
                    ImGui.PopID();
                }
            }
            if (removed is not null)
            {
                next ??= entries.ToList();
                next.RemoveAll(x => removed.Contains(x.RecipeId));
                foreach (var recipeId in removed)
                    craftingQuantityDrafts.Remove((activeList.Id, recipeId));
            }
            if (next is not null)
                state.SaveCraftingListEntries(activeList.Id, next);
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private IReadOnlyList<CraftingListEntry> ApplyCraftingListTable(IReadOnlyList<CraftingListEntry> rows)
        => craftingListProjection.Get(rows, craftingTable, CraftingListTableColumns,
            factsVersion: state.Game.RecipeCatalogRevision, context: state.Text.Locale);

    private string CraftingListJob(CraftingListEntry entry, bool filter = false)
        => state.Game.FindRecipe(entry.RecipeId) is not { } recipe ? ""
            : filter ? JobFilterSelection.CraftFilter(state.Text, recipe.CraftType, recipe.CraftName)
            : JobFilterSelection.CraftLabel(state.Text, recipe.CraftType, recipe.CraftName);

    private IReadOnlyList<LocalTableColumn<CraftingListEntry>> CraftingListTableColumns() =>
    [
        new("item", x => state.Game.FindRecipe(x.RecipeId)?.Output.Name ?? x.RecipeId.ToString(state.Text.Culture),
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(
                state.Game.FindRecipe(a.RecipeId)?.Output.Name ?? "", state.Game.FindRecipe(b.RecipeId)?.Output.Name ?? "")),
        new("job", x => CraftingListJob(x, filter: true),
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(CraftingListJob(a), CraftingListJob(b))),
        new("notebook", x =>
            {
                var recipe = state.Game.FindRecipe(x.RecipeId);
                return recipe is null ? T("common.unknown")
                    : RecipeNotebookLabel.Display(state.Text, recipe.NotebookCategory, recipe.NotebookName);
            },
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(
                RecipeNotebookLabel.Display(state.Text,
                    state.Game.FindRecipe(a.RecipeId)?.NotebookCategory ?? RecipeNotebookCategory.Unknown,
                    state.Game.FindRecipe(a.RecipeId)?.NotebookName ?? ""),
                RecipeNotebookLabel.Display(state.Text,
                    state.Game.FindRecipe(b.RecipeId)?.NotebookCategory ?? RecipeNotebookCategory.Unknown,
                    state.Game.FindRecipe(b.RecipeId)?.NotebookName ?? ""))),
        new("level", x => state.Game.FindRecipe(x.RecipeId)?.Level.ToString(state.Text.Culture) ?? "",
            (a, b) => (state.Game.FindRecipe(a.RecipeId)?.Level ?? int.MaxValue)
                .CompareTo(state.Game.FindRecipe(b.RecipeId)?.Level ?? int.MaxValue)),
        new("crafts", x => x.Crafts.ToString(state.Text.Culture), (a, b) => a.Crafts.CompareTo(b.Crafts))
    ];

    private DirectMaterialAnalysis EnsureCraftingMaterials(IReadOnlyList<CraftingListEntry> entries)
    {
        if (craftingMaterials is not null
            && observedCraftingMaterialsRevision == state.CraftingListRevision
            && observedCraftingMaterialsCatalogRevision == state.Game.RecipeCatalogRevision)
            return craftingMaterials;
        craftingMaterials = CraftingMaterialAnalyzer.Analyze(entries, state.Game.Recipes.Select(x => x.Definition));
        observedCraftingMaterialsRevision = state.CraftingListRevision;
        observedCraftingMaterialsCatalogRevision = state.Game.RecipeCatalogRevision;
        return craftingMaterials;
    }

    private string DisplayCraftingListName(CraftingListDefinition list)
        => string.IsNullOrWhiteSpace(list.Name) ? T("craftingList.defaultName") : list.Name;

    private void DrawCraftingListSelector(string id)
    {
        var active = state.ActiveCraftingList;
        var popupLabel = Label("craftingList.newTitle", "craftingList.new.popup");
        var writeBlock = !state.CanSave ? "settings.readOnly"
            : state.PolicyDirty ? "browse.unsaved" : null;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(T("craftingList.active"));
        ImGui.SameLine();
        var preview = active is null ? T("craftingList.none") : DisplayCraftingListName(active);
        ImGui.BeginDisabled(writeBlock is not null);
        try
        {
            if (TextChoice.BeginCombo(id + ".selector", preview))
            {
                foreach (var list in state.CraftingLists)
                {
                    var selected = list.Id == state.ActiveCraftingListId;
                    if (TextChoice.Draw(list.Id.ToString("N"), DisplayCraftingListName(list), selected)
                        && !selected)
                        state.SetActiveCraftingList(list.Id);
                    if (selected)
                        ImGui.SetItemDefaultFocus();
                }
                ImGui.EndCombo();
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (writeBlock is not null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T(writeBlock));
        active = state.ActiveCraftingList;
        ActionFlow.Next(T("craftingList.rename"));
        ImGui.BeginDisabled(active is null || writeBlock is not null);
        try
        {
            if (Button("craftingList.rename", id + ".rename"))
            {
                renamingCraftingListId = active!.Id;
                renamingCraftingListScope = state.PersonalScopeRevision;
                renamingCraftingListName = active.Name;
                renamingCraftingListError = null;
                focusCraftingListName = true;
                renameCraftingListPopup = true;
                ImGui.OpenPopup(Label("craftingList.renameTitle", "craftingList.rename.popup"));
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled) && writeBlock is not null)
            Theme.Tooltip(T(writeBlock));
        ActionFlow.Next(T("craftingList.new"));
        if (Button("craftingList.new", id + ".new"))
        {
            newCraftingListName = "";
            newCraftingListError = null;
            _newCraftingListPopup = true;
            ImGui.OpenPopup(popupLabel);
        }
        ActionFlow.Next(T("craftingList.delete"));
        ImGui.BeginDisabled(active is null || !state.CanSave || state.PolicyDirty);
        try
        {
            if (Button("craftingList.delete", id + ".delete"))
            {
                deletingCraftingListId = active!.Id;
                deletingCraftingListScope = state.PersonalScopeRevision;
                deleteCraftingListError = null;
                deleteCraftingListPopup = true;
                ImGui.OpenPopup(Label("craftingList.deleteTitle", id + ".delete.popup"));
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            Theme.Tooltip(T(!state.CanSave ? "settings.readOnly"
                : state.PolicyDirty ? "browse.unsaved" : "craftingList.deleteHint"));
        DrawRenameCraftingListDialog();
        DrawDeleteCraftingListDialog(id);
        if (ImGui.BeginPopupModal(popupLabel, ref _newCraftingListPopup, ImGuiWindowFlags.AlwaysAutoResize))
        {
            ImGui.TextUnformatted(T("craftingList.newHint"));
            ImGui.SetNextItemWidth(Theme.Space(320));
            if (TextInput.WithHint("###" + id + ".new.name", T("craftingList.nameHint"), ref newCraftingListName, UserInputLimits.CraftingListName))
                newCraftingListError = null;
            if (newCraftingListError is { } error)
                Theme.Wrapped(T(error), color: Theme.Error);
            else if (!state.CanSave)
                Theme.Wrapped(T("settings.readOnly"), color: Theme.Warning);
            else if (state.PolicyDirty)
                Theme.Wrapped(T("browse.unsaved"), color: Theme.Warning);
            ImGui.BeginDisabled(string.IsNullOrWhiteSpace(newCraftingListName) || !state.CanSave || state.PolicyDirty);
            try
            {
                if (Button("craftingList.create", id + ".new.confirm"))
                {
                    if (state.CreateCraftingList(newCraftingListName, out _))
                    {
                        _newCraftingListPopup = false;
                        newCraftingListName = "";
                        newCraftingListError = null;
                        ImGui.CloseCurrentPopup();
                    }
                    else
                        newCraftingListError = state.NoticeKey ?? "common.failed";
                }
            }
            finally
            {
                ImGui.EndDisabled();
            }
            ImGui.SameLine();
            if (Button("common.cancel", id + ".new.cancel"))
            {
                _newCraftingListPopup = false;
                ImGui.CloseCurrentPopup();
            }
            ImGui.EndPopup();
        }
    }

    private bool _newCraftingListPopup;

    private void DrawRenameCraftingListDialog()
    {
        var label = Label("craftingList.renameTitle", "craftingList.rename.popup");
        if (!ImGui.BeginPopupModal(label, ref renameCraftingListPopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        try
        {
            var target = state.PersonalScopeRevision == renamingCraftingListScope
                ? state.CraftingLists.FirstOrDefault(x => x.Id == renamingCraftingListId)
                : null;
            if (target is null)
            {
                CloseRenameCraftingListDialog();
                ImGui.CloseCurrentPopup();
                return;
            }
            Theme.Wrapped(T("craftingList.renameHint"), true);
            ImGui.SetNextItemWidth(Math.Max(1, Math.Min(Theme.Space(360), ImGui.GetContentRegionAvail().X)));
            if (focusCraftingListName)
            {
                ImGui.SetKeyboardFocusHere();
                focusCraftingListName = false;
            }
            var before = renamingCraftingListName;
            var submit = TextInput.WithHint("###craftingList.rename.name", T("craftingList.nameHint"),
                ref renamingCraftingListName, UserInputLimits.CraftingListName,
                ImGuiInputTextFlags.EnterReturnsTrue);
            if (before != renamingCraftingListName)
                renamingCraftingListError = null;
            if (renamingCraftingListError is { } error)
                Theme.Wrapped(T(error), color: Theme.Error);
            else if (!state.CanSave || state.PolicyDirty)
                Theme.Wrapped(T(!state.CanSave ? "settings.readOnly" : "browse.unsaved"), color: Theme.Warning);

            var canSave = !string.IsNullOrWhiteSpace(renamingCraftingListName)
                && !string.Equals(renamingCraftingListName.Trim(), target.Name, StringComparison.Ordinal)
                && state.CanSave && !state.PolicyDirty;
            ImGui.BeginDisabled(!canSave);
            bool save;
            try
            {
                save = Button("craftingList.renameSave", "craftingList.rename.save");
            }
            finally
            {
                ImGui.EndDisabled();
            }
            if ((save || submit) && canSave)
            {
                if (state.RenameCraftingList(target.Id, renamingCraftingListName))
                {
                    CloseRenameCraftingListDialog();
                    ImGui.CloseCurrentPopup();
                    return;
                }
                renamingCraftingListError = state.NoticeKey ?? "common.failed";
            }

            ActionFlow.Next(T("common.cancel"));
            if (Button("common.cancel", "craftingList.rename.cancel") || ImGui.IsKeyPressed(ImGuiKey.Escape))
            {
                CloseRenameCraftingListDialog();
                ImGui.CloseCurrentPopup();
            }
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    private void CloseRenameCraftingListDialog()
    {
        renameCraftingListPopup = false;
        renamingCraftingListId = Guid.Empty;
        renamingCraftingListScope = 0;
        renamingCraftingListName = "";
        renamingCraftingListError = null;
        focusCraftingListName = false;
    }

    private void DrawDeleteCraftingListDialog(string id)
    {
        if (!ImGui.BeginPopupModal(Label("craftingList.deleteTitle", id + ".delete.popup"),
            ref deleteCraftingListPopup, ImGuiWindowFlags.AlwaysAutoResize))
            return;
        try
        {
            var target = state.PersonalScopeRevision == deletingCraftingListScope
                ? state.CraftingLists.FirstOrDefault(x => x.Id == deletingCraftingListId)
                : null;
            if (target is null)
            {
                deleteCraftingListPopup = false;
                ImGui.CloseCurrentPopup();
                return;
            }
            Theme.Wrapped(T("craftingList.deleteConfirm", new
            {
                name = DisplayCraftingListName(target),
                count = target.Entries.Count
            }), color: Theme.Warning);
            if (state.CraftingLists.Count == 1)
                Theme.Wrapped(T("craftingList.deleteLastHint"), true);
            if (deleteCraftingListError is { } error)
                Theme.Wrapped(T(error), color: Theme.Error);
            else if (!state.CanSave || state.PolicyDirty)
                Theme.Wrapped(T(!state.CanSave ? "settings.readOnly" : "browse.unsaved"), color: Theme.Warning);
            ImGui.BeginDisabled(!state.CanSave || state.PolicyDirty);
            try
            {
                if (Button("craftingList.delete", id + ".delete.confirm"))
                {
                    if (state.DeleteCraftingList(target.Id))
                    {
                        deleteCraftingListPopup = false;
                        ImGui.CloseCurrentPopup();
                    }
                    else
                        deleteCraftingListError = state.NoticeKey ?? "common.failed";
                }
            }
            finally
            {
                ImGui.EndDisabled();
            }
            ImGui.SameLine();
            if (Button("common.cancel", id + ".delete.cancel"))
            {
                deleteCraftingListPopup = false;
                ImGui.CloseCurrentPopup();
            }
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    private void DrawDirectMaterialsPanel()
    {
        ImGui.BeginDisabled(state.RetainerAutomationBusy);
        try
        {
            if (Button("retainer.withdraw.fromCraftingList", "retainer.withdraw.fromCraftingList"))
                PrepareCraftingListWithdrawal();
        }
        finally { ImGui.EndDisabled(); }
        if (state.Game.Recipes.Count == 0)
        {
            ReleaseCraftingMaterials();
            Theme.Wrapped(T("craftingList.catalogUnavailable"), color: Theme.Warning);
            return;
        }
        var analysis = EnsureCraftingMaterials(state.ActiveCraftingList?.Entries ?? []);
        Theme.Wrapped(T("craftingList.materialHint"), true);
        if (!analysis.IsComplete)
            Theme.Wrapped(T("craftingList.materialsUnknown", new
            {
                recipes = string.Join(", ", analysis.UnknownRecipeIds.Select(x => x.ToString(state.Text.Culture)))
            }), color: Theme.Warning);
        if (analysis.Requirements.Count == 0)
        {
            craftingMaterialsProjection.Release();
            if (analysis.IsComplete)
                Theme.Wrapped(T("craftingList.materialsEmpty"), true);
            return;
        }
        state.UseKnowledge();
        var height = Math.Clamp(ImGui.GetContentRegionAvail().Y * 0.34f, Theme.Space(90), Theme.Space(260));
        var materialColumns = CraftingMaterialsTableColumns();
        var availableWidth = ImGui.GetContentRegionAvail().X;
        if (!ImGui.BeginTable("craftingList.materials.table", ItemListTable.Materials.Count,
            ItemListTable.Flags, new(0, height)))
            return;
        try
        {
            ItemListTable.SetupColumns(ItemListTable.Materials, key => T(key), availableWidth);
            ItemListTable.DrawHeaders(ItemListTable.Materials, craftingMaterialsTable);
            var materialRows = craftingMaterialsProjection.Get(analysis.Requirements, craftingMaterialsTable,
                () => materialColumns,
                factsVersion: state.KnowledgeFailed ? 1 : 0,
                context: state.Text.Locale, factsSource: state.Knowledge);
            if (materialRows.Count == 0)
                LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
            foreach (var row in materialRows)
            {
                ImGui.PushID(row.Item.ToString());
                try
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    var fact = state.Game.FindItem(row.Item.ItemId);
                    var name = fact?.Name ?? row.Item.ToString();
                    if (fact is not null)
                    {
                        ImGui.TextUnformatted(name + (row.Item.IsHQ ? " HQ" : ""));
                        ItemNameInteraction.Draw(state, name, fact.Id);
                        if (ImGui.IsItemHovered())
                            ItemTooltip.Show(state, textures, fact, name, row.Item.IsHQ, required: row.RequiredQuantity);
                        DrawItemContextMenu(fact, row.Item, includeInspect: true);
                    }
                    else
                        ImGui.TextUnformatted(name + (row.Item.IsHQ ? " HQ" : ""));
                    ImGui.TableNextColumn();
                    DrawAlignedNumber(row.RequiredQuantity.ToString("N0", state.Text.Culture));
                    ImGui.TableNextColumn();
                    ImGui.TextWrapped(DescribeMaterialSources(row.Item));
                    if (CanOpenVendorSources(row.Item) && fact is not null)
                    {
                        if (Button("craftingList.viewSources", "view.sources"))
                            OpenVendorLocations(fact, row.Item);
                        if (ImGui.IsItemHovered())
                            Theme.Tooltip(T("craftingList.viewSourcesHint"));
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
            ImGui.EndTable();
        }
    }

    private IReadOnlyList<LocalTableColumn<DirectMaterialRequirement>> CraftingMaterialsTableColumns() =>
    [
        new("item",
            x => state.Game.FindItem(x.Item.ItemId)?.Name ?? x.Item.ToString(),
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(
                state.Game.FindItem(a.Item.ItemId)?.Name ?? "", state.Game.FindItem(b.Item.ItemId)?.Name ?? "")),
        new("quantity",
            x => x.RequiredQuantity.ToString(state.Text.Culture),
            (a, b) => a.RequiredQuantity.CompareTo(b.RequiredQuantity)),
        new("source",
            x => DescribeMaterialSources(x.Item),
            (a, b) => StringComparer.OrdinalIgnoreCase.Compare(DescribeMaterialSources(a.Item), DescribeMaterialSources(b.Item)))
    ];

    private bool CanOpenVendorSources(ItemKey item)
    {
        if (state.Knowledge is not { } knowledge)
            return false;
        var sources = MaterialSourceResolver.Resolve(item, knowledge);
        return sources.VendorOffers.Count > 0 || sources.OtherQualityVendorOffers.Count > 0;
    }

    private string CreateDirectMaterialExport(DirectMaterialAnalysis analysis)
    {
        var lines = new List<string>
        {
            T("craftingList.materialExportTitle"),
            T("craftingList.materialExportScope")
        };
        foreach (var row in analysis.Requirements)
        {
            var fact = state.Game.FindItem(row.Item.ItemId);
            var name = fact?.Name ?? row.Item.ToString();
            lines.Add($"{name}{(row.Item.IsHQ ? " HQ" : "")} [ItemId={row.Item.ItemId},HQ={row.Item.IsHQ}] · "
                + T("craftingList.materialExportQuantity", new
                {
                    quantity = row.RequiredQuantity.ToString("N0", state.Text.Culture)
                }));
        }
        if (!analysis.IsComplete)
            lines.Add(T("craftingList.materialsUnknown", new
            {
                recipes = string.Join(", ", analysis.UnknownRecipeIds.Select(x => x.ToString(state.Text.Culture)))
            }));
        return string.Join(Environment.NewLine, lines);
    }
}
