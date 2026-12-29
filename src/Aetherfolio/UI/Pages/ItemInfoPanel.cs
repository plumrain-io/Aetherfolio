using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Dalamud.Plugin.Services;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>每个宿主持有一个实例。选择、布局与策略编辑属于宿主；此组件只呈现明确物品身份的托管事实。</summary>
public sealed partial class ItemInfoPanel(Workspace state, ItemInfoActions actions, ITextureProvider textures)
{
    private readonly JobFilterSelector equipmentJobs = new(textures, state.Trace);
    private readonly ItemDetailViewModel detail = new(id => state.Game.FindItem(id)?.Name);
    private WeakReference<IReadOnlyList<StorageContainer>>? locationStorage;
    private ItemKey? locationKey;
    private StorageLocation[] itemLocations = [];
    private sealed record HoldingGroup(string Source, int Owner, bool ForSale, long Quantity, StorageLocation[] Locations);
    private HoldingGroup[] holdingGroups = [];
    private InventoryOwnerOrder? locationOwnerOrder;
    private readonly Dictionary<string, bool> sections = [];
    private bool Header(string label, ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.None)
    {
        var id = label.Split("###").Last();
        var open = sections.GetValueOrDefault(id, (flags & ImGuiTreeNodeFlags.DefaultOpen) != 0);
        ImGui.SetNextItemOpen(open, ImGuiCond.Always);
        open = ImGui.CollapsingHeader(label, flags);
        sections[id] = open;
        return open;
    }
    private void DrawItemLinkButton(ItemKey item, string id)
    {
        ImGui.BeginDisabled(!state.CanPrintItemLink);
        try
        {
            if (Button("info.itemLink", id))
                state.RequestItemLink(item);
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }

    private string T(string key, object? arguments = null) => state.Text.T(key, arguments);
    private string Label(string key, string id) => T(key) + "###" + id;
    private bool Button(string key, string id)
    {
        using var style = Theme.Button(false);
        return ImGui.Button(Label(key, id));
    }
    private static void DrawAlignedNumber(string text)
    {
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(text).X));
        ImGui.TextUnformatted(text);
    }
    private void Section(string key)
    {
        ImGui.Spacing();
        ImGui.TextUnformatted(T(key));
        ImGui.Spacing();
    }
    private void NextRelatedAction(string key)
    {
        ActionFlow.Next(T(key));
    }
    public void Reset()
    {
        sections.Clear();
        knowledgeItem = 0;
        sourcePage = usePage = gatheringPage = fishingPage = collectablePage = collectableRewardPage = venturePage = 0;
        relatedRecipeTrees.Clear();
        relatedTreeKnowledge = null;
        locationKey = null;
        locationStorage = null;
        itemLocations = [];
        holdingGroups = [];
        locationOwnerOrder = null;
        equipmentJobs.ResetReadOnly();
        detail.Reset();
        gatheringInput = null;
        gatheringRows = [];
        gatheringQuery = gatheringFilter = "";
        gatheringDescending = false;
        modelProjection = null;
        modelRows = [];
        modelPage = exchangePage = 0;
    }
    public ItemKey Draw(string id, ItemFact item, ItemKey key, InventoryCount? countOverride = null)
    {
        if (key.ItemId != item.Id)
            throw new ArgumentException("Item info identity mismatch.", nameof(key));
        ImGui.PushID(id);
        try
        {
            state.UseKnowledge();
            var previousProjection = detail.ProjectionCount;
            var presentation = detail.Update(item, key, state.Knowledge, state.KnowledgeBusy, state.KnowledgeFailed, state.Text);
            if (detail.ProjectionCount != previousProjection)
                state.Trace.Event("ui.information.projection", $"itemId={item.Id};hq={key.IsHQ};revision={detail.ProjectionCount};elapsedMs={detail.LastProjectionMilliseconds:F2}");
            DrawIdentity(item, key, countOverride ?? state.Game.Snapshot.GetCount(key));
            if (!ItemDetailApplicability.IsBalance(item.Id))
                DrawItemLinkButton(key, "link");
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                Theme.Tooltip(T("info.linkHint"));
            ActionFlow.Next(T("external.menu"));
            if (Button("external.menu", "external"))
                ImGui.OpenPopup("externalReferences");
            if (ImGui.BeginPopup("externalReferences"))
            {
                try
                {
                    ItemExternalReferenceMenu.DrawEntries(state, item.Id);
                }
                finally
                {
                    ImGui.EndPopup();
                }
            }
            if (!ItemDetailApplicability.IsBalance(item.Id) && presentation.HasRecipes && actions.SearchRecipes is { } searchRecipes)
            {
                var recipeAction = presentation.RecipeSources.Count == 0 ? "detail.craftingUse"
                    : presentation.RecipeUses.Count == 0 ? "detail.craftingSource" : "info.findRelatedRecipes";
                ActionFlow.Next(T(recipeAction));
                if (Button(recipeAction, "relatedRecipes"))
                    searchRecipes(item, key);
            }
            if (presentation.AchievementReward.HasEvidence && actions.SearchAchievements is { } searchAchievements)
            {
                ActionFlow.Next(T("detail.achievementReward"));
                if (Button("detail.achievementReward", "relatedAchievements"))
                    searchAchievements(item);
            }
            if (state.NotebookAvailability(NotebookKind.Gathering, item.Id) != NotebookBlockReason.NotApplicable)
            {
                ActionFlow.Next(T("notebook.gathering"));
                NotebookActions.Button(state, NotebookKind.Gathering, item.Id);
            }
            var hq = key.IsHQ;
            if (item.CanHq)
            {
                ActionFlow.Next(T("common.hq"));
                ImGui.Checkbox(Label("common.hq", "quality"), ref hq);
            }
            // 本次绘制始终使用调用时身份；品质变化由宿主在绘制后接收，避免一帧混合两种品质的数据。
            DrawMoreInformation(item, key);
            return new(item.Id, hq);
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private uint knowledgeItem;
    private int sourcePage, usePage, gatheringPage, fishingPage, collectablePage, collectableRewardPage, venturePage;
    private const int KnowledgePageSize = 12;
    private const int RecipePreviewCount = 2;

    private void DrawMoreInformation(ItemFact item, ItemKey key)
    {
        ResetForItem(item.Id);
        if (ItemDetailApplicability.IsBalance(item.Id))
        {
            if (item.Definition?.Description is { Length: > 0 } description)
                Theme.Wrapped(description);
            return;
        }
        if (item.Definition is { } definition)
        {
            if (definition.Description.Length > 0)
                Theme.Wrapped(definition.Description);
            if (definition.Equipment is { } equipment)
                DrawEquipmentDetails(item, equipment);
            else if (definition.Search.Equippable)
                Theme.Wrapped(T("detail.equipmentUnavailable"), color: Theme.Warning);
            DrawConsumableDetails(definition, item.CanHq);
        }
        Theme.Wrapped(EquipmentEvidenceText.Cabinet(state, state.Game.CabinetFor(item.Id)), true);
        if (item.Definition?.Search.Equippable == true)
            Theme.Wrapped(EquipmentEvidenceText.Registration(state, item.Id), true);
        DrawRecipeSources(key);
        DrawVendorSummary(key);
        DrawModelMatches();
        if (state.KnowledgeBusy)
            ImGui.TextDisabled(T("info.loading"));
        if (state.KnowledgeFailed)
        {
            Theme.Wrapped(T("info.failed"), color: Theme.Warning);
            if (Button("browse.retry", "info.retry"))
                state.LoadKnowledge();
        }
        var index = state.Knowledge;
        if (index is not null)
        {
            var uses = detail.Presentation!.RecipeUses;
            if (uses.Count > 48)
            {
                DrawProperty(T("detail.craftingUse"), state.FormatCount(uses.Count));
                if (actions.SearchRecipeUses is { } searchUses && Button("detail.searchUses", "searchUses"))
                    searchUses(item, key);
            }
            else if (uses.Count > 0 && Header(T("info.uses", new
            {
                count = uses.Count
            }) + "###info.uses"))
            {
                ImGui.PushID("uses");
                try
                {
                    DrawRelatedRecipes(uses, ref usePage, key, RecipeSection.Uses);
                }
                finally
                {
                    ImGui.PopID();
                }
            }
            if (index.GatheringDataAvailable || index.Gathering(item.Id).Count > 0)
            {
                var gathering = detail.GatheringSources;
                if (gathering.Count > 0 && Header(T("info.gathering", new
                {
                    count = gathering.Count
                }) + "###info.gathering"))
                {
                    ImGui.PushID("gathering");
                    try
                    {
                        DrawGatheringSources(gathering, ref gatheringPage);
                    }
                    finally
                    {
                        ImGui.PopID();
                    }
                }
            }
            if (detail.FishMethods != ItemFishingMethod.None)
                DrawProperty(T("info.acquisition"), string.Join(" · ", new[]
                {
                    detail.FishMethods.HasFlag(ItemFishingMethod.Rod) ? T("info.fishRod") : "",
                    detail.FishMethods.HasFlag(ItemFishingMethod.Spear) ? T("info.fishSpear") : ""
                }.Where(x => x.Length > 0)));
            var fishing = index.Fishing(item.Id);
            if (fishing.Count > 0 && Header(T("info.fishing", new
            {
                count = fishing.Count
            }) + "###info.fishing"))
            {
                DrawFishingSources(fishing);
            }
            var ventures = index.Ventures(item.Id);
            if (ventures.Count > 0 && Header(T("info.ventures", new
            {
                count = ventures.Count
            }) + "###info.ventures"))
            {
                DrawVentureSources(ventures);
            }
            var collectables = index.Collectables(item.Id);
            if (collectables.Count > 0 && Header(T("info.collectables", new
            {
                count = collectables.Count
            }) + "###info.collectables"))
            {
                DrawCollectableUses(collectables, ref collectablePage, showLocations: true);
            }
            // 收藏品交付奖励不带HQ身份，不能把静态NQ兑换来源伪装成HQ来源。
            var collectableRewards = !key.IsHQ ? index.CollectableRewards(item.Id) : [];
            if (!key.IsHQ && collectableRewards.Count > 0
                && Header(T("info.collectableRewards", new
                {
                    count = collectableRewards.Count
                }) + "###info.collectableRewards"))
            {
                DrawCollectableUses(collectableRewards, ref collectableRewardPage, rewardSource: true, showLocations: true);
            }
        }
        if (Header(Label("info.owned", "info.owned"), ImGuiTreeNodeFlags.DefaultOpen))
        {
            DrawLocations(key);
        }
        if (item.Definition is { } properties)
            DrawTradeAndProperties(item, properties);
    }

    private void ResetForItem(uint itemId)
    {
        if (knowledgeItem == itemId)
            return;
        knowledgeItem = itemId;
        sourcePage = usePage = gatheringPage = fishingPage = collectablePage = collectableRewardPage = venturePage = 0;
        modelPage = exchangePage = 0;
        cachedModelPage = -1;
        modelProjection = null;
        modelRows = [];
        relatedRecipeTrees.Clear();
        equipmentJobs.ResetReadOnly();
    }
    private void DrawEquipmentDetails(ItemFact item, ItemEquipmentDetails equipment)
    {
        if (!Header(Label("info.equipment", "item.equipment"), ImGuiTreeNodeFlags.DefaultOpen))
            return;
        var slots = string.Join(" · ", equipment.Slots.Select(x => T(EquipmentSlotChoices.TextKey(x))));
        Theme.Wrapped(T("info.equipmentSlots", new
        {
            slots
        }), true);
        var jobs = equipment.JobRestriction;
        Theme.Wrapped(T("info.equipmentJobs", new
        {
            jobs = jobs.Description.Length == 0
            ? T("info.equipment.noJobData") : jobs.Description
        }));
        equipmentJobs.DrawReadOnly("item.equipment.jobs", jobs.Jobs, state.Text);
        if (!jobs.IsComplete)
            Theme.Wrapped(T("info.equipment.jobsPartial"), color: Theme.Warning);
        if (equipment.AllowedRaces.Count > 0 || equipment.AllowedGenders.Count is > 0 and < 2)
        {
            var races = equipment.AllowedRaces.Count == 0 ? T("info.equipment.allRaces")
                : string.Join(" · ", equipment.AllowedRaces.Select(x => T("info.race." + RaceKey(x))));
            var genders = equipment.AllowedGenders.Count == 0 ? T("info.equipment.allGenders")
                : string.Join(" · ", equipment.AllowedGenders.Select(x => T("info.gender." + GenderKey(x))));
            Theme.Wrapped(T("info.equipmentRace", new
            {
                races,
                genders
            }), true);
        }
        if (detail.Presentation is { } presentation)
        {
            if (item.CanHq && presentation.EquipmentMetrics.Count > 0)
                Theme.Wrapped(T("detail.basePerformance"), true);
            foreach (var metric in presentation.EquipmentMetrics)
                DrawProperty(T("detail.metric." + metric.Kind.ToString().ToLowerInvariant()), metric.Value.ToString("0.###", state.Text.Culture));
        }
        if (equipment.Attributes.Count == 0)
        {
            Theme.Wrapped(T("info.equipment.noAttributes"), true);
            return;
        }
        if (!item.CanHq)
        {
            foreach (var attribute in equipment.Attributes)
                DrawProperty(attribute.Name, attribute.Normal.ToString(state.Text.Culture));
            return;
        }
        if (!ImGui.BeginTable("item.equipment.attributes", 3,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp))
            return;
        try
        {
            ImGui.TableSetupColumn(T("info.equipment.attribute"), ImGuiTableColumnFlags.WidthStretch, 1.5f);
            ImGui.TableSetupColumn(T("info.equipment.normal"), ImGuiTableColumnFlags.WidthStretch);
            if (item.CanHq)
                ImGui.TableSetupColumn(T("info.equipment.highQuality"), ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();
            foreach (var attribute in equipment.Attributes)
            {
                ImGui.PushID("item.attribute." + attribute.Id);
                try
                {
                    ImGui.TableNextRow();
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(attribute.Name);
                    ImGui.TableNextColumn();
                    DrawAlignedNumber(attribute.Normal.ToString(state.Text.Culture));
                    if (item.CanHq)
                    {
                        ImGui.TableNextColumn();
                        DrawAlignedNumber(attribute.HighQuality.ToString(state.Text.Culture));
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
    private static string RaceKey(ItemRace race) => race switch
    {
        ItemRace.Hyur => "hyur",
        ItemRace.Elezen => "elezen",
        ItemRace.Lalafell => "lalafell",
        ItemRace.Miqote => "miqote",
        ItemRace.Roegadyn => "roegadyn",
        ItemRace.AuRa => "aura",
        ItemRace.Hrothgar => "hrothgar",
        ItemRace.Viera => "viera",
        _ => "unknown"
    };
    private static string GenderKey(ItemGender gender) => gender switch
    {
        ItemGender.Male => "male",
        ItemGender.Female => "female",
        _ => "unknown"
    };
    private string gatheringQuery = "";
    private IReadOnlyList<ItemGatheringSource>? gatheringInput;
    private ItemGatheringSource[] gatheringRows = [];
    private string gatheringFilter = "";
    private bool gatheringDescending;
    private void DrawGatheringSources(IReadOnlyList<ItemGatheringSource> sources, ref int page)
    {
        ImGui.SetNextItemWidth(Math.Max(1, ImGui.GetContentRegionAvail().X
            - ImGui.CalcTextSize("Lv. ▼").X - ImGui.GetStyle().FramePadding.X * 2 - ImGui.GetStyle().ItemSpacing.X));
        var changed = TextInput.WithHint("###gathering.filter", T("common.search"), ref gatheringQuery, UserInputLimits.SourceQuery);
        ImGui.SameLine();
        if (ImGui.SmallButton("Lv. " + (gatheringDescending ? "▼" : "▲") + "###gathering.level"))
        {
            gatheringDescending = !gatheringDescending;
            changed = true;
        }
        if (changed || !ReferenceEquals(gatheringInput, sources) || gatheringFilter != gatheringQuery)
        {
            gatheringInput = sources;
            gatheringFilter = gatheringQuery;
            var filtered = sources.Where(x => gatheringQuery.Length == 0 || (x.Node + " " + x.GatheringType + " " + x.Location?.Place)
                .Contains(gatheringQuery, StringComparison.OrdinalIgnoreCase));
            gatheringRows = (gatheringDescending ? filtered.OrderByDescending(x => x.NodeLevel) : filtered.OrderBy(x => x.NodeLevel))
                .ThenBy(x => x.Node).ThenBy(x => x.GatheringPointId).ToArray();
        }
        if (!ImGui.BeginTable("gathering.rows", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY
            | ImGuiTableFlags.ScrollX, new(0, Math.Min(Theme.Space(320), Math.Max(Theme.Space(100), ImGui.GetContentRegionAvail().Y * .75f))), Theme.Space(620)))
            return;
        try
        {
            ImGui.TableSetupColumn(T("detail.node"));
            ImGui.TableSetupColumn(T("detail.gatheringMethod"));
            ImGui.TableSetupColumn("Lv.", ImGuiTableColumnFlags.WidthFixed, Theme.Space(44));
            ImGui.TableSetupColumn("ET", ImGuiTableColumnFlags.WidthFixed, Theme.Space(130));
            ImGui.TableSetupColumn(T("detail.location"));
            ImGui.TableSetupScrollFreeze(0, 1);
            ImGui.TableHeadersRow();
            var clipper = ImGui.ImGuiListClipper();
            clipper.Begin(gatheringRows.Length, ImGui.GetFrameHeightWithSpacing());
            while (clipper.Step())
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    var source = gatheringRows[i];
                    ImGui.PushID(i);
                    try
                    {
                        ImGui.TableNextRow(ImGuiTableRowFlags.None, ImGui.GetFrameHeightWithSpacing());
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(source.Node + (source.Hidden ? " · " + T("info.gatheringHidden") : ""));
                        if (source.PerceptionRequired is { } perception && ImGui.IsItemHovered())
                            Theme.Tooltip(T("info.gatheringPerception", new
                            {
                                perception
                            }));
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(source.GatheringType);
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(source.NodeLevel + (source.Stars > 0 ? " ★" + source.Stars : ""));
                        ImGui.TableNextColumn();
                        if (source.Schedule.Kind != GatheringScheduleKind.NoTimeRestriction)
                            ImGui.TextUnformatted(GatheringScheduleText.Format(source.Schedule, state.Text));
                        ImGui.TableNextColumn();
                        if (source.Location is { } location)
                        {
                            MapLocationButton.Draw(state, location, "map", areaOnly: source.LocationKind == GatheringLocationKind.AreaReference);
                            if (source.LocationKind == GatheringLocationKind.AreaReference && ImGui.IsItemHovered())
                                Theme.Tooltip(T("detail.areaLocation"));
                        }
                        else
                            ImGui.TextDisabled(T("info.gatheringLocationUnknown"));
                    }
                    finally { ImGui.PopID(); }
                }
            clipper.End();
        }
        finally { ImGui.EndTable(); }
    }
    private void DrawVentureSources(IReadOnlyList<ItemVentureSource> sources)
    {
        if (sources.Count == 0)
        {
            Theme.Wrapped(T("info.noVentures"), true);
            return;
        }
        var start = KnowledgePagination(sources.Count, ref venturePage, "ventures");
        for (var i = start; i < Math.Min(start + KnowledgePageSize, sources.Count); i++)
        {
            var source = sources[i];
            Theme.Wrapped(T("info.ventureRequirements", new
            {
                jobs = source.ClassJobIds is [var id] ? JobFilterSelection.JobLabel(state.Text, id, source.Jobs) : source.Jobs,
                level = source.Level,
                cost = source.VentureCost,
                minutes = source.MaxMinutes
            }), color: Theme.Accent);
            if (source.RequiredItemLevel > 0)
                Theme.Wrapped(T("info.ventureItemLevel", new
                {
                    level = source.RequiredItemLevel
                }), true);
            if (source.RequiredGathering > 0)
                Theme.Wrapped(T("info.ventureGathering", new
                {
                    gathering = source.RequiredGathering
                }), true);
            Theme.Wrapped(T("info.ventureQuantities", new
            {
                quantities = string.Join(" / ", source.QuantityTiers)
            }));
            ImGui.Separator();
        }
    }
    private void DrawFishingSources(IReadOnlyList<ItemFishingSource> sources)
    {
        if (sources.Count == 0)
        {
            Theme.Wrapped(T("info.noFishing"), true);
            return;
        }
        var start = KnowledgePagination(sources.Count, ref fishingPage, "fishing");
        for (var i = start; i < Math.Min(start + KnowledgePageSize, sources.Count); i++)
        {
            var source = sources[i];
            Theme.Wrapped(source.Spot, color: Theme.Accent);
            Theme.Wrapped(T("info.fishingSpot", new
            {
                region = source.Region,
                level = source.Level
            }), true);
            ImGui.Separator();
        }
    }
    private void DrawCollectableUses(IReadOnlyList<ItemCollectableUse> uses, ref int page, bool rewardSource = false, bool showLocations = false)
    {
        if (uses.Count == 0)
        {
            Theme.Wrapped(T(rewardSource ? "info.noCollectableRewards" : "info.noCollectables"), true);
            return;
        }
        var context = rewardSource ? "collectableRewards" : "collectables";
        var start = KnowledgePagination(uses.Count, ref page, context);
        for (var i = start; i < Math.Min(start + KnowledgePageSize, uses.Count); i++)
        {
            var use = uses[i];
            ImGui.PushID(context + "." + use.ShopId + "." + use.ItemId + "." + i);
            try
            {
                Theme.Wrapped(use.Shop + (use.Group.Length > 0 ? " · " + use.Group : ""), color: Theme.Accent);
                if (rewardSource)
                {
                    ImGui.TextUnformatted(T("info.collectableInput"));
                    RelatedItem(use.ItemId, 1, "input");
                }
                Theme.Wrapped(T("info.collectableLevels", new
                {
                    min = use.MinLevel,
                    max = use.MaxLevel
                }), true);
                DrawCollectableReward(use);
                if (showLocations)
                {
                    foreach (var vendor in use.Vendors ?? [])
                    {
                        Theme.Wrapped(vendor.Npc, color: Theme.Accent);
                        if (vendor.Locations.Count == 0)
                            Theme.Wrapped(T("info.noLocation"), true);
                        for (var locationIndex = 0; locationIndex < vendor.Locations.Count; locationIndex++)
                        {
                            var location = vendor.Locations[locationIndex];
                            ImGui.PushID($"collectable.map.{vendor.NpcId}.{location.TerritoryId}.{location.MapId}."
                                + $"{BitConverter.SingleToInt32Bits(location.X)}.{BitConverter.SingleToInt32Bits(location.Z)}");
                            MapLocationButton.Draw(state, location, "map", vendor.NpcId,
                                qualifier: location.IsReference ? T("info.vendorLocationReference") : null);
                            ImGui.PopID();
                        }
                    }
                    if ((use.Vendors?.Count ?? 0) == 0)
                        Theme.Wrapped(T("info.collectableVendorUnknown"), true);
                }
                if (use.ShopQuestId != 0)
                    Theme.Wrapped(T("info.collectableShopQuest", new
                    {
                        quest = use.ShopQuest.Length > 0 ? use.ShopQuest : "#" + use.ShopQuestId
                    }), true);
                if (use.RequiredQuestId != 0)
                    Theme.Wrapped(T("info.collectableQuest", new
                    {
                        quest = use.RequiredQuest.Length > 0 ? use.RequiredQuest : "#" + use.RequiredQuestId
                    }), true);
                ImGui.Separator();
            }
            finally
            {
                ImGui.PopID();
            }
        }
    }
    private void DrawCollectableReward(ItemCollectableUse use)
    {
        if (use.Reward?.ItemId is { } itemId)
        {
            ImGui.TextUnformatted(T("info.collectableRewardItem"));
            RelatedItem(itemId, null, "reward");
        }
        else
            Theme.Wrapped(T("info.collectableRewardUnavailable"), color: Theme.Warning);
        if (!ImGui.BeginTable("tiers", 2,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp))
            return;
        try
        {
            ImGui.TableSetupColumn(T("info.collectableValue"), ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn(T("info.collectableRewardQuantity"), ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();
            Tier(use.LowCollectability, use.Reward?.LowQuantity);
            Tier(use.MidCollectability, use.Reward?.MidQuantity);
            Tier(use.HighCollectability, use.Reward?.HighQuantity);
        }
        finally
        {
            ImGui.EndTable();
        }

        void Tier(int threshold, int? quantity)
        {
            if (threshold == 0)
                return;
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            DrawAlignedNumber("≥ " + state.FormatCount(threshold));
            ImGui.TableNextColumn();
            DrawAlignedNumber(quantity is { } count ? state.FormatCount(count) : "—");
        }
    }

    private enum RecipeSection
    {
        SourcePreview, Sources, Uses
    }

    private void DrawRelatedRecipes(IReadOnlyList<ItemRecipeInfo> recipes, ref int page, ItemKey key, RecipeSection section)
    {
        if (recipes.Count == 0)
        {
            Theme.Wrapped(T("info.noRecipe"), true);
            return;
        }
        var preview = section == RecipeSection.SourcePreview;
        var start = preview ? 0 : KnowledgePagination(recipes.Count, ref page, "recipes");
        foreach (var recipe in recipes.Skip(start).Take(preview ? RecipePreviewCount : KnowledgePageSize))
        {
            ImGui.PushID((int)recipe.Id);
            try
            {
                var summary = T("info.recipeSummary", new
                {
                    job = recipe.Job,
                    level = recipe.Level,
                    yield = recipe.Yield
                });
                if (recipe.CanHq)
                    summary += " · " + T("info.recipeHq");
                if (section == RecipeSection.Uses)
                {
                    var output = state.Game.FindItem(recipe.OutputId);
                    if (TextChoice.Draw("recipe.output", output?.Name ?? "#" + recipe.OutputId, false) && output is not null)
                        actions.Inspect(output, new(recipe.OutputId));
                    var consumed = recipe.Ingredients.Where(x => x.ItemId == key.ItemId).Sum(x => x.Quantity);
                    if (consumed > 0)
                        summary += " · ×" + state.FormatCount(consumed);
                }
                Theme.Wrapped(summary, true);
                ActionFlow.Next(T("notebook.crafting"));
                NotebookActions.Button(state, NotebookKind.Crafting, recipe.OutputId, recipe.Id, "related.notebook");
                if (preview || !ImGui.TreeNode(T("detail.recipeMaterials") + "###recipe.tree"))
                    continue;
                try
                {
                    var tree = RelatedRecipeTree(recipe);
                    RecipeTreeRenderer.Draw("relationship", tree, true, true,
                        itemId => state.Game.FindItem(itemId)?.Name ?? "#" + itemId,
                        value => state.FormatCount(value), (text, args) => T(text, args), (node, labelStartScreenX) =>
                        {
                            var fact = state.Game.FindItem(node.ItemId);
                            if (fact is null)
                                return;
                            var identity = new ItemKey(node.ItemId, ReferenceEquals(node, tree) && recipe.OutputId == key.ItemId && key.IsHQ && fact.CanHq);
                            ItemNameInteraction.Draw(state, fact.Name, fact.Id, labelStartScreenX);
                            if (actions.RecipeContextMenu is { } context)
                                context(fact, identity, node.Recipe?.Id ?? 0);
                            else
                                actions.ContextMenu(fact, identity);
                        }, showItemTooltip: (node, hint, target) => ItemTooltip.Show(state, textures, state.Game.FindItem(node.ItemId), hint,
                            ReferenceEquals(node, tree) && recipe.OutputId == key.ItemId && key.IsHQ, target,
                            required: ReferenceEquals(node, tree) ? null : node.Quantity));
                }
                finally { ImGui.TreePop(); }
                ImGui.Separator();
            }
            finally
            {
                ImGui.PopID();
            }
        }
    }
    private void RelatedItem(uint id, long? quantity, string context, bool hq = false)
    {
        ImGui.PushID(context + "." + id);
        try
        {
            var item = state.Game.FindItem(id);
            ImGui.TextWrapped((item?.Name ?? "#" + id) + (hq ? " · HQ" : "")
                + (quantity is { } count ? " × " + state.FormatCount(count) : ""));
            if (item is not null)
            {
                ItemNameInteraction.Draw(state, item.Name, item.Id);
                if (ImGui.IsItemHovered())
                    ItemTooltip.Show(state, textures, item, item.Name, hq);
                actions.ContextMenu(item, new(id, hq));
                NextRelatedAction("info.inspect");
                if (Button("info.inspect", "inspect"))
                    actions.Inspect(item, new(id, hq));
                NextRelatedAction("info.itemLink");
                DrawItemLinkButton(new(id, hq), "link");
            }
        }
        finally
        {
            ImGui.PopID();
        }
    }
    private int KnowledgePagination(int count, ref int page, string context)
    {
        if (count <= KnowledgePageSize)
        {
            page = 0;
            return 0;
        }
        var pages = Math.Max(1, (count + KnowledgePageSize - 1) / KnowledgePageSize);
        page = Math.Clamp(page, 0, pages - 1);
        ImGui.PushID(context);
        try
        {
            ImGui.BeginDisabled(page == 0);
            try
            {
                if (Button("browse.previous", "previous"))
                    page--;
            }
            finally
            {
                ImGui.EndDisabled();
            }
            ImGui.SameLine();
            ImGui.TextUnformatted(T("info.page", new
            {
                count,
                page = page + 1,
                pages
            }));
            ImGui.SameLine();
            ImGui.BeginDisabled(page == pages - 1);
            try
            {
                if (Button("browse.next", "next"))
                    page++;
            }
            finally
            {
                ImGui.EndDisabled();
            }
        }
        finally
        {
            ImGui.PopID();
        }
        return page * KnowledgePageSize;
    }

    private WeakReference<ItemKnowledgeIndex>? relatedTreeKnowledge;
    private readonly Dictionary<uint, RecipeTreeNode> relatedRecipeTrees = [];
    private RecipeTreeNode RelatedRecipeTree(ItemRecipeInfo recipe)
    {
        var knowledge = state.Knowledge;
        if (relatedTreeKnowledge?.TryGetTarget(out var previous) != true || !ReferenceEquals(previous, knowledge))
        {
            relatedTreeKnowledge = knowledge is null ? null : new(knowledge);
            relatedRecipeTrees.Clear();
        }
        if (relatedRecipeTrees.TryGetValue(recipe.Id, out var tree))
            return tree;
        // 只缓存当前少量详情，不能随翻页无限保存展开的关系图。
        if (relatedRecipeTrees.Count >= KnowledgePageSize * 2)
            relatedRecipeTrees.Clear();
        tree = RecipeTreeModel.Build(recipe, id => knowledge?.Sources(id) ?? []);
        relatedRecipeTrees[recipe.Id] = tree;
        state.Trace.Event("ui.recipeTree.built", $"kind=knowledge;recipeId={recipe.Id}");
        return tree;
    }

    private void DrawLocations(ItemKey key)
    {
        if (locationKey != key || locationStorage?.TryGetTarget(out var previousStorage) != true
            || !ReferenceEquals(previousStorage, state.Storage) || !ReferenceEquals(locationOwnerOrder, state.RetainerInventory.DisplayOrder))
        {
            locationKey = key;
            locationStorage = new(state.Storage);
            itemLocations = state.Storage.SelectMany(x => x.Locations).Where(x => x.Item == key).ToArray();
            locationOwnerOrder = state.RetainerInventory.DisplayOrder;
            holdingGroups = locationOwnerOrder.Order(itemLocations.GroupBy(x => (x.Source, x.Owner, ForSale: x.Container == RetainerMarketSnapshot.ContainerId))
                .Select(x => new HoldingGroup(x.Key.Source, x.Key.Owner, x.Key.ForSale, x.Sum(y => y.Quantity), x.ToArray())),
                x => x.Source, x => x.Owner).ToArray();
        }
        var locations = itemLocations;
        if (locations.Length == 0)
        {
            Theme.Wrapped(T("browse.noLocation"), true);
            return;
        }
        foreach (var group in holdingGroups)
        {
            ImGui.PushID($"{group.Source}.{group.Owner}.{group.ForSale}");
            try
            {
                var owner = StorageLabels.SourceOwner(state, group.Source, group.Owner);
                var title = (group.ForSale ? T("storage.retainerMarketOwner", new
                {
                    owner
                }) : owner)
                    + " · " + (group.Locations.Any(x => x.IsMarketEstimate) ? "≈" : "") + state.FormatCount(group.Quantity);
                if (!ImGui.TreeNode(title + "###holding"))
                    continue;
                try
                {
                    foreach (var location in group.Locations)
                    {
                        ImGui.PushID($"{location.Container}.{location.Slot}");
                        try
                        {
                            var label = StorageLabels.Location(state, location) + " · " + state.FormatCount(location.Quantity);
                            if (actions.Locate is { } locate && StorageMatchNavigator.CanLocate(location))
                            {
                                using var style = Theme.Button(false);
                                if (TextChoice.Button("locate", label))
                                    locate(location);
                            }
                            else
                                Theme.Wrapped(label, true);
                            if (ImGui.IsItemHovered())
                                StoragePositionTooltip.Show(state, location);
                            if (EquipmentEvidenceText.Marks(state, location) is { } marks)
                                Theme.Wrapped(marks, color: Theme.Warning);
                        }
                        finally
                        {
                            ImGui.PopID();
                        }
                    }
                }
                finally
                {
                    ImGui.TreePop();
                }
            }
            finally
            {
                ImGui.PopID();
            }
        }
    }
}

public sealed record ItemInfoActions(Action<ItemFact, ItemKey> Inspect,
    Action<ItemFact, ItemKey> ContextMenu, Action<StorageLocation>? Locate = null,
    Action<ItemFact, ItemKey, uint>? RecipeContextMenu = null,
    Action<ItemFact, ItemKey>? SearchRecipes = null,
    Action<ItemFact>? SearchAchievements = null,
    Action<ItemKey>? OpenSources = null,
    Action<ItemFact, ItemKey>? SearchRecipeUses = null);
