using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class ItemInfoPanel
{
    private readonly HashSet<uint> failedIcons = [];
    private int modelPage, cachedModelPage = -1, exchangePage;
    private ItemDetailPresentation? modelProjection;
    private ItemFact[] modelRows = [];

    private void DrawIdentity(ItemFact item, ItemKey key, InventoryCount count)
    {
        if (!ImGui.BeginTable("identity", 2, ImGuiTableFlags.SizingStretchProp))
            return;
        try
        {
            ImGui.TableSetupColumn("###icon", ImGuiTableColumnFlags.WidthFixed, Theme.Space(52));
            ImGui.TableSetupColumn("###identity", ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableNextColumn();
            var position = ImGui.GetCursorScreenPos();
            var size = new Vector2(Theme.Space(48));
            ImGui.Dummy(size);
            if (item.IconId != 0 && !failedIcons.Contains(item.IconId))
            {
                try
                {
                    if (textures.TryGetFromGameIcon(new GameIconLookup(item.IconId, key.IsHQ), out var shared)
                        && shared.TryGetWrap(out var wrap, out _))
                        ImGui.GetWindowDrawList().AddImage(wrap.Handle, position, position + size);
                }
                catch (Exception ex)
                {
                    failedIcons.Add(item.IconId);
                    state.Trace.Fault("ui.information.icon", ex);
                }
            }
            ImGui.TableNextColumn();
            Theme.Wrapped(item.Name, color: Theme.Accent);
            ItemNameInteraction.Draw(state, item.Name, item.Id);
            actions.ContextMenu(item, key);
            var definition = item.Definition;
            var category = definition?.NativeCategory?.Name ?? item.Category;
            var subtitle = category + (item.CanHq ? key.IsHQ ? " · HQ" : " · NQ" : "");
            if (definition?.Search is { Equippable: true } search)
                subtitle += " · " + T("detail.equipmentLevel", new
                {
                    level = search.EquipLevel,
                    ilvl = search.ItemLevel
                });
            Theme.Wrapped(subtitle, true);
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("item.identity", new
                {
                    id = item.Id,
                    quality = key.IsHQ ? "HQ" : "NQ"
                }));
            if (ItemDetailApplicability.IsBalance(item.Id))
            {
                ImGui.TextDisabled(T("detail.balanceUnknown"));
                return;
            }
            Theme.Pill(T("inventory.count", new
            {
                count = state.FormatCount(count.Quantity)
            }),
                count.Quality == DataQuality.Fresh ? Theme.Success : count.Quality == DataQuality.Stale ? Theme.Warning : Theme.Muted);
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("storage.scopeIsolation"));
            if (definition?.Search is { Tradable: false })
            {
                ActionFlow.Next(T("detail.untradable"));
                Theme.Pill(T("detail.untradable"), Theme.Muted);
            }
            if (definition?.Search is { Unique: true })
            {
                ActionFlow.Next(T("detail.unique"));
                Theme.Pill(T("detail.unique"), Theme.Muted);
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private static void DrawProperty(string label, string value) => ItemPropertyRow.Draw(label, value);

    private void DrawTradeAndProperties(ItemFact item, ItemDefinition definition)
    {
        if (!Header(Label("detail.properties", "properties")))
            return;
        DrawProperty(T("detail.stack"), definition.StackSize.ToString(state.Text.Culture));
        // PriceMid是原始参考值。金币买价在下方已确认商品关系中展示。
        DrawProperty(T("detail.npcSell"), definition.NpcSellPrice > 0
            ? definition.NpcSellPrice.ToString("N0", state.Text.Culture) + " " + T("detail.gil")
            : T("detail.npcSellUnavailable"));
        if (definition.Search.DyeCount > 0)
            DrawProperty(T("detail.dyeSlots"), definition.Search.DyeCount.ToString(state.Text.Culture));
        if (definition.Series is { } series)
            DrawProperty(T("detail.series"), series.Name);
        if (definition.Equipment is { } equipment)
        {
            if (equipment.RepairMaterial.Length > 0)
                DrawProperty(T("detail.repair"), equipment.RepairMaterial);
            if (definition.Search.Desynthesizable && equipment.DesynthesisJob.Length > 0)
                DrawProperty(T("detail.desynthesis"), equipment.DesynthesisJob);
            if (equipment.MateriaSlots > 0)
                DrawProperty(T("detail.materia"), equipment.MateriaSlots.ToString(state.Text.Culture)
                    + (equipment.AllowsAdvancedMelding ? " · " + T("detail.advancedMelding") : ""));
        }
        if (state.Knowledge?.IntroductionPatch(item.Id) is { } patch)
        {
            DrawProperty(T("detail.patch"), patch.ToString());
            if (ImGui.IsItemHovered())
                Theme.Tooltip(T("info.introductionPatchMeaning"));
        }
    }

    private void DrawRecipeSources(ItemKey key)
    {
        if (detail.Presentation is not { RecipeSources.Count: > 0 } presentation)
            return;
        var sources = presentation.RecipeSources;
        ImGui.Separator();
        var title = T("info.sources", new
        {
            count = sources.Count
        });
        // 少量来源直接显示摘要与材料树入口，不再套一层折叠。
        var section = RecipeSection.Sources;
        if (sources.Count <= RecipePreviewCount)
            ImGui.TextColored(Theme.Accent, title);
        else if (!Header(title + "###info.sources"))
            section = RecipeSection.SourcePreview;
        ImGui.PushID("sources");
        try
        {
            DrawRelatedRecipes(sources, ref sourcePage, key, section);
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private void DrawVendorSummary(ItemKey key)
    {
        if (detail.Presentation is not { } presentation)
            return;
        if (presentation.HasVendorSources)
        {
            ImGui.Separator();
            ImGui.TextColored(Theme.Accent, T("detail.purchaseSources"));
            // 简单金币商品直接给出NPC及价格；复杂条件/多成本保持独立来源表。
            foreach (var offer in detail.VendorPreview)
            {
                Theme.Wrapped(offer.Npc + " · " + offer.Cost
                    + (offer.Quantity != 1 ? " → ×" + offer.Quantity : ""));
                if (offer.Conditional)
                    Theme.Wrapped(T("info.vendorConditionRequired"), color: Theme.Warning);
            }
            if (actions.OpenSources is { } open)
                if (Button("info.findVendorLocations", "vendorLocations"))
                    open(key);
        }
        if (presentation.ExchangeUse.Count > 48)
            DrawProperty(T("detail.exchangeSummary"), state.FormatCount(presentation.ExchangeUse.Count));
        else if (presentation.ExchangeUses.Count > 0 && Header(T("detail.exchangeUses", new
        {
            count = presentation.ExchangeUses.Count
        })))
        {
            var start = KnowledgePagination(presentation.ExchangeUses.Count, ref exchangePage, "exchangeUses");
            foreach (var offer in presentation.ExchangeUses.Skip(start).Take(KnowledgePageSize))
            {
                Theme.Wrapped(offer.Npc + " · " + offer.Shop, true);
                foreach (var receive in offer.Receives)
                {
                    var target = state.Game.FindItem(receive.Item.ItemId);
                    if (target is null)
                        continue;
                    if (ImGui.Selectable(target.Name + (receive.Item.IsHQ ? " HQ" : "") + " ×" + receive.Quantity
                        + "###exchange." + offer.NpcId + "." + offer.ShopId + "." + receive.Item))
                        actions.Inspect(target, receive.Item);
                }
            }
        }
    }

    private void DrawModelMatches()
    {
        if (detail.Presentation is not { ModelMatches.Count: > 0 } presentation
            || !Header(T("detail.modelMatches", new
            {
                count = presentation.ModelMatches.Count
            })))
            return;
        Theme.Wrapped(T("detail.modelMatchesHint"), true);
        var start = KnowledgePagination(presentation.ModelMatches.Count, ref modelPage, "modelMatches");
        if (!ReferenceEquals(modelProjection, presentation) || cachedModelPage != modelPage)
        {
            modelProjection = presentation;
            cachedModelPage = modelPage;
            // 只解析当前一页；不因打开详情读取整份物品目录。
            modelRows = presentation.ModelMatches.Skip(start).Take(KnowledgePageSize)
                .Select(state.Game.FindItem).OfType<ItemFact>().ToArray();
        }
        foreach (var candidate in modelRows)
        {
            if (ImGui.Selectable(candidate.Name + "###model." + candidate.Id))
                actions.Inspect(candidate, new(candidate.Id));
            if (candidate.Definition is { } definition)
            {
                Theme.Wrapped(definition.Search.Jobs + " · " + T("detail.equipmentLevel",
                    new
                    {
                        level = definition.Search.EquipLevel,
                        ilvl = definition.Search.ItemLevel
                    })
                    + " · " + T("detail.dyeSlots") + " " + definition.Search.DyeCount, true);
            }
        }
    }

}
