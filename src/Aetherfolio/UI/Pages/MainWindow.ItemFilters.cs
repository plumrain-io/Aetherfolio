using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private static readonly string[] CabinetFilterKeys = ["cabinet.all", "cabinet.eligible", "cabinet.unknown",
        "cabinet.missing", "cabinet.unverified", "cabinet.stored"];

    private bool DrawStaticItemFilters()
    {
        var regex = state.BrowseRegex;
        var changed = ImGui.Checkbox(Label("search.regex", "items.regex"), ref regex);
        state.BrowseRegex = regex;
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("search.regexHint"));
        var includeDescription = state.SearchOptions.IncludeDescription;
        ActionFlow.Next(T("search.includeDescription"), ImGui.GetFrameHeight());
        if (ImGui.Checkbox(Label("search.includeDescription", "items.includeDescription"), ref includeDescription))
        {
            state.SearchOptions = state.SearchOptions with
            {
                IncludeDescription = includeDescription
            };
            changed = true;
        }
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("search.includeDescriptionHint"));
        if (!ImGui.CollapsingHeader(Label("search.advanced", "items.staticFilters")))
            return changed;
        Theme.Wrapped(T("search.expressionHint"), true);
        if (ImGui.IsItemHovered())
            Theme.Tooltip(T("search.expressionSyntax"));
        var cabinet = (int)state.SearchOptions.Cabinet;
        ImGui.SetNextItemWidth(Theme.Space(245));
        if (ImGui.Combo("###items.cabinet", ref cabinet, CabinetFilterKeys.Select(k => T(k)).ToArray(), CabinetFilterKeys.Length))
        {
            state.SearchOptions = state.SearchOptions with
            {
                Cabinet = (CabinetFilter)cabinet
            };
            changed = true;
        }
        if (state.SearchOptions.Cabinet is CabinetFilter.Missing or CabinetFilter.Stored or CabinetFilter.Unverified)
            Theme.Wrapped(T("cabinet.filterHint"), true);
        var columns = ItemFilterColumnCount(5, state.MaximumItemFilterLevel,
            "search.minIlvl", "search.maxIlvl", "search.tradable", "search.craftable", "search.dyeable", "search.desynth");
        if (!ImGui.BeginTable("items.staticFilters.table", columns, ImGuiTableFlags.SizingStretchSame))
            return changed;
        try
        {
            var options = state.SearchOptions;
            var minIlvl = options.MinItemLevel ?? 0;
            var maxIlvl = options.MaxItemLevel ?? 0;
            var minChanged = RangeInput("search.minIlvl", "items.minIlvl", ref minIlvl, state.MaximumItemFilterLevel);
            var maxChanged = RangeInput("search.maxIlvl", "items.maxIlvl", ref maxIlvl, state.MaximumItemFilterLevel);
            if (minChanged && maxIlvl > 0 && minIlvl > maxIlvl)
                maxIlvl = minIlvl;
            if (maxChanged && maxIlvl > 0 && maxIlvl < minIlvl)
                minIlvl = maxIlvl;
            changed |= minChanged || maxChanged;
            var tradable = options.Tradable;
            var craftable = options.Craftable;
            var dyeable = options.Dyeable;
            var desynth = options.Desynthesizable;
            changed |= BoolFilter("search.tradable", "items.tradable", ref tradable);
            changed |= BoolFilter("search.craftable", "items.craftable", ref craftable);
            changed |= BoolFilter("search.dyeable", "items.dyeable", ref dyeable);
            changed |= BoolFilter("search.desynth", "items.desynth", ref desynth);
            state.SearchOptions = options with
            {
                MinItemLevel = minIlvl == 0 ? null : minIlvl,
                MaxItemLevel = maxIlvl == 0 ? null : maxIlvl,
                Tradable = tradable,
                Craftable = craftable,
                Dyeable = dyeable,
                Desynthesizable = desynth
            };
        }
        finally
        {
            ImGui.EndTable();
        }
        return DrawEquipmentItemFilters() || changed;
    }
    private bool DrawEquipmentItemFilters()
    {
        if (state.SearchOptions.Equippable != true)
            return false;
        if (!ImGui.CollapsingHeader(Label("search.equipmentFilters", "items.equipmentFilters"), ImGuiTreeNodeFlags.DefaultOpen))
            return false;
        var columns = ItemFilterColumnCount(3, state.MaximumEquipmentFilterLevel,
            "search.minLevel", "search.maxLevel", "search.minMateria", "search.maxMateria", "search.advancedMelding");
        if (!ImGui.BeginTable("items.equipmentFilters.table", columns,
            ImGuiTableFlags.SizingStretchSame))
            return false;
        var changed = false;
        try
        {
            var options = state.SearchOptions;
            var minLevel = options.MinLevel ?? 0;
            var maxLevel = options.MaxLevel ?? 0;
            var minLevelChanged = RangeInput("search.minLevel", "items.minLevel", ref minLevel, state.MaximumEquipmentFilterLevel);
            var maxLevelChanged = RangeInput("search.maxLevel", "items.maxLevel", ref maxLevel, state.MaximumEquipmentFilterLevel);
            if (minLevelChanged && maxLevel > 0 && minLevel > maxLevel)
                maxLevel = minLevel;
            if (maxLevelChanged && maxLevel > 0 && maxLevel < minLevel)
                minLevel = maxLevel;
            changed |= minLevelChanged || maxLevelChanged;
            var min = options.MinMateriaSlots;
            var max = options.MaxMateriaSlots;
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(T("search.minMateria"));
            var minChanged = OptionalNumberInput.Draw("###items.minMateria", T("browse.all"), ref min, 0, 5);
            if (minChanged && min > max)
                min = max;
            ImGui.TableNextColumn();
            ImGui.TextUnformatted(T("search.maxMateria"));
            var maxChanged = OptionalNumberInput.Draw("###items.maxMateria", T("browse.all"), ref max, 0, 5);
            if (maxChanged && max < min)
                max = min;
            changed |= minChanged || maxChanged;
            var advanced = options.AdvancedMelding;
            changed |= BoolFilter("search.advancedMelding", "items.advancedMelding", ref advanced);
            state.SearchOptions = options with
            {
                MinLevel = minLevel == 0 ? null : minLevel,
                MaxLevel = maxLevel == 0 ? null : maxLevel,
                MinMateriaSlots = min,
                MaxMateriaSlots = max,
                AdvancedMelding = advanced
            };
        }
        finally
        {
            ImGui.EndTable();
        }
        Theme.WrappedSyntax(T("search.equipmentHint"));
        return changed;
    }
    private bool RangeInput(string label, string id, ref int value, int maximum)
    {
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(T(label));
        int? optional = value == 0 ? null : value;
        var changed = OptionalNumberInput.Draw("###" + id, T("browse.all"), ref optional, 1, maximum);
        value = optional ?? 0;
        return changed;
    }

    private int ItemFilterColumnCount(int maximumColumns, int maximumValue, params string[] labels)
    {
        var minimum = NumberInput.Width(maximumValue, T("browse.all"));
        foreach (var label in labels)
            minimum = Math.Max(minimum, ImGui.CalcTextSize(T(label)).X);
        minimum += ImGui.GetStyle().CellPadding.X * 2 + ImGui.GetStyle().ItemSpacing.X;
        return Math.Clamp((int)(ImGui.GetContentRegionAvail().X / Math.Max(1, minimum)), 1, maximumColumns);
    }
    private bool BoolFilter(string label, string id, ref bool? value)
    {
        ImGui.TableNextColumn();
        var choice = value.HasValue ? value.Value ? 1 : 2 : 0;
        var changed = ChoiceFilter(label, id, ["browse.all", "common.yes", "common.no"], ref choice);
        value = choice == 0 ? null : choice == 1;
        return changed;
    }
}
