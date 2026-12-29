using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class ItemInfoPanel
{
    private void DrawConsumableDetails(ItemDefinition definition, bool canHq)
    {
        if (definition.Consumable is null && definition.ConsumableDataAvailable)
            return;
        if (!Header(Label("info.consumable", "item.consumable"), ImGuiTreeNodeFlags.DefaultOpen))
            return;
        if (definition.Consumable is not { } details)
        {
            Theme.Wrapped(T("info.consumableUnavailable"), color: Theme.Warning);
            return;
        }
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("info.consumableCoverage"));
        if (canHq && details.HighQuality is null)
            Theme.Wrapped(T("info.consumableHqUnavailable"), color: Theme.Warning);
        if (details.Normal.Count == 0 && details.HighQuality is not { Count: > 0 })
        {
            Theme.Wrapped(T("info.equipment.noAttributes"), true);
            return;
        }
        if (!canHq)
        {
            foreach (var effect in details.Normal)
                DrawProperty(effect.Parameter, EffectText(effect));
            return;
        }
        if (!ImGui.BeginTable("item.consumable.effects", canHq ? 3 : 2,
            ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp))
            return;
        try
        {
            ImGui.TableSetupColumn(T("info.equipment.attribute"), ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableSetupColumn(T("info.equipment.normal"), ImGuiTableColumnFlags.WidthStretch);
            if (canHq)
                ImGui.TableSetupColumn(T("info.equipment.highQuality"), ImGuiTableColumnFlags.WidthStretch);
            ImGui.TableHeadersRow();
            foreach (var parameterId in details.Normal.Select(x => x.ParameterId)
                .Concat(details.HighQuality?.Select(x => x.ParameterId) ?? []).Distinct())
            {
                var normal = details.Normal.FirstOrDefault(x => x.ParameterId == parameterId);
                var highQuality = details.HighQuality?.FirstOrDefault(x => x.ParameterId == parameterId);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.TextUnformatted((normal ?? highQuality)!.Parameter);
                ImGui.TableNextColumn();
                Theme.Wrapped(EffectText(normal));
                if (canHq)
                {
                    ImGui.TableNextColumn();
                    Theme.Wrapped(EffectText(highQuality));
                }
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private string EffectText(ItemConsumableEffect? effect)
    {
        if (effect is null)
            return "—";
        var amount = effect.Value.ToString("+0;-0;0", state.Text.Culture);
        return effect.Relative ? T("info.consumableRelative", new
        {
            amount,
            max = effect.Maximum.ToString("N0", state.Text.Culture)
        }) : amount;
    }
}
