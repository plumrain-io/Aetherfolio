using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Game;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private ItemKey? optimizationSelected;
    private bool optimizationDetailsOpen;
    private bool optimizationCompactDetail;
    private readonly ItemSearchInput optimizationSearchInput = new();
    private readonly LocalTableState optimizationTable;
    private readonly LocalTableProjection<InventoryOptimizationRow> optimizationProjection = new();
    private (InventoryOptimizationRule Rule, InventorySourceFilter Source, bool MaskNames)? optimizationContext;
    private long optimizationSelectionRevision = -1;
    private ItemKey? observedOptimizationSelection;
    private InventoryOptimizationRow? optimizationSelectionRow;
    private long optimizationFilterRevision = -1;
    private static readonly string[] OptimizationRuleKeys = [
        "optimization.target.all", "optimization.target.distributed", "optimization.target.within",
        "optimization.target.across", "optimization.target.small", "optimization.target.recipe",
        "optimization.target.buyable", "optimization.target.sale"];

    private void DrawInventoryOptimization()
    {
        state.UseKnowledge();
        Child("optimization.page", new(0, 0), false, () =>
        {
            if (organizationChecklistVisible)
            {
                ReleaseOptimizationCaches();
                DrawOrganizationChecklist();
                return;
            }
            var originalQuery = state.OptimizationQuery;
            var query = originalQuery;
            if (Button("optimization.reanalyze", "optimization.reanalyze", true))
            {
                state.LoadItemCatalog();
                if (state.KnowledgeFailed)
                    state.RetryKnowledge();
                else
                    state.LoadKnowledge();
                state.AnalyzeInventory(false);
            }
            var checklistLabel = T("checklist.open", new
            {
                count = state.OrganizationChecklist.Entries.Count
            });
            ActionFlow.Next(checklistLabel);
            if (ImGui.Button(checklistLabel + "###optimization.checklist"))
                organizationChecklistVisible = true;
            var filterCount = (query.NativeCategoryId.HasValue ? 1 : 0) + (query.ExcludedTagIds?.Count ?? 0)
                + (query.SmallStackThreshold != 3 ? 1 : 0) + (query.MaximumNpcBuyPrice != 50000 ? 1 : 0)
                + optimizationTable.Filters.Count;
            var filterLabel = T("optimization.filters", new
            {
                count = filterCount
            });
            ActionFlow.Next(filterLabel);
            if (ImGui.Button(filterLabel + "###optimization.filters"))
                ImGui.OpenPopup("optimization.filters.popup");
            ImGui.SetNextWindowSizeConstraints(new(Theme.Space(250), 0), new(Theme.Space(420), Theme.Space(480)));
            if (ImGui.BeginPopup("optimization.filters.popup"))
            {
                try
                {
                    DrawOptimizationCategoryFilter(ref query);
                    DrawOptimizationExcludedTags(ref query);
                    var small = query.SmallStackThreshold;
                    ImGui.TextUnformatted(T("optimization.smallThreshold"));
                    if (NumberInput.DrawInt("###optimization.threshold", ref small, 1, 999))
                        query = query with
                        {
                            SmallStackThreshold = small
                        };
                    var price = query.MaximumNpcBuyPrice;
                    ImGui.TextUnformatted(T("optimization.maxBuyPrice"));
                    if (NumberInput.DrawInt("###optimization.buyPrice", ref price, 0, UserInputLimits.MaximumGil))
                        query = query with
                        {
                            MaximumNpcBuyPrice = price
                        };
                    if (filterCount > 0 && Button("optimization.clearFilters", "optimization.clearFilters"))
                    {
                        query = query with
                        {
                            NativeCategoryId = null,
                            ExcludedTagIds = null,
                            SmallStackThreshold = 3,
                            MaximumNpcBuyPrice = 50000
                        };
                        optimizationTable.ClearFilters();
                        optimizationTable.SetPage(0);
                    }
                }
                finally { ImGui.EndPopup(); }
            }
            ActionFlow.Next(T("optimization.basis"), ImGui.GetFrameHeight());
            ImGui.Checkbox(Label("optimization.basis", "optimization.detailsVisible"), ref optimizationDetailsOpen);
            var scenario = (int)query.Scenario;
            var supply = (int)query.Supply;
            var basis = (int)query.Basis;
            ImGui.SetNextItemWidth(Theme.Space(160));
            if (ImGui.Combo("###optimization.scenario", ref scenario, [T("opt.lossless"), T("opt.reduce"), T("opt.clear")], 3))
                query = query with
                {
                    Scenario = (OrganizationScenario)scenario
                };
            ActionFlow.Next("", Theme.Space(190));
            ImGui.SetNextItemWidth(Theme.Space(190));
            if (ImGui.Combo("###optimization.supply", ref supply, [T("opt.noChoice"), T("opt.noDemand"), T("opt.active")], 3))
                query = query with
                {
                    Supply = (SupplySelection)supply
                };
            if (query.Supply == SupplySelection.ActiveList)
            {
                ActionFlow.Next("", Theme.Space(180));
                ImGui.SetNextItemWidth(Theme.Space(180));
                if (ImGui.Combo("###optimization.basis", ref basis, [T("opt.basis"), T("opt.includes"), T("opt.after")], 3))
                    query = query with
                    {
                        Basis = (SupplyBasis)basis
                    };
                Theme.Wrapped(T("opt.list", new
                {
                    name = state.ActiveCraftingList?.Name ?? T("common.unknown")
                }), true);
            }
            if (query.Scenario != OrganizationScenario.Lossless)
            {
                Theme.Wrapped(T(query.Source == InventorySourceFilter.Current ? "opt.scopeBag" : "opt.scope"), true);
                Theme.Wrapped(T("opt.materialScope"), true);
            }
            // 高频条件留在工作区；其余条件按需展开，不占用结果高度。
            if (InventorySourceChoices.DrawCompact("optimization.source", query.Source, key => T(key), out var source, includeEquipment: false))
                query = query with
                {
                    Source = source
                };
            ActionFlow.Next("", Theme.Space(170));
            ImGui.SetNextItemWidth(Math.Min(Theme.Space(190), ImGui.GetContentRegionAvail().X));
            if (TextChoice.BeginCombo("optimization.rule", T(OptimizationRuleKeys[(int)query.Rule])))
            {
                try
                {
                    for (var index = 0; index < OptimizationRuleKeys.Length; index++)
                        if (ImGui.Selectable(T(OptimizationRuleKeys[index]) + "###rule." + index, (int)query.Rule == index))
                            query = query with
                            {
                                Rule = (InventoryOptimizationRule)index
                            };
                }
                finally { ImGui.EndCombo(); }
            }
            ActionFlow.Next("", Theme.Space(220));
            var search = query.Text;
            var submitted = optimizationSearchInput.Draw(state, "optimization.query", "search.regexQuery", ref search,
                Math.Max(1, Math.Min(Theme.Space(350), ImGui.GetContentRegionAvail().X - Theme.Space(70))),
                tooltipKey: "search.phoneticHint");
            ActionFlow.Next(T("common.search"));
            submitted |= Button("common.search", "optimization.search");
            if (submitted)
                optimizationSearchInput.Resolve(state, search);
            state.OptimizationQuery = query with
            {
                Text = search
            };
            if (query != originalQuery || submitted)
            {
                state.AnalyzeInventory();
                optimizationTable.SetPage(0);
            }

            var result = state.OptimizationResults;
            var status = state.OptimizationError is { } error ? T(error)
                : state.ItemCatalogFailed ? T("owned.catalogFailed")
                : T("optimization.resultCount", new
                {
                    count = result.Total
                });
            var hint = state.KnowledgeFailed ? "optimization.knowledgeUnavailable" : OptimizationHintKey(query.Rule);
            Theme.StatusLine(status, T(hint), state.OptimizationError is null ? Theme.Text : Theme.Warning,
                state.OptimizationBusy || state.KnowledgeBusy);
            if (result.UnknownStackItems > 0)
                ImGui.TextDisabled(T("optimization.unknownStacks", new
                {
                    count = result.UnknownStackItems
                }));

            DrawOptimizationCapacity(query.Source);
            var visibleRows = ApplyOptimizationTable(result.AllRows, query.Rule);
            DrawOptimizationRows(result, query.Rule, visibleRows);
        });
    }

    private void DrawOptimizationExcludedTags(ref InventoryOptimizationQuery query)
    {
        var selected = query.ExcludedTagIds;
        var tags = state.Personal.TagDefinitions;
        // 标签按稳定ID选择，重命名不丢失已保存选择；删除的标签不继续充当隐藏条件。
        if (selected is not null && selected.Any(id => tags.All(tag => tag.Id != id)))
        {
            selected = selected.Where(id => tags.Any(tag => tag.Id == id)).ToHashSet();
            query = query with
            {
                ExcludedTagIds = selected
            };
        }
        ImGui.TextUnformatted(T("optimization.excludedTags"));
        ImGui.SetNextItemWidth(-1);
        var preview = selected is { Count: > 0 }
            ? string.Join("、", tags.Where(tag => selected.Contains(tag.Id)).Select(tag => tag.Name))
            : T("optimization.excludedTagsNone");
        if (TextChoice.BeginCombo("optimization.excludedTags", preview))
        {
            try
            {
                if (ImGui.Selectable(T("optimization.excludedTagsClear"), selected is null || selected.Count == 0,
                    ImGuiSelectableFlags.DontClosePopups))
                {
                    selected = null;
                    query = query with
                    {
                        ExcludedTagIds = null
                    };
                }
                foreach (var tag in tags)
                {
                    var enabled = selected?.Contains(tag.Id) == true;
                    if (!TextChoice.Draw("exclude." + tag.Id, tag.Name, enabled,
                        ImGuiSelectableFlags.DontClosePopups, showCheckmark: true))
                        continue;
                    enabled = !enabled;
                    var next = selected?.ToHashSet() ?? [];
                    if (enabled)
                        next.Add(tag.Id);
                    else
                        next.Remove(tag.Id);
                    selected = next;
                    query = query with
                    {
                        ExcludedTagIds = next
                    };
                }
                if (tags.Count == 0)
                    Theme.Wrapped(T("optimization.excludedTagsEmpty"), true);
            }
            finally
            {
                ImGui.EndCombo();
            }
        }
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("optimization.excludedTagsHint"));
    }

    private void DrawOptimizationCategoryFilter(ref InventoryOptimizationQuery query)
    {
        ImGui.TextUnformatted(T("optimization.itemType"));
        ImGui.SetNextItemWidth(-1);
        var categories = state.NativeItemCategories;
        var selectedId = query.NativeCategoryId;
        var selected = categories.FirstOrDefault(x => x.Id == selectedId);
        if (!TextChoice.BeginCombo("optimization.category", selected?.Name ?? T("browse.all")))
            return;
        try
        {
            if (ImGui.Selectable(T("browse.all") + "###all", query.NativeCategoryId is null))
                query = query with
                {
                    NativeCategoryId = null
                };
            foreach (var category in categories.OrderBy(x => x.MajorOrder).ThenBy(x => x.MinorOrder).ThenBy(x => x.Name, StringComparer.Ordinal))
                if (TextChoice.Draw("optimization.category." + category.Id, category.Name,
                        query.NativeCategoryId == category.Id))
                    query = query with
                    {
                        NativeCategoryId = category.Id
                    };
        }
        finally
        {
            ImGui.EndCombo();
        }
    }

    private static string OptimizationHintKey(InventoryOptimizationRule rule) => rule switch
    {
        InventoryOptimizationRule.Distributed => "optimization.hint.distributed",
        InventoryOptimizationRule.WithinStorage => "optimization.hint.within",
        InventoryOptimizationRule.AcrossStorage => "optimization.hint.across",
        InventoryOptimizationRule.SmallStacks => "optimization.hint.small",
        InventoryOptimizationRule.RecipeSpecificMaterial => "optimization.hint.recipe",
        InventoryOptimizationRule.NpcPurchasable => "optimization.hint.buyable",
        InventoryOptimizationRule.NpcSale => "optimization.hint.sale",
        _ => "optimization.hint.all",
    };

    private string OptimizationStorageLabel(InventoryStorageKey storage) => storage.Source switch
    {
        "current" => OwnerLabel(0),
        "retainer" => OwnerLabel(storage.Owner),
        _ => T(storage.Extra ? "optimization.extraSaddlebag" : "storage.source.saddlebags"),
    };

    private InventoryStorageKey OptimizationStorageKey(StorageLocation location) => location.Source switch
    {
        "current" => new("current"),
        "retainer" => new("retainer", location.Owner),
        "saddlebag" => new("saddlebag", Extra: location.Container is 4100 or 4101),
        _ => new(location.Source, location.Owner),
    };

    private void DrawOptimizationCapacity(InventorySourceFilter source)
    {
        if (state.StorageCapacityError is { } error)
        {
            ImGui.TextColored(Theme.Warning, T(error));
            return;
        }
        var usage = state.StorageCapacity;
        var current = usage.FirstOrDefault(x => x.Storage.Source == "current");
        var retainers = usage.Where(x => x.Storage.Source == "retainer").ToArray();
        var bagText = current is null || current.Unknown == current.Capacity ? T("optimization.capacityUnread")
            : current.Unknown > 0 ? T("optimization.capacityPartial", new
            {
                count = current.Empty
            })
            : T("optimization.capacityFree", new
            {
                count = current.Empty
            });
        if (Button("optimization.capacityDetails", "optimization.capacityDetails"))
            ImGui.OpenPopup("optimization.capacity.popup");
        var summary = T("optimization.capacitySummary", new
        {
            bag = bagText,
            read = retainers.Count(x => x.Unknown == 0),
            total = retainers.Length
        });
        ActionFlow.Next(summary);
        Theme.Wrapped(summary, true);
        ImGui.SetNextWindowSizeConstraints(new(Theme.Space(280), 0), new(Theme.Space(720), Theme.Space(420)));
        if (ImGui.BeginPopup("optimization.capacity.popup"))
        {
            try
            {
                // 容量事实来自共享快照；这里只按用户选择的储物范围展示。
                DrawStorageUsage(usage.Where(x => source switch
                {
                    InventorySourceFilter.Current => x.Storage.Source == "current",
                    InventorySourceFilter.Retainers => x.Storage.Source == "retainer",
                    InventorySourceFilter.Saddlebags => x.Storage.Source == "saddlebag",
                    _ => true
                }).ToArray());
            }
            finally { ImGui.EndPopup(); }
        }
    }

    private void DrawStorageUsage(IReadOnlyList<StorageUsage> usage)
    {
        if (usage.Count == 0)
            return;
        var rowHeight = ImGui.GetFrameHeightWithSpacing();
        var width = Math.Min(Theme.Space(660), ImGui.GetMainViewport().WorkSize.X - Theme.Space(40));
        if (!ImGui.BeginTable("optimization.usage", 4,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.ScrollX | ImGuiTableFlags.ScrollY | ImGuiTableFlags.SizingFixedFit,
            new(Math.Max(1, width), Math.Min(Theme.Space(330), rowHeight * (usage.Count + 2))), Theme.Space(640)))
            return;
        try
        {
            ImGui.TableSetupColumn(T("optimization.storage"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(145));
            ImGui.TableSetupColumn(T("optimization.occupied"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(130));
            ImGui.TableSetupColumn(T("optimization.empty"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(100));
            ImGui.TableSetupColumn(T("storage.status"), ImGuiTableColumnFlags.WidthFixed, Theme.Space(230));
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            foreach (var row in state.RetainerInventory.DisplayOrder.Order(usage, x => x.Storage.Source, x => x.Storage.Owner))
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(OptimizationStorageLabel(row.Storage));
                ImGui.TableNextColumn();
                var unread = row.Unknown == row.Capacity;
                DrawAlignedNumber(unread ? T("optimization.capacityUnread")
                    : $"{(row.Unknown > 0 ? "≥" : "")}{row.Occupied} / {row.Capacity}");
                ImGui.TableNextColumn();
                DrawAlignedNumber(unread ? "—" : (row.Unknown > 0 ? "≥" : "") + row.Empty);
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(T(row.Quality == DataQuality.Unavailable ? "optimization.capacityUnavailable"
                    : unread ? "optimization.capacityUnread" : row.Unknown > 0 ? "optimization.capacityUnknown"
                    : row.Quality == DataQuality.Stale ? "optimization.capacityVerify" : "optimization.capacityRead",
                    new
                    {
                        count = row.Unknown
                    }));
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private void DrawOptimizationRows(InventoryOptimizationPage result, InventoryOptimizationRule rule,
        IReadOnlyList<InventoryOptimizationRow> visibleRows)
    {
        var selected = ResolveOptimizationSelection(visibleRows);
        if (!optimizationDetailsOpen || selected is null)
        {
            DrawOptimizationList(result, rule, visibleRows);
            return;
        }
        if (ImGui.GetContentRegionAvail().X < Theme.Space(850))
        {
            if (!optimizationCompactDetail)
            {
                DrawOptimizationList(result, rule, visibleRows);
                return;
            }
            if (Button("optimization.backToList", "optimization.back"))
                optimizationCompactDetail = false;
            Theme.Wrapped(selected.Item.Name + QualityMark(selected.Key));
            ItemNameInteraction.Draw(state, selected.Item.Name, selected.Item.Id);
            ImGui.Separator();
            DrawOptimizationDetail(selected, rule);
            return;
        }
        if (!ImGui.BeginTable("optimization.workspace", 2, ImGuiTableFlags.Resizable | ImGuiTableFlags.SizingStretchProp))
            return;
        try
        {
            ImGui.TableSetupColumn("###list", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn("###details", ImGuiTableColumnFlags.WidthFixed, Math.Min(Theme.Space(340), ImGui.GetContentRegionAvail().X * 0.44f));
            ImGui.TableNextColumn();
            Child("optimization.list", new(0, 0), false, () => DrawOptimizationList(result, rule, visibleRows));
            ImGui.TableNextColumn();
            // 表头过滤和行选择在列表绘制中改变，详情必须读取本帧的新投影。
            selected = ResolveOptimizationSelection(ApplyOptimizationTable(result.AllRows, rule));
            if (!optimizationDetailsOpen || selected is null)
                return;
            Child("optimization.detail", new(0, 0), true, () =>
            {
                if (Button("browse.closeDetail", "optimization.closeDetail"))
                    optimizationDetailsOpen = false;
                Theme.Wrapped(selected.Item.Name + QualityMark(selected.Key));
                ItemNameInteraction.Draw(state, selected.Item.Name, selected.Item.Id);
                ImGui.Separator();
                DrawOptimizationDetail(selected, rule);
            });
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private void DrawOptimizationList(InventoryOptimizationPage result, InventoryOptimizationRule rule,
        IReadOnlyList<InventoryOptimizationRow> rows)
    {
        var height = Math.Max(1, ImGui.GetContentRegionAvail().Y - ImGui.GetFrameHeightWithSpacing());
        var columns = OptimizationTableColumns(rule);
        if (result.Total == 0)
        {
            Theme.Wrapped(T(state.OptimizationError ?? (state.OptimizationBusy ? "common.loading"
                : state.ItemCatalogFailed ? "owned.catalogFailed"
                : state.StorageCapacity.All(x => x.Unknown == x.Capacity) ? "optimization.inventoryUnread"
                : "optimization.noFindings")), true);
            return;
        }
        if (ImGui.BeginTable("optimization.rows", columns.Count,
            AdaptiveTable.Flags, new(0, height), Math.Max(ImGui.GetContentRegionAvail().X, Theme.Space(800))))
        {
            try
            {
                foreach (var column in columns)
                    AdaptiveTable.SetupColumn(column.Header, column.UserId, column.Width,
                        column.Key switch
                        {
                            "item" => Theme.Space(190),
                            "finding" => Theme.Space(200),
                            "locations" => Theme.Space(160),
                            _ => column.Width
                        }, flags: column.Flags);
                AdaptiveTable.FreezeIdentity(1, 1, ImGui.GetContentRegionAvail().X);
                optimizationTable.DrawHeaders(columns.ToDictionary(x => x.UserId, x => x.Key));
                LocalTableUi.DrawFilterRow(optimizationTable,
                    columns.Select(x => new LocalTableUi.FilterColumn(x.Key, x.Filterable,
                    Sensitive: state.Privacy.MaskNames && x.Key == "locations")).ToArray());
                rows = ApplyOptimizationTable(result.AllRows, rule, columns);
                ResolveOptimizationSelection(rows);
                if (rows.Count == 0)
                    LocalTableUi.DrawEmptyRow(T("browse.localFilterEmpty"));
                foreach (var row in OptimizationVisiblePage(rule, columns))
                {
                    ImGui.PushID($"optimization.{row.Key.ItemId}.{row.Key.IsHQ}");
                    try
                    {
                        var finding = OptimizationFindingSummary(row, rule);
                        var locations = OptimizationLocationDisplay(row);
                        ImGui.TableNextRow();
                        ImGui.TableSetColumnIndex(2);
                        var findingWidth = ImGui.GetContentRegionAvail().X;
                        ImGui.TableSetColumnIndex(3);
                        var locationWidth = ImGui.GetContentRegionAvail().X;
                        ImGui.TableSetColumnIndex(0);
                        var iconSize = Theme.Space(28);
                        var iconSpace = iconSize + Theme.Space(6);
                        var itemOrigin = ImGui.GetCursorScreenPos();
                        var nameLeft = ImGui.GetCursorPosX() + iconSpace;
                        var nameHeight = ImGui.CalcTextSize(row.Item.Name + QualityMark(row.Key), false,
                            Math.Max(1, ImGui.GetContentRegionAvail().X - iconSpace)).Y;
                        var rowHeight = Math.Max(Math.Max(ImGui.GetFrameHeight(), iconSize),
                            Math.Max(nameHeight, Math.Max(ImGui.CalcTextSize(finding, false, Math.Max(1, findingWidth)).Y,
                                ImGui.CalcTextSize(locations.Text, false, Math.Max(1, locationWidth)).Y)));
                        var rowTop = ImGui.GetCursorPosY();
                        var selectedRow = optimizationSelected == row.Key;
                        if (ImGui.Selectable("###row", selectedRow,
                            ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowDoubleClick
                                | ImGuiSelectableFlags.AllowItemOverlap, new(0, rowHeight)))
                        {
                            optimizationSelected = row.Key;
                            optimizationDetailsOpen = true;
                            optimizationCompactDetail = true;
                        }
                        var iconTarget = Theme.CaptureTooltipTarget();
                        var iconHovered = iconTarget.IsActive
                            && ImGui.IsMouseHoveringRect(itemOrigin, itemOrigin + new Vector2(iconSize, rowHeight));
                        DrawItemContextMenu(new ItemFact(row.Item.Id, row.Item.Name, row.Item.Category, row.Item.CanHq, row.Item.IconId), row.Key);
                        // 固定预留图标宽度，纹理未就绪时名称仍保持原位；纹理由宿主共享管理。
                        TryDrawItemIcon(row.Item.IconId, row.Key.IsHQ,
                            itemOrigin + new Vector2(0, (rowHeight - iconSize) / 2), new(iconSize));
                        ImGui.SetCursorPos(new(nameLeft, rowTop + Math.Max(0, (rowHeight - nameHeight) / 2)));
                        // 名称按列宽换行，不能越过列界进入数量列。
                        ImGui.TextWrapped(row.Item.Name + QualityMark(row.Key));
                        ItemNameInteraction.Draw(state, row.Item.Name, row.Item.Id);
                        if (iconHovered || ImGui.IsItemHovered())
                            ItemTooltip.Show(state, textures, state.Game.FindItem(row.Item.Id), row.Item.Name, row.Key.IsHQ,
                                iconHovered ? iconTarget : null);
                        ImGui.TableNextColumn();
                        DrawAlignedNumber(state.FormatCount(row.Quantity));
                        ImGui.TableNextColumn();
                        ImGui.TextWrapped(finding);
                        ImGui.TableNextColumn();
                        DrawOptimizationLocations(locations);
                        ImGui.TableNextColumn();
                        ImGui.BeginDisabled(state.OptimizationBusy);
                        try
                        {
                            var entry = state.OrganizationChecklist.Find(row.Key, state.OptimizationQuery.Source, rule);
                            if (entry is null)
                            {
                                if (Button("checklist.add", "add"))
                                    state.AddOrganizationEntry(row.Key);
                            }
                            else
                            {
                                ImGui.TextColored(Theme.Success, T("checklist.inList"));
                                if (ImGui.IsItemHovered())
                                    Theme.Tooltip(T("checklist.inListHint"));
                                ActionFlow.Next(T("checklist.remove"));
                                if (Button("checklist.remove", "remove"))
                                    state.OrganizationChecklist.Remove(entry.Id);
                            }
                        }
                        finally
                        {
                            ImGui.EndDisabled();
                        }
                        ImGui.TableNextColumn();
                        ImGui.TextWrapped(UsageText(row));
                        ImGui.TextWrapped(AcquisitionText(row));
                        ImGui.TableNextColumn();
                        DrawAlignedNumber(CostText(row));
                        for (var i = 7; i < columns.Count; i++)
                            if (ImGui.TableNextColumn())
                                DrawAlignedNumber(columns[i].FilterValue(row) ?? "—");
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
        var pageCount = Math.Max(1, (rows.Count + InventoryOptimizer.PageSize - 1) / InventoryOptimizer.PageSize);
        var page = optimizationTable.Page;
        ImGui.BeginDisabled(page == 0);
        try
        {
            if (Button("browse.previous", "optimization.prev"))
            {
                optimizationTable.SetPage(page - 1);
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ImGui.SameLine();
        ImGui.TextUnformatted(T("optimization.page", new
        {
            page = page + 1,
            pages = pageCount,
            count = rows.Count,
            total = result.Total
        }));
        ImGui.SameLine();
        ImGui.BeginDisabled(page + 1 >= pageCount);
        try
        {
            if (Button("browse.next", "optimization.next"))
            {
                optimizationTable.SetPage(page + 1);
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }

    private IReadOnlyList<InventoryOptimizationRow> OptimizationVisiblePage(InventoryOptimizationRule rule,
        IReadOnlyList<OptimizationTableColumn> columns)
    {
        if (optimizationFilterRevision >= 0 && optimizationFilterRevision != optimizationTable.Revision)
            optimizationTable.SetPage(0);
        optimizationFilterRevision = optimizationTable.Revision;
        var page = optimizationProjection.GetPage(state.OptimizationResults.AllRows, optimizationTable,
            () => columns.Select(x => new LocalTableColumn<InventoryOptimizationRow>(x.Key, x.FilterValue, x.Comparer, x.Unknown)).ToArray(),
            optimizationTable.Page, InventoryOptimizer.PageSize,
            factsVersion: state.OrganizationChecklist.Revision, context: state.Text.Locale,
            factsSource: state.RetainerInventory.Owners);
        optimizationTable.SetPage(page.Page);
        return page.Rows;
    }

    private IReadOnlyList<InventoryOptimizationRow> ApplyOptimizationTable(
        IReadOnlyList<InventoryOptimizationRow> rows, InventoryOptimizationRule rule,
        IReadOnlyList<OptimizationTableColumn>? columns = null)
    {
        var context = (rule, state.OptimizationQuery.Source, state.Privacy.MaskNames);
        if (optimizationContext != context)
        {
            optimizationProjection.Release();
            optimizationContext = context;
        }
        return optimizationProjection.Get(rows, optimizationTable,
            () => (columns ?? OptimizationTableColumns(rule))
                .Select(x => new LocalTableColumn<InventoryOptimizationRow>(x.Key, x.FilterValue, x.Comparer, x.Unknown)).ToArray(),
            factsVersion: state.OrganizationChecklist.Revision, context: state.Text.Locale,
            factsSource: state.RetainerInventory.Owners);
    }

    private InventoryOptimizationRow? ResolveOptimizationSelection(IReadOnlyList<InventoryOptimizationRow> rows)
    {
        if (optimizationSelectionRevision == optimizationProjection.Revision
            && observedOptimizationSelection == optimizationSelected)
            return optimizationSelectionRow;
        var selected = rows.FirstOrDefault(x => x.Key == optimizationSelected);
        if (selected is null)
        {
            if (optimizationSelected is not null)
                optimizationDetailsOpen = false;
            selected = rows.FirstOrDefault();
            optimizationSelected = selected?.Key;
        }
        optimizationSelectionRow = selected;
        optimizationSelectionRevision = optimizationProjection.Revision;
        observedOptimizationSelection = optimizationSelected;
        return selected;
    }

    private void ReleaseOptimizationCaches()
    {
        optimizationProjection.Release();
        optimizationContext = null;
        optimizationSelectionRevision = -1;
        observedOptimizationSelection = null;
        optimizationSelectionRow = null;
    }

    private IReadOnlyList<OptimizationTableColumn> OptimizationTableColumns(InventoryOptimizationRule rule)
    {
        return
        [
            new("item", 1, T("ui.table.item"), ImGuiTableColumnFlags.WidthFixed,
                Theme.Space(220),
                true, x => x.Item.Name, (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Item.Name, b.Item.Name)),
            new("quantity", 2, T("optimization.quantity"), ImGuiTableColumnFlags.WidthFixed,
                Theme.Space(110), true, x => x.Quantity.ToString(state.Text.Culture), (a, b) => a.Quantity.CompareTo(b.Quantity)),
            new("finding", 3, T("optimization.finding"), ImGuiTableColumnFlags.WidthStretch,
                Theme.Space(260) + Math.Max(0, ImGui.GetContentRegionAvail().X - Theme.Space(930)) * .5f,
                true, x => OptimizationFindingSummary(x, rule) + " " + OptimizationFinding(x, rule),
                (a, b) => a.TotalFreed.CompareTo(b.TotalFreed), x => x.StackCount == null || x.Item.StackSize is not > 0),
            new("locations", 4, T("optimization.locations"), ImGuiTableColumnFlags.WidthStretch,
                Theme.Space(240) + Math.Max(0, ImGui.GetContentRegionAvail().X - Theme.Space(930)) * .5f,
                true, x => OptimizationLocationDisplay(x).Text,
                (a, b) => a.StorageCount.CompareTo(b.StorageCount)),
            new("checklist", 5, T("checklist.short"), ImGuiTableColumnFlags.WidthFixed,
                Theme.Space(96), true, x => state.OrganizationChecklist.Find(x.Key, state.OptimizationQuery.Source, rule) is null ? "" : T("checklist.inList"),
                (a, b) => StringComparer.OrdinalIgnoreCase.Compare(
                    state.OrganizationChecklist.Find(a.Key, state.OptimizationQuery.Source, rule) is null ? "" : T("checklist.inList"),
                    state.OrganizationChecklist.Find(b.Key, state.OptimizationQuery.Source, rule) is null ? "" : T("checklist.inList"))),
            new("usage", 6, T("optimization.usageHeader"), ImGuiTableColumnFlags.WidthStretch,
                Theme.Space(190), true, x => UsageText(x) + " " + AcquisitionText(x),
                (a, b) => Nullable.Compare(a.Usage?.DirectCount, b.Usage?.DirectCount),
                x => x.Usage is not { DataAvailable: true, Truncated: false }),
            new("cost", 7, T("optimization.reacquireHeader"), ImGuiTableColumnFlags.WidthFixed,
                Theme.Space(140), true, CostText,
                (a, b) => Nullable.Compare(a.ReacquireTotalCost, b.ReacquireTotalCost), x => !x.ReacquireTotalCost.HasValue),
            NumberColumn("stacks", 8, x => x.StackCount),
            NumberColumn("excess", 9, x => x.Evidence?.Excess),
            NumberColumn("indirect", 10, x => x.Usage is { DataAvailable: true, Truncated: false } u ? u.IndirectCount : null),
            NumberColumn("highest", 11, x => x.Usage is { Truncated: false } use ? use.HighestLevel : null),
            NumberColumn("extra", 12, x => x.Evidence?.AdditionalFreed),
            new("perSlot", 13, T("opt.column.perSlot"), ImGuiTableColumnFlags.WidthFixed,
                Theme.Space(125), true, PerSlotText,
                (a, b) => Nullable.Compare(a.ReacquireCostPerSlot, b.ReacquireCostPerSlot), x => !x.ReacquireCostPerSlot.HasValue),
        ];
    }

    private string UsageText(InventoryOptimizationRow row)
    {
        if (row.Usage is not { DataAvailable: true } use)
            return T("optimization.usageUnknown");
        var label = T("optimization.usage", new
        {
            direct = use.DirectCount,
            indirect = use.IndirectCount,
            level = state.FormatCount(use.HighestLevel)
        });
        if (use.MultiplePaths)
            label += " · " + T("opt.multiple");
        if (use.HasCycle)
            label += " · " + T("optimization.usageCycle");
        if (use.Truncated)
            label += " · " + T("optimization.usageTruncated");
        return label;
    }

    private string AcquisitionText(InventoryOptimizationRow row)
    {
        var shop = !row.OrdinaryMaterial ? T("opt.noPrice")
            : row.Npc.BuyPrice is { } price ? T("opt.unit", new
            {
                price
            })
            : row.Npc.ConditionalBuyPrice.HasValue ? T("opt.conditional")
            : row.HasExchange == true ? T("opt.exchange")
            : T(row.Npc.VendorDataAvailable ? "opt.unlisted" : "common.unknown");
        return T("opt.obtain", new
        {
            shop,
            craft = state.FormatCount(row.CraftSources),
            gather = state.FormatCount(row.GatheringSources)
        });
    }

    private OptimizationTableColumn NumberColumn(string key, uint id, Func<InventoryOptimizationRow, long?> number)
        => new(key, id, T("opt.column." + key), ImGuiTableColumnFlags.WidthFixed, Theme.Space(104), true,
            x => number(x)?.ToString(state.Text.Culture), (a, b) => Nullable.Compare(number(a), number(b)), x => number(x) == null);

    private string PerSlotText(InventoryOptimizationRow row) => row.ReacquireCostPerSlot?.ToString("0.##", state.Text.Culture) ?? "—";
    private string CostText(InventoryOptimizationRow row) => row.ReacquireTotalCost?.ToString("N0", state.Text.Culture) ?? "—";

    private sealed record OptimizationTableColumn(
        string Key, uint UserId, string Header, ImGuiTableColumnFlags Flags, float Width,
        bool Filterable, Func<InventoryOptimizationRow, string?> FilterValue,
        Comparison<InventoryOptimizationRow> Comparer, Func<InventoryOptimizationRow, bool>? Unknown = null);

    private string OptimizationFindingSummary(InventoryOptimizationRow row, InventoryOptimizationRule rule)
    {
        if (row.Evidence is not { } e)
            return OptimizationTags(row, rule);
        var summary = row.Scenario == OrganizationScenario.Lossless ? OptimizationTags(row, rule)
            : T(row.Scenario == OrganizationScenario.Reduce ? "opt.reduce" : "opt.clear");
        if (row.Scenario == OrganizationScenario.Lossless && e.MinimumStacks is { } minimum)
            summary += " · " + T("opt.stacks", new
            {
                before = row.StackCount,
                after = minimum,
                saved = row.TotalFreed
            });
        if (e.Excess is { } excess)
            summary += " · " + T("opt.excess", new
            {
                count = excess
            });
        if (row.Protected || row.Scenario != OrganizationScenario.Lossless && e.Review != QuantityReview.None)
            summary += " · " + T("opt.review." + e.Review.ToString().ToLowerInvariant());
        if (row.Scenario == OrganizationScenario.ClearReview && e.Review == QuantityReview.None && row.StackCount is { } absolute)
            summary += " · " + T("opt.clearAbsolute", new
            {
                count = absolute
            });
        if (e.AdditionalFreed is { } gain)
            summary += " · " + T("opt.extra", new
            {
                count = gain
            });
        return summary.TrimStart(' ', '·');
    }

    private string OptimizationTags(InventoryOptimizationRow row, InventoryOptimizationRule rule)
    {
        if (rule != InventoryOptimizationRule.All)
            return rule switch
            {
                InventoryOptimizationRule.Distributed => T("optimization.tag.distributed", new { count = row.StorageCount }),
                InventoryOptimizationRule.WithinStorage => T("optimization.tag.within", new { count = row.WithinStorageFreed }),
                InventoryOptimizationRule.AcrossStorage => T("optimization.tag.across", new { count = row.AcrossStorageFreed }),
                InventoryOptimizationRule.SmallStacks => T("optimization.tag.small", new { count = row.SmallStackCount }),
                InventoryOptimizationRule.RecipeSpecificMaterial => T("optimization.target.recipe"),
                InventoryOptimizationRule.NpcPurchasable => T("optimization.target.buyable"),
                _ => T("optimization.target.sale")
            };
        var tags = new List<string>();
        if (row.IsDistributed)
            tags.Add(T("optimization.tag.distributed", new
            {
                count = row.StorageCount
            }));
        if (row.WithinStorageFreed > 0)
            tags.Add(T("optimization.tag.within", new
            {
                count = row.WithinStorageFreed
            }));
        if (row.AcrossStorageFreed > 0)
            tags.Add(T("optimization.tag.across", new
            {
                count = row.AcrossStorageFreed
            }));
        if (row.SmallStackCount > 0)
            tags.Add(T("optimization.tag.small", new
            {
                count = row.SmallStackCount
            }));
        if (row.RecipeUse is not null)
            tags.Add(T("optimization.target.recipe"));
        if (row.Npc.BuyPrice is not null)
            tags.Add(T("optimization.target.buyable"));
        if (row.NpcSaleValue is not null)
            tags.Add(T("optimization.target.sale"));
        return string.Join(" · ", tags);
    }

    private string OptimizationFinding(InventoryOptimizationRow row, InventoryOptimizationRule rule)
    {
        string Distributed() => T("optimization.finding.distributed", new
        {
            count = row.StorageCount
        });
        string Consolidate() => ConsolidationFinding(row.Consolidation, row.StorageCount);
        string Within() => T("optimization.finding.within", new
        {
            count = row.WithinStorageFreed
        });
        string Across() => T("optimization.finding.across", new
        {
            count = row.AcrossStorageFreed
        });
        string Small() => T("optimization.finding.small", new
        {
            count = row.SmallStackCount
        });
        string Recipe() => row.RecipeUse is { } use
            ? T("optimization.finding.recipe", new
            {
                output = use.OutputName,
                job = use.Job,
                level = use.Level,
                ingredient = state.FormatCount(use.IngredientQuantity),
                outputCount = state.FormatCount(use.PotentialOutputQuantity)
            })
            : "";
        string Buy() => T("optimization.finding.buyable", new
        {
            price = state.FormatCount(row.Npc.BuyPrice)
        });
        string Sale() => T("optimization.finding.sale", new
        {
            value = state.FormatCount(row.NpcSaleValue)
        });
        return rule switch
        {
            InventoryOptimizationRule.Distributed => string.Join(" · ", Distributed(), Consolidate()),
            InventoryOptimizationRule.WithinStorage => Within(),
            InventoryOptimizationRule.AcrossStorage => Across(),
            InventoryOptimizationRule.SmallStacks => Small(),
            InventoryOptimizationRule.RecipeSpecificMaterial => Recipe(),
            InventoryOptimizationRule.NpcPurchasable => Buy(),
            InventoryOptimizationRule.NpcSale => Sale(),
            _ => string.Join(" · ", new[] {
                row.IsDistributed ? string.Join(" · ", Distributed(), Consolidate()) : null,
                row.WithinStorageFreed > 0 ? Within() : null,
                row.AcrossStorageFreed > 0 ? Across() : null,
                row.SmallStackCount > 0 ? Small() : null,
                row.RecipeUse is not null ? Recipe() : null,
                row.Npc.BuyPrice is not null ? Buy() : null,
                row.NpcSaleValue is not null ? Sale() : null,
            }.Where(x => x is not null))
        };
    }

    private string ConsolidationFinding(InventoryConsolidationSuggestion? suggestion, int storageCount)
    {
        if (suggestion is null)
            return T("optimization.consolidation.unknown");
        var text = suggestion.Status switch
        {
            InventoryConsolidationStatus.Ready => T("optimization.consolidation.ready", new
            {
                target = OptimizationStorageLabel(suggestion.Target!.Value),
                freed = state.FormatCount(suggestion.PotentialFreedSlots),
            }),
            InventoryConsolidationStatus.VerifyInventory => T("optimization.consolidation.verify", new
            {
                target = OptimizationStorageLabel(suggestion.Target!.Value),
                freed = state.FormatCount(suggestion.PotentialFreedSlots),
            }),
            InventoryConsolidationStatus.SpaceShortage => T("optimization.consolidation.short", new
            {
                target = OptimizationStorageLabel(suggestion.Target!.Value),
                required = suggestion.AdditionalEmptySlots,
                available = suggestion.AvailableEmptySlots,
                shortage = Math.Max(0, suggestion.AdditionalEmptySlots - suggestion.AvailableEmptySlots),
            }),
            InventoryConsolidationStatus.NoKnownDestination => T("optimization.consolidation.noDestination", new
            {
                count = storageCount,
                freed = state.FormatCount(suggestion.PotentialFreedSlots),
            }),
            InventoryConsolidationStatus.NotStackable => T("optimization.consolidation.notStackable"),
            _ => T("optimization.consolidation.unknown"),
        };
        if (suggestion.HasHistoricalLocations)
            text += " · " + T("optimization.consolidation.stale");
        if (suggestion.HasUnknownLocations)
            text += " · " + T("optimization.consolidation.unknownLocations");
        return text;
    }

    private void DrawOptimizationLocations((string Text, string? Tooltip) display)
    {
        ImGui.TextWrapped(display.Text);
        if (display.Tooltip is not null && ImGui.IsItemHovered())
            Theme.Tooltip(display.Tooltip);
    }

    private (string Text, string? Tooltip) OptimizationLocationDisplay(InventoryOptimizationRow row)
    {
        var labels = state.RetainerInventory.DisplayOrder.Order(
            row.Locations.GroupBy(OptimizationStorageKey), x => x.Key.Source, x => x.Key.Owner)
            .Select(group => T(group.Any(x => x.PositionKind == SlotPositionKind.Unknown)
                ? "optimization.locationQuantity" : "optimization.locationSummary", new
                {
                    location = OptimizationStorageLabel(group.Key),
                    quantity = state.FormatCount(group.Aggregate(0L, (sum, location) => checked(sum + location.Quantity))),
                    slots = group.Count(),
                })).ToArray();
        if (labels.Length == 0)
            return (T("optimization.locationUnknown"), null);
        var visible = labels.Take(2).ToArray();
        var text = string.Join(" · ", visible);
        if (labels.Length > visible.Length)
            text += " · " + T("optimization.locationMore", new
            {
                count = labels.Length - visible.Length
            });
        return (text, labels.Length > visible.Length ? string.Join("\n", labels) : null);
    }

    private void DrawOptimizationDetail(InventoryOptimizationRow row, InventoryOptimizationRule rule)
    {
        Theme.Wrapped(OptimizationFindingSummary(row, rule));
        Theme.Wrapped(EquipmentEvidenceText.Cabinet(state, row.Item.Cabinet), true);
        if (row.Item.Facts?.Equippable == true)
        {
            Theme.Wrapped(EquipmentEvidenceText.Registration(state, row.Item.Id), true);
            foreach (var location in row.Locations)
                if (EquipmentEvidenceText.Marks(state, location) is { } marks)
                    Theme.Wrapped(StorageLabels.Location(state, location) + " · " + marks, color: Theme.Warning);
        }
        if (row.Evidence is { } evidence)
        {
            Theme.Wrapped(T("opt.allKnown", new
            {
                all = state.FormatCount(row.KnownAcrossStores),
                selected = state.FormatCount(row.Quantity),
                carry = state.OrganizationRulesUnavailable
                    ? T("common.unknown") : state.FormatCount(row.Carry)
            }));
            Theme.Wrapped(T(row.OrdinaryMaterial && !state.OrganizationRulesUnavailable ? "opt.evidence" : "opt.losslessEvidence", new
            {
                total = state.FormatCount(evidence.KnownTotal),
                bag = state.FormatCount(evidence.Bag),
                demand = state.FormatCount(evidence.Demand),
                allocated = state.FormatCount(evidence.Allocated),
                missing = state.FormatCount(evidence.Missing),
                included = state.FormatCount(evidence.IncludedFloor),
                after = state.FormatCount(evidence.AfterCraftFloor),
                threshold = state.FormatCount(evidence.NextThreshold),
                shortage = state.FormatCount(evidence.Shortfall)
            }));
            if (!evidence.Complete)
                Theme.Wrapped(T("opt.review.incomplete"), color: Theme.Warning);
        }
        Theme.Wrapped(OptimizationFinding(row, rule), true);
        Theme.Wrapped(T("optimization.policy", new
        {
            protection = T(row.Protected ? "common.yes" : "common.no"),
            retain = row.RetainQuantity > 0 ? state.FormatCount(row.RetainQuantity) : T("opt.review.nofloor")
        }),
            color: row.Protected ? Theme.Warning : Theme.Text);
        Theme.Wrapped(UsageText(row), true);
        Theme.Wrapped(AcquisitionText(row), true);
        if (row.Usage is { Examples.Count: > 0 } summary && ImGui.TreeNode(Label("opt.paths", "usagePaths")))
        {
            try
            {
                foreach (var path in summary.Examples)
                {
                    var recipe = state.Game.FindRecipe(path.Recipe.Id);
                    var progress = recipe?.Completion switch
                    {
                        RecipeCompletion.Complete => GoalProgress.Complete,
                        RecipeCompletion.Incomplete => GoalProgress.Incomplete,
                        RecipeCompletion.Locked => GoalProgress.Locked,
                        _ => GoalProgress.Unknown
                    };
                    Theme.Wrapped(T("opt.path", new
                    {
                        path = string.Join(" → ", path.Items.Select(id => state.Game.FindItem(id)?.Name ?? $"#{id}")),
                        job = path.Recipe.Job,
                        level = path.Recipe.Level,
                        patch = path.Recipe.Patch > 0 ? path.Recipe.Patch.ToString(state.Text.Culture) : T("common.unknown"),
                        kind = recipe == null ? T("common.unknown") : T("recipe.kind." + recipe.Kind.ToString().ToLowerInvariant()),
                        status = recipe == null ? T("common.unknown") : RecipeProgressLabel.Display(state.Text, progress, recipe.NotebookCategory)
                    }));
                    if (recipe != null && RecipeProgressLabel.Hint(state.Text, progress, recipe.NotebookCategory) is { } hint)
                        Theme.Wrapped(hint, true);
                }
                Theme.Wrapped(T("opt.pathLimit"), true);
            }
            finally { ImGui.TreePop(); }
        }
        if (row.Replacement is { } offer)
            Theme.Wrapped(T("optimization.reacquire", new
            {
                total = offer.Cost,
                per = PerSlotText(row),
                vendor = offer.Vendor,
                shop = offer.Shop,
                amount = offer.Amount,
                batches = offer.Batches,
                units = offer.Units,
                price = offer.Price
            }));
        else if (row.Scenario == OrganizationScenario.Reduce)
            Theme.Wrapped(T("optimization.reacquireUnknown"), true);
        if (row.RecipeUse is { } use)
            Theme.Wrapped(T("optimization.recipeDetail", new
            {
                output = use.OutputName,
                job = use.Job,
                level = use.Level,
                ingredient = state.FormatCount(use.IngredientQuantity),
                yield = state.FormatCount(use.Yield),
                outputCount = state.FormatCount(use.PotentialOutputQuantity)
            }));
        if (row.OrdinaryMaterial && rule is InventoryOptimizationRule.NpcPurchasable or InventoryOptimizationRule.NpcSale or InventoryOptimizationRule.All)
        {
            Theme.Wrapped(T("optimization.npcPrices", new
            {
                sell = state.FormatCount(row.Npc.BaseSellPrice),
                buy = state.FormatCount(row.Npc.BuyPrice),
                conditional = state.FormatCount(row.Npc.ConditionalBuyPrice)
            }));
            Theme.Wrapped(T(row.Key.IsHQ ? "optimization.hqPrices" : row.Npc.VendorDataAvailable ? "optimization.priceScope" : "optimization.vendorsPending"), true);
            if (Button("optimization.details", "optimization.vendors"))
                OpenItemInformation(new ItemFact(row.Item.Id, row.Item.Name, row.Item.Category, row.Item.CanHq, row.Item.IconId), row.Key.IsHQ);
        }
        foreach (var location in state.RetainerInventory.DisplayOrder.Order(row.Locations, x => x.Source, x => x.Owner)
            .ThenBy(x => x.Container).ThenBy(x => x.Slot))
        {
            ImGui.TextUnformatted(LocationLabel(location) + " · " + state.FormatCount(location.Quantity));
            if (ImGui.IsItemHovered())
                StoragePositionTooltip.Show(state, location);
        }
    }
}
