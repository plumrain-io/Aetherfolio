using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>物品预览只消费已发布事实；场景数量由调用者明确提供，不扫描完整库存或查询原生进度。</summary>
internal static class ItemTooltip
{
    public static void Show(Workspace state, ITextureProvider textures, ItemFact? item, string context, bool? hq = false,
        Theme.TooltipTarget? target = null, long? required = null, long? slotQuantity = null, bool slotIsCurrent = true)
    {
        if (!(target ?? Theme.CaptureTooltipTarget()).IsActive)
            return;
        if (item is null)
        {
            Theme.Tooltip(context, target: target);
            return;
        }

        var text = state.Text;
        var body = new List<string>();
        var rows = new List<Theme.TooltipRow>();
        var properties = new List<Theme.TooltipRow>();
        var prefix = item.Name + "\n";
        if (context.StartsWith(prefix, StringComparison.Ordinal))
            context = context[prefix.Length..];
        if (context != item.Name && !string.IsNullOrWhiteSpace(context))
            body.Add(context);
        var definition = item.Definition;
        var subtitle = definition?.NativeCategory?.Name ?? item.Category;
        if (item.CanHq && hq is not null)
            subtitle += hq.Value ? " · HQ" : " · NQ";
        if (definition?.Search is { Equippable: true } search)
            subtitle += " · " + text.T("detail.equipmentLevel", new
            {
                level = search.EquipLevel,
                ilvl = search.ItemLevel
            });
        if (definition?.Equipment is { } equipment)
        {
            if (equipment.JobRestriction.Description.Length > 0)
                body.Add(equipment.JobRestriction.Description);
            foreach (var metric in ItemDetailPresentation.Metrics(equipment))
                properties.Add(new(text.T("detail.metric." + metric.Kind.ToString().ToLowerInvariant()) + (hq == true ? " (NQ)" : ""), metric.Value.ToString("0.###", text.Culture)));
            foreach (var attribute in equipment.Attributes.Where(x => hq == true ? x.HighQuality != 0 : x.Normal != 0))
                properties.Add(new(attribute.Name, "+" + state.FormatCount(hq == true ? attribute.HighQuality : attribute.Normal)));
        }
        if (definition?.Consumable is { } consumable)
            foreach (var effect in (hq == true ? consumable.HighQuality : consumable.Normal) ?? [])
                properties.Add(new(effect.Parameter, effect.Relative
                    ? text.T("info.consumableRelative", new
                    {
                        amount = effect.Value.ToString("+0;-0;0", text.Culture),
                        max = effect.Maximum.ToString("N0", text.Culture)
                    })
                    : effect.Value.ToString("+0;-0;0", text.Culture)));
        if (ItemDetailApplicability.IsBalance(item.Id))
        {
            body.Clear();
            body.Add(text.T("detail.balanceUnknown"));
            Show();
            return;
        }
        var current = hq is { } quality ? state.Game.Snapshot.GetCount(new(item.Id, quality)).Quantity
            : SumKnown(state.Game.Snapshot.GetCount(new(item.Id)).Quantity, state.Game.Snapshot.GetCount(new(item.Id, true)).Quantity);
        if (required is { } needed)
        {
            // 历史背包不能作为可信可用量抵扣材料缺口。
            var trusted = state.Game.Snapshot.Quality == DataQuality.Fresh && state.Game.Snapshot.IsComplete ? current : null;
            rows.Insert(0, new(text.T("preview.missing"), state.FormatCount(trusted is { } count ? Math.Max(0, needed - count) : null), true));
            rows.Insert(0, new(text.T("preview.available"), state.FormatCount(trusted)));
            rows.Insert(0, new(text.T("preview.required"), state.FormatCount(needed)));
        }
        if (slotQuantity is not null)
            rows.Add(new(text.T("preview.slot"), state.FormatCount(slotQuantity)));
        if (slotQuantity is null || !slotIsCurrent || current != slotQuantity)
            rows.Add(new(text.T("preview.current") + (state.Game.Snapshot.Quality == DataQuality.Stale ? " · " + text.T("preview.notUpdated") : ""), state.FormatCount(current)));
        var holdings = state.ReadPreviewHoldings(item.Id);
        var known = current;
        var otherSources = 0;
        foreach (var holding in holdings.Where(x => x.Source != "current" && !x.ForSale))
        {
            if (Quantity(holding) is not { } quantity)
                continue;
            rows.Add(new(StorageLabels.SourceOwner(state, holding.Source, holding.Owner), state.FormatCount(quantity)));
            known = checked(known.GetValueOrDefault() + quantity);
            otherSources++;
        }
        if (otherSources > 0)
            rows.Insert(required is null ? 0 : 3, new(text.T("preview.knownTotal"), state.FormatCount(known), true));
        var onSale = holdings.Where(x => x.ForSale && Quantity(x).HasValue).ToArray();
        if (onSale.Length > 0)
            rows.Add(new(text.T("preview.sale"), (onSale.Any(x => x.Estimated) ? "≈" : "")
                + state.FormatCount(onSale.Sum(Quantity))));
        rows.AddRange(properties);
        var labels = state.Personal.Items.Where(x => x.Item.ItemId == item.Id && (hq is null || x.Item.IsHQ == hq))
            .SelectMany(x => x.Tags).Distinct().ToArray();
        if (labels.Length > 0)
            body.Add(text.T("info.personalTags", new
            {
                tags = string.Join(" · ", labels)
            }));
        Show();

        void Show()
        {
            var icon = default(ImTextureID);
            if (item.IconId != 0 && textures.TryGetFromGameIcon(new GameIconLookup(item.IconId, hq == true), out var shared)
                && shared.TryGetWrap(out var wrap, out _))
                icon = wrap.Handle;
            var rarity = definition?.Search.Rarity;
            var color = rarity switch
            {
                2 => new System.Numerics.Vector4(.55f, .85f, .65f, 1),
                3 => new(.45f, .7f, 1, 1),
                4 => new(.85f, .6f, 1, 1),
                _ => Theme.Accent
            };
            Theme.Tooltip(string.Join("\n", body), target: target, heading: new(item.Name, subtitle, icon, rows, color));
        }

        long? Quantity(ItemTooltipHolding holding) => hq is null ? holding.Total : hq == true ? holding.Hq : holding.Nq;
    }

    private static long? SumKnown(long? nq, long? hq) => nq is { } a && hq is { } b ? checked(a + b) : null;
}
