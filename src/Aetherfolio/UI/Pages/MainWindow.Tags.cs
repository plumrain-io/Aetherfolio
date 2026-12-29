using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private void NextManagementAction(string labelKey)
    {
        ActionFlow.Next(T(labelKey), labelKey == "tags.actions" ? ImGui.GetFrameHeight() : 0);
    }
    private string newTag = "";
    private string contextTagName = "";
    private Guid? editingTag;
    private string tagName = "";
    private Guid? deletingTag;
    private string newSavedFilterName = "";
    private bool saveFilterDialogOpen;
    private bool focusSavedFilterName;
    private string? saveFilterError;
    private ItemBrowseFilter? saveFilterSnapshot;
    private IReadOnlyList<string> saveFilterConditions = [];
    private PersonalData? saveFilterPersonal;
    private IReadOnlyList<SavedItemFilterDefinition> saveFilterMatches = [];
    private Guid? selectedSavedFilter;
    private ref Guid? activeSavedFilter => ref state.ItemPage.ActiveSavedFilter;
    private Guid? editingSavedFilter;
    private string savedFilterName = "";
    private Guid? deletingSavedFilter;
    private readonly LocalTableState tagTable;
    private readonly LocalTableState savedFilterTable;
    private readonly LocalTableProjection<TagDefinition> tagProjection = new();
    private readonly LocalTableProjection<SavedItemFilterDefinition> savedFilterProjection = new();
    private WeakReference<IReadOnlyList<TagDefinition>>? observedTagDefinitions;
    private IReadOnlyList<TagDefinition>? orderedTags;

    private void ReleaseManagementCaches(WorkspacePage? activePage = null)
    {
        if (activePage != WorkspacePage.Tags)
        {
            tagProjection.Release();
            observedTagDefinitions = null;
            orderedTags = null;
        }
        if (activePage != WorkspacePage.Filters)
        {
            savedFilterProjection.Release();
        }
        if (activePage != WorkspacePage.Settings)
        {
            integrationProjection.Release();
        }
    }

    private void DrawTagManager()
    {
        ImGui.TextUnformatted(T("tags.new"));
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Math.Max(1, Math.Min(Theme.Space(220), ImGui.GetContentRegionAvail().X)));
        ImGui.BeginDisabled(!state.CanEditPersonalData);
        try
        {
            TextInput.WithHint("###tags.new", T("tags.nameHint"), ref newTag, UserInputLimits.TagName);
            ActionFlow.Next(T("tags.create"));
            ImGui.BeginDisabled(!TagRegistry.IsValidName(newTag));
            try
            {
                if (Button("tags.create", "tags.create") && state.ChangeTags(data => TagRegistry.Create(data, newTag)))
                    newTag = "";
            }
            finally
            {
                ImGui.EndDisabled();
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }

        ActionFlow.Next("(?)");
        Theme.HelpMarker(T("tags.hint"));

        if (state.Personal.TagDefinitions.Count == 0)
        {
            ReleaseManagementCaches();
            Theme.Wrapped(T("tags.empty"), true);
            return;
        }
        if (deletingTag is { } pendingDelete
            && state.Personal.TagDefinitions.FirstOrDefault(x => x.Id == pendingDelete) is { } deleteTarget)
            Theme.Wrapped(T("tags.deleteHint", new
            {
                name = deleteTarget.Name
            }), color: Theme.Warning);
        var usage = state.TagUsages;
        var columns = TagTableColumns();
        if (!ImGui.BeginTable("settings.tags", columns.Count, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp
            | ImGuiTableFlags.Resizable | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate))
            return;
        try
        {
            foreach (var column in columns)
                ImGui.TableSetupColumn(column.Header, column.Flags, column.Width, column.UserId);
            tagTable.DrawHeaders(columns.ToDictionary(x => x.UserId, x => x.Key));
            LocalTableUi.DrawFilterRow(tagTable, columns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable)).ToArray());
            var tags = ApplyTagTable(state.Personal.TagDefinitions, columns, usage);
            if (tags.Count == 0)
                LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
            foreach (var tag in tags)
            {
                ImGui.PushID(tag.Id.ToString("N"));
                try
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (editingTag == tag.Id)
                    {
                        ImGui.SetNextItemWidth(-1);
                        TextInput.Draw("###tags.name", ref tagName, UserInputLimits.TagName);
                    }
                    else
                        ImGui.TextUnformatted(tag.Name);

                    ImGui.TableNextColumn();
                    var tagUsage = usage.GetValueOrDefault(tag.Id) ?? new TagUsage(0, 0, null);
                    ImGui.TextUnformatted(T("tags.usage", new
                    {
                        items = tagUsage.ReferencedItems,
                        filters = tagUsage.SavedFilters
                    }));
                    ImGui.TableNextColumn();
                    if (tagUsage.HeldItems is { } held)
                        ImGui.TextUnformatted(T("tags.held", new
                        {
                            count = held
                        }));
                    else
                        ImGui.TextDisabled(T("tags.heldUnknown"));

                    ImGui.TableNextColumn();
                    if (editingTag == tag.Id)
                    {
                        ImGui.BeginDisabled(!state.CanEditPersonalData || !TagRegistry.IsValidName(tagName));
                        try
                        {
                            if (Button("tags.apply", "tags.apply") && state.ChangeTags(data => TagRegistry.Rename(data, tag.Id, tagName)))
                                editingTag = null;
                        }
                        finally
                        {
                            ImGui.EndDisabled();
                        }
                        NextManagementAction("browse.cancel");
                        if (Button("browse.cancel", "tags.rename.cancel"))
                            editingTag = null;
                    }
                    else if (deletingTag == tag.Id)
                    {
                        ImGui.BeginDisabled(!state.CanSave || state.PolicyDirty);
                        try
                        {
                            if (Button("tags.confirmDelete", "tags.confirmDelete") && state.ChangeTags(data => TagRegistry.Delete(data, tag.Id)))
                                deletingTag = null;
                        }
                        finally
                        {
                            ImGui.EndDisabled();
                        }
                        NextManagementAction("browse.cancel");
                        if (Button("browse.cancel", "tags.delete.cancel"))
                            deletingTag = null;
                    }
                    else
                    {
                        if (Button("tags.openHeld", "tags.openHeld." + tag.Id.ToString("N")))
                            OpenTagFilter(tag.Id, includeMissing: false);
                        NextManagementAction("tags.openAll");
                        if (Button("tags.openAll", "tags.openAll." + tag.Id.ToString("N")))
                            OpenTagFilter(tag.Id, includeMissing: true);
                        NextManagementAction("tags.actions");
                        ImGui.BeginDisabled(!state.CanSave || state.PolicyDirty);
                        try
                        {
                            ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X, ImGui.CalcTextSize(T("tags.actions")).X + ImGui.GetFrameHeight() + ImGui.GetStyle().FramePadding.X * 2));
                            if (ImGui.BeginCombo("###tag.manage", T("tags.actions")))
                            {
                                try
                                {
                                    if (ImGui.Selectable(Label("tags.rename", "tag.rename")))
                                    {
                                        editingTag = tag.Id;
                                        tagName = tag.Name;
                                        deletingTag = null;
                                    }
                                    if (ImGui.Selectable(Label("tags.delete", "tag.delete")))
                                    {
                                        deletingTag = tag.Id;
                                        editingTag = null;
                                    }
                                }
                                finally
                                {
                                    ImGui.EndCombo();
                                }
                            }
                        }
                        finally
                        {
                            ImGui.EndDisabled();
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
            ImGui.EndTable();
        }
    }

    private IReadOnlyList<TagDefinition> ApplyTagTable(
        IReadOnlyList<TagDefinition> rows, IReadOnlyList<TagTableColumn> columns,
        IReadOnlyDictionary<Guid, TagUsage> usage)
    {
        if (orderedTags is null || observedTagDefinitions is null
            || !observedTagDefinitions.TryGetTarget(out var previous) || !ReferenceEquals(previous, rows))
        {
            orderedTags = rows.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            observedTagDefinitions = new(rows);
        }
        return tagProjection.Get(orderedTags, tagTable,
            () => columns.Select(x => new LocalTableColumn<TagDefinition>(x.Key, x.FilterValue, x.Comparer)).ToArray(),
            context: state.Text.Locale, factsSource: usage);
    }

    private IReadOnlyList<TagTableColumn> TagTableColumns() =>
    [
        new("name", 1, T("tags.itemColumn"), ImGuiTableColumnFlags.WidthStretch, 1.35f, true,
            x => x.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name)),
        new("usage", 2, T("tags.usageColumn"), ImGuiTableColumnFlags.WidthStretch, 0.9f, true,
            x => TagUsageText(x.Id), (a, b) => StringComparer.OrdinalIgnoreCase.Compare(TagUsageText(a.Id), TagUsageText(b.Id))),
        new("held", 3, T("tags.heldColumn"), ImGuiTableColumnFlags.WidthStretch, 0.75f, true,
            x => HeldTagText(x.Id), (a, b) => StringComparer.OrdinalIgnoreCase.Compare(HeldTagText(a.Id), HeldTagText(b.Id))),
        new("actions", 4, T("tags.actions"), ImGuiTableColumnFlags.WidthStretch | ImGuiTableColumnFlags.NoSort, 2.5f, false, _ => "", (_, _) => 0),
    ];

    private string TagUsageText(Guid id)
    {
        var usage = state.TagUsages.GetValueOrDefault(id) ?? new TagUsage(0, 0, null);
        return T("tags.usage", new
        {
            items = usage.ReferencedItems,
            filters = usage.SavedFilters
        });
    }

    private string HeldTagText(Guid id)
    {
        var held = state.TagUsages.GetValueOrDefault(id)?.HeldItems;
        return held?.ToString(state.Text.Culture) ?? T("tags.heldUnknown");
    }

    private sealed record TagTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Width,
        bool Filterable, Func<TagDefinition, string?> FilterValue, Comparison<TagDefinition> Comparer);

    private void DrawSavedItemFilters()
    {
        ImGui.Spacing();
        Theme.HelpMarker(T("filters.hint"));
        if (state.SavedFilters.Count == 0)
        {
            savedFilterProjection.Release();
            Theme.Wrapped(T("filters.empty"), true);
            return;
        }
        if (deletingSavedFilter is { } pendingDelete
            && state.SavedFilters.FirstOrDefault(x => x.Id == pendingDelete) is { } deleteTarget)
            Theme.Wrapped(T("filters.deletePrompt", new
            {
                name = deleteTarget.Name
            }), color: Theme.Warning);
        var columns = SavedFilterTableColumns();
        if (!ImGui.BeginTable("settings.savedFilters", columns.Count, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingStretchProp
            | ImGuiTableFlags.Resizable | ImGuiTableFlags.Sortable | ImGuiTableFlags.SortMulti | ImGuiTableFlags.SortTristate))
            return;
        try
        {
            foreach (var column in columns)
                ImGui.TableSetupColumn(column.Header, column.Flags, column.Width, column.UserId);
            savedFilterTable.DrawHeaders(columns.ToDictionary(x => x.UserId, x => x.Key));
            LocalTableUi.DrawFilterRow(savedFilterTable, columns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable)).ToArray());
            var filters = ApplySavedFilterTable(state.SavedFilters, columns);
            if (filters.Count == 0)
                LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
            foreach (var saved in filters)
            {
                ImGui.PushID(saved.Id.ToString("N"));
                try
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    if (editingSavedFilter == saved.Id)
                    {
                        ImGui.SetNextItemWidth(-1);
                        TextInput.Draw("###filter.name", ref savedFilterName, UserInputLimits.SavedFilterName);
                    }
                    else
                        ImGui.TextUnformatted(saved.Name);
                    ImGui.TableNextColumn();
                    Theme.Wrapped(DescribeFilter(saved.Filter), true);
                    ImGui.TableNextColumn();
                    if (deletingSavedFilter == saved.Id)
                    {
                        ImGui.BeginDisabled(!state.CanSave || state.PolicyDirty);
                        try
                        {
                            if (Button("filters.confirmDelete", "filter.delete.confirm") && state.DeleteSavedFilter(saved.Id))
                            {
                                if (selectedSavedFilter == saved.Id)
                                    selectedSavedFilter = null;
                                if (activeSavedFilter == saved.Id)
                                    activeSavedFilter = null;
                                deletingSavedFilter = null;
                            }
                        }
                        finally
                        {
                            ImGui.EndDisabled();
                        }
                        NextManagementAction("browse.cancel");
                        if (Button("browse.cancel", "filter.delete.cancel"))
                            deletingSavedFilter = null;
                    }
                    else if (editingSavedFilter == saved.Id)
                    {
                        ImGui.BeginDisabled(!state.CanSave || state.PolicyDirty);
                        try
                        {
                            if (Button("filters.rename", "filter.rename.save") && state.RenameSavedFilter(saved.Id, savedFilterName))
                                editingSavedFilter = null;
                        }
                        finally
                        {
                            ImGui.EndDisabled();
                        }
                        NextManagementAction("browse.cancel");
                        if (Button("browse.cancel", "filter.rename.cancel"))
                            editingSavedFilter = null;
                    }
                    else
                    {
                        ImGui.BeginDisabled(state.PolicyDirty);
                        try
                        {
                            if (Button("filters.apply", "filter.apply." + saved.Id.ToString("N")))
                                ApplySavedFilter(saved.Id);
                        }
                        finally
                        {
                            ImGui.EndDisabled();
                        }
                        NextManagementAction("filters.rename");
                        ImGui.BeginDisabled(!state.CanSave || state.PolicyDirty);
                        try
                        {
                            if (Button("filters.rename", "filter.rename." + saved.Id.ToString("N")))
                            {
                                editingSavedFilter = saved.Id;
                                savedFilterName = saved.Name;
                                deletingSavedFilter = null;
                            }
                            NextManagementAction("filters.delete");
                            if (Button("filters.delete", "filter.delete." + saved.Id.ToString("N")))
                            {
                                deletingSavedFilter = saved.Id;
                                editingSavedFilter = null;
                            }
                        }
                        finally
                        {
                            ImGui.EndDisabled();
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
            ImGui.EndTable();
        }
    }

    private IReadOnlyList<SavedFilterTableColumn> SavedFilterTableColumns() =>
    [
        new("name", 1, T("filters.nameColumn"), ImGuiTableColumnFlags.WidthStretch, 1.1f, true,
            x => x.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name)),
        new("condition", 2, T("filters.conditionColumn"), ImGuiTableColumnFlags.WidthStretch, 2.6f, true,
            x => DescribeFilter(x.Filter), (a, b) => StringComparer.OrdinalIgnoreCase.Compare(DescribeFilter(a.Filter), DescribeFilter(b.Filter))),
        new("actions", 3, T("filters.actionColumn"), ImGuiTableColumnFlags.WidthStretch | ImGuiTableColumnFlags.NoSort, 2.2f, false, _ => "", (_, _) => 0),
    ];

    private IReadOnlyList<SavedItemFilterDefinition> ApplySavedFilterTable(
        IReadOnlyList<SavedItemFilterDefinition> rows, IReadOnlyList<SavedFilterTableColumn> columns)
        => savedFilterProjection.Get(rows, savedFilterTable,
            () => columns.Select(x => new LocalTableColumn<SavedItemFilterDefinition>(x.Key, x.FilterValue, x.Comparer)).ToArray(),
            context: state.Text.Locale);

    private sealed record SavedFilterTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Width,
        bool Filterable, Func<SavedItemFilterDefinition, string?> FilterValue,
        Comparison<SavedItemFilterDefinition> Comparer);

    private string DescribeFilter(ItemBrowseFilter filter)
        => string.Join(" · ", new[] { DescribeFilterScope(filter) }.Concat(DescribeFilterConditions(filter)));

    private string DescribeFilterScope(ItemBrowseFilter filter)
    {
        var scopeKey = filter.Scope switch
        {
            ItemBrowseScope.Inventory => "browse.scope.inventory",
            ItemBrowseScope.Catalog => "browse.scope.catalog",
            _ => "browse.scope.personal"
        };
        return T("filters.scopeCondition", new
        {
            scope = T(scopeKey)
        });
    }

    private IReadOnlyList<string> DescribeFilterConditions(ItemBrowseFilter filter)
    {
        var parts = new List<string>();
        if (filter.Text.Length > 0)
            parts.Add(T("filters.query", new
            {
                text = filter.Text
            }));
        if (!filter.UseRegex)
            parts.Add(T("filters.expressionCondition"));
        if (filter.Options?.IncludeDescription == true)
            parts.Add(T("search.includeDescription"));
        if (filter.Tag.Length > 0)
            parts.Add(T("filters.tagCondition", new
            {
                tag = filter.Tag
            }));
        if (filter.Quality != ItemQualityFilter.Any)
            parts.Add(T("browse.quality") + ": " + T(filter.Quality == ItemQualityFilter.Hq ? "browse.hq" : "browse.nq"));
        if (filter.Category.Length > 0)
            parts.Add(T("category.type") + ": " + filter.Category);
        if (filter.CategoryGroup is { } group)
        {
            var groupKey = group switch
            {
                1 => "weapons",
                2 => "tools",
                3 => "armor",
                4 => "accessories",
                5 => "consumables",
                6 => "materials",
                7 => "other",
                _ => ""
            };
            parts.Add(T("category.group") + ": " + (groupKey.Length > 0 ? T("category.group." + groupKey) : group.ToString(state.Text.Culture)));
        }
        if (filter.Policy != ItemPolicyFilter.Any)
            parts.Add(T("browse.policy") + ": " + T("browse." + filter.Policy.ToString().ToLowerInvariant()));
        var defaultSource = filter.Scope == ItemBrowseScope.Catalog ? InventorySourceFilter.All : InventorySourceFilter.Current;
        if (filter.Source != defaultSource)
            parts.Add(T("storage.source") + ": " + T(InventorySourceChoices.Key(filter.Source)));
        if (filter.Container is { } container)
            parts.Add(T("storage.container") + ": " + container.ToString(state.Text.Culture));
        if (filter.MinQuantity is { } min)
            parts.Add(T("storage.minimum") + ": " + min.ToString(state.Text.Culture));
        if (filter.MaxQuantity is { } max)
            parts.Add(T("storage.maximum") + ": " + max.ToString(state.Text.Culture));
        if (filter.Status is { } status)
            parts.Add(T("storage.status") + ": " + T("ui.inventoryQuality." + status.ToString().ToLowerInvariant()));
        if (filter.ReverseSort)
            parts.Add(T("storage.reverse"));
        if (filter.Sort != ItemBrowseSort.Id)
            parts.Add(T("browse.sort") + ": " + T("browse.sort." + filter.Sort.ToString().ToLowerInvariant()));
        if (filter.Options is { } options)
        {
            if (options.Cabinet != CabinetFilter.All && Enum.IsDefined(options.Cabinet))
                parts.Add(T(CabinetFilterKeys[(int)options.Cabinet]));
            if (options.MinLevel is { } minLevel)
                parts.Add(T("search.minLevel") + ": " + minLevel.ToString(state.Text.Culture));
            if (options.MaxLevel is { } maxLevel)
                parts.Add(T("search.maxLevel") + ": " + maxLevel.ToString(state.Text.Culture));
            if (options.MinItemLevel is { } minIlvl)
                parts.Add(T("search.minIlvl") + ": " + minIlvl.ToString(state.Text.Culture));
            if (options.MaxItemLevel is { } maxIlvl)
                parts.Add(T("search.maxIlvl") + ": " + maxIlvl.ToString(state.Text.Culture));
            AddBoolCondition(parts, "search.tradable", options.Tradable);
            AddBoolCondition(parts, "search.craftable", options.Craftable);
            AddBoolCondition(parts, "search.dyeable", options.Dyeable);
            AddBoolCondition(parts, "search.desynth", options.Desynthesizable);
            AddBoolCondition(parts, "search.equippable", options.Equippable);
            if (options.MinMateriaSlots is { } minMateria)
                parts.Add(T("search.minMateria") + ": " + minMateria.ToString(state.Text.Culture));
            if (options.MaxMateriaSlots is { } maxMateria)
                parts.Add(T("search.maxMateria") + ": " + maxMateria.ToString(state.Text.Culture));
            AddBoolCondition(parts, "search.advancedMelding", options.AdvancedMelding);
        }
        return parts;
    }

    private void AddBoolCondition(List<string> parts, string key, bool? value)
    {
        if (value.HasValue)
            parts.Add(T(key) + ": " + T(value.Value ? "common.yes" : "common.no"));
    }

    private void OpenTagFilter(Guid id, bool includeMissing)
    {
        if (!state.ApplyTagFilter(id, includeMissing))
            return;
        selectedSavedFilter = activeSavedFilter = null;
        showSlotView = !includeMissing;
    }

    private void ApplySavedFilter(Guid id)
    {
        if (!state.ApplySavedFilter(id))
            return;
        selectedSavedFilter = activeSavedFilter = id;
    }

    private void DrawSavedItemFilterControls()
    {
        var filters = state.SavedFilters;
        ImGui.Spacing();
        if (filters.Count > 0)
        {
            var selected = filters.FirstOrDefault(x => x.Id == activeSavedFilter);
            ImGui.SetNextItemWidth(Math.Min(Theme.Space(280), ImGui.GetContentRegionAvail().X));
            Guid? apply = null;
            if (TextChoice.BeginCombo("items.savedFilter", selected?.Name ?? T("filters.choose")))
            {
                try
                {
                    foreach (var filter in filters)
                    {
                        ImGui.PushID(filter.Id.ToString("N"));
                        try
                        {
                            if (TextChoice.Draw("filter.option", filter.Name, filter.Id == activeSavedFilter))
                                apply = filter.Id;
                        }
                        finally
                        {
                            ImGui.PopID();
                        }
                    }
                }
                finally
                {
                    ImGui.EndCombo();
                }
            }
            if (apply is { } id)
                ApplySavedFilter(id);
            ActionFlow.Next(T("filters.saveCurrent"));
        }
        ImGui.BeginDisabled(!state.CanEditPersonalData || state.ItemBrowseFailed || state.ItemQueryError is not null);
        try
        {
            if (Button("filters.saveCurrent", "items.savedFilter.create"))
            {
                ResetSaveFilterDialog();
                saveFilterSnapshot = ItemBrowseFilter.FromQuery(state.CurrentItemQuery());
                saveFilterConditions = DescribeFilterConditions(saveFilterSnapshot);
                saveFilterError = null;
                saveFilterDialogOpen = true;
                focusSavedFilterName = true;
                ImGui.OpenPopup(Label("filters.saveCurrent", "items.savedFilter.dialog"));
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ActionFlow.Next(T("filters.manage"));
        if (Button("filters.manage", "items.savedFilter.manage"))
            Navigate(WorkspacePage.Filters);
    }

    private void DrawSaveItemFilterDialog()
    {
        // 预览、等价检查和保存始终针对同一份条件；换角/关窗释放快照及派生文本。
        var open = saveFilterDialogOpen;
        var viewport = ImGui.GetMainViewport().WorkSize;
        ImGui.SetNextWindowSize(new(Math.Min(Theme.Space(510), Math.Max(1, viewport.X - Theme.Space(24))), 0), ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(new(1, 1), new(Math.Max(1, viewport.X - Theme.Space(16)), Math.Max(1, viewport.Y - Theme.Space(16))));
        if (!ImGui.BeginPopupModal(Label("filters.saveCurrent", "items.savedFilter.dialog"), ref open,
                ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings))
        {
            if (!open)
                ResetSaveFilterDialog();
            return;
        }
        try
        {
            if (!saveFilterDialogOpen || saveFilterSnapshot is not { } snapshot)
            {
                ImGui.CloseCurrentPopup();
                return;
            }
            if (!ReferenceEquals(saveFilterPersonal, state.Personal))
            {
                saveFilterPersonal = state.Personal;
                saveFilterMatches = state.SavedFilters.Where(x => SavedItemFilterRegistry.Equivalent(x.Filter, snapshot)).ToArray();
            }
            ImGui.TextUnformatted(DescribeFilterScope(snapshot));
            ImGui.TextColored(Theme.Accent, T("filters.preview"));
            var conditions = saveFilterConditions.Count > 0 ? saveFilterConditions : new[] { T("filters.noConditions") };
            DrawFilterDialogLines("items.savedFilter.preview", conditions, Math.Min(Theme.Space(225), viewport.Y * 0.28f));
            if (saveFilterMatches.Count > 0)
            {
                ImGui.Separator();
                Theme.Wrapped(T("filters.equivalentFound"), color: Theme.Warning);
                Guid? reuse = null;
                Child("items.savedFilter.matches", new(0, Math.Min(ImGui.GetFrameHeightWithSpacing() * saveFilterMatches.Count
                    + ImGui.GetStyle().WindowPadding.Y * 2, Math.Min(Theme.Space(115), viewport.Y * 0.15f))), true, () =>
                {
                    foreach (var match in saveFilterMatches)
                    {
                        ImGui.PushID(match.Id.ToString("N"));
                        try
                        {
                            ImGui.BeginDisabled(!state.CanEditPersonalData);
                            try
                            {
                                if (Button("filters.reuse", "reuse"))
                                    reuse = match.Id;
                            }
                            finally
                            {
                                ImGui.EndDisabled();
                            }
                            ImGui.SameLine();
                            Theme.Wrapped(match.Name);
                        }
                        finally
                        {
                            ImGui.PopID();
                        }
                    }
                });
                if (reuse is { } id && state.ApplySavedFilter(id))
                {
                    selectedSavedFilter = activeSavedFilter = id;
                    open = false;
                    ImGui.CloseCurrentPopup();
                    return;
                }
            }
            ImGui.Separator();
            ImGui.TextUnformatted(T("filters.newName"));
            ImGui.SetNextItemWidth(-1);
            if (focusSavedFilterName)
            {
                ImGui.SetKeyboardFocusHere();
                focusSavedFilterName = false;
            }
            var before = newSavedFilterName;
            var enter = TextInput.Draw("###items.savedFilter.name", ref newSavedFilterName, UserInputLimits.SavedFilterName, ImGuiInputTextFlags.EnterReturnsTrue);
            if (before != newSavedFilterName)
                saveFilterError = null;
            var name = newSavedFilterName.Trim();
            var nameError = name.Length > UserInputLimits.SavedFilterName || name.Any(char.IsControl) ? "filters.invalidName"
                : state.SavedFilters.Any(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)) ? "filters.duplicateName" : null;
            Theme.Wrapped(T("filters.saveHint"), true);
            if (nameError is not null || saveFilterError is not null)
                Theme.Wrapped(T(nameError ?? saveFilterError!), color: Theme.Warning);
            var canSave = state.CanEditPersonalData && !state.ItemBrowseFailed && state.ItemQueryError is null && name.Length > 0 && nameError is null;
            ImGui.BeginDisabled(!canSave);
            bool save;
            try
            {
                save = Button(saveFilterMatches.Count > 0 ? "filters.saveSeparate" : "filters.create", "items.savedFilter.confirm");
            }
            finally
            {
                ImGui.EndDisabled();
            }
            if ((save || enter) && canSave)
            {
                if (state.SaveItemFilter(name, snapshot))
                {
                    selectedSavedFilter = activeSavedFilter = state.SavedFilters.LastOrDefault()?.Id;
                    open = false;
                }
                else
                    saveFilterError = "common.failed";
            }
            ActionFlow.Next(T("browse.cancel"));
            if (Button("browse.cancel", "items.savedFilter.cancel") || ImGui.IsKeyPressed(ImGuiKey.Escape))
                open = false;
            if (!open)
                ImGui.CloseCurrentPopup();
        }
        finally
        {
            if (!open)
                ResetSaveFilterDialog();
            ImGui.EndPopup();
        }
    }

    private static void DrawFilterDialogLines(string id, IReadOnlyList<string> lines, float maximumHeight)
    {
        var padding = ImGui.GetStyle().WindowPadding;
        var width = Math.Max(1, ImGui.GetContentRegionAvail().X - padding.X * 2 - ImGui.GetStyle().ScrollbarSize);
        var height = lines.Sum(line => ImGui.CalcTextSize(line, false, width).Y + ImGui.GetStyle().ItemSpacing.Y) + padding.Y * 2;
        Child(id, new(0, Math.Min(height, maximumHeight)), true, () =>
        {
            foreach (var line in lines)
                Theme.Wrapped(line);
        });
    }

    private void ResetSaveFilterDialog()
    {
        saveFilterDialogOpen = false;
        focusSavedFilterName = false;
        newSavedFilterName = "";
        saveFilterError = null;
        saveFilterSnapshot = null;
        saveFilterConditions = [];
        saveFilterMatches = [];
        saveFilterPersonal = null;
    }
}
