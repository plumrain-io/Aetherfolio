using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

public sealed partial class MainWindow
{
    private readonly OrganizationRuleDraft ruleDraft = new();

    private string RuleTargetLabel(RuleDestination destination)
    {
        var key = state.ResolveDestination(destination);
        return state.StorageCapacity.Any(x => x.Storage == key) ? OptimizationStorageLabel(key) : T("common.unknown");
    }

    private void DrawSavedOrganizationRules()
    {
        if (state.OrganizationRuleStatus is { } status)
            Theme.Wrapped(T(status), color: status == "rules.saved" ? Theme.Text : Theme.Warning);
        if (state.OrganizationRules.Count == 0 || !ImGui.CollapsingHeader(Label("rules.savedList", "rules.list")))
            return;
        foreach (var (id, rule) in state.OrganizationRules)
        {
            ImGui.PushID(id.ToString("N"));
            try
            {
                var label = rule.Item is { } item ? (state.Game.FindItem(item.ItemId)?.Name ?? $"#{item.ItemId}") + QualityMark(item)
                    : rule.Category is { } category ? T("rules.category") + " #" + category
                    : state.Personal.TagDefinitions.FirstOrDefault(t => t.Id == rule.Tag)?.Name ?? T("common.unknown");
                var route = string.Join(" → ", rule.Destinations.OrderBy(x => x.Key).Select(x => RuleTargetLabel(x.Value)));
                ImGui.TextUnformatted($"{label} · {T("rules.priority")} {rule.Priority} · {T("rules.carry")} {rule.Carry} · {route}");
                if (state.CanEditRules && Button("checklist.remove", "rules.remove"))
                    state.RemoveOrganizationRule(id);
            }
            finally { ImGui.PopID(); }
        }
    }

    private void DrawOrganizationEditor(InventoryOrganizationEntry entry)
    {
        if (Button("rules.edit", "specify"))
        {
            ruleDraft.Open(entry, state.OrganizationRules.Values);
            ImGui.OpenPopup("specification");
        }
        ImGui.SetNextWindowSizeConstraints(new(Theme.Space(280), 0), new(Theme.Space(460), Theme.Space(510)));
        if (!ImGui.BeginPopup("specification"))
            return;
        try
        {
            if (ruleDraft.EntryId != entry.Id)
                return;
            var row = entry.Row;
            ImGui.TextUnformatted(row.Item.Name + QualityMark(row.Key));
            var limit = state.OrganizationRulesUnavailable ? null
                : row.Evidence?.BagLimit(state.OrganizationRules.Values.FirstOrDefault(r => r.Item == row.Key)?.Carry ?? 0, entry.Query.Basis);
            DrawTemporaryStore(entry, true);
            DrawTemporarySlot(entry);
            DrawTemporaryStore(entry, false);
            var total = (entry.BoundSlot is { } raw ? new[] { raw } : row.Locations).Where(l =>
                (entry.Origin == null || OptimizationStorageKey(l) == entry.Origin)
                && (state.OrganizationMode == OrganizationMode.Consolidate || l.Source == "current")
                && OptimizationStorageKey(l) != entry.Destination).Sum(l => l.Quantity);
            Theme.Wrapped(T("rules.limit", new
            {
                total,
                limit = state.FormatCount(limit)
            }), true);
            var amount = (int)Math.Min(int.MaxValue, entry.Requested ?? 0);
            if (NumberInput.DrawInt("###request", ref amount, 0, (int)Math.Min(int.MaxValue, row.Quantity)))
                entry.Specify(amount == 0 ? null : amount, entry.Destination, entry.Origin, entry.BoundSlot);
            if (entry.Requested > total)
                Theme.Wrapped(T("rules.insufficient"), color: Theme.Warning);
            ImGui.Separator();
            Theme.Wrapped(T("rules.hint"), true);
            if (!state.CanEditRules)
                return;
            var d = ruleDraft;
            if (TextChoice.BeginCombo("rules.match", d.Tag is { } tag ? state.Personal.TagDefinitions.FirstOrDefault(t => t.Id == tag)?.Name
                ?? T("common.unknown") : T(d.Category ? "rules.category" : "rules.item")))
            {
                try
                {
                    if (ImGui.Selectable(Label("rules.item", "item")))
                        d.Match(entry, state.OrganizationRules.Values);
                    if (row.Item.NativeCategory != null && ImGui.Selectable(Label("rules.category", "category")))
                        d.Match(entry, state.OrganizationRules.Values, category: true);
                    foreach (var t in state.Personal.TagDefinitions)
                        if (TextChoice.Draw("tag." + t.Id.ToString("N"), t.Name, d.Tag == t.Id))
                            d.Match(entry, state.OrganizationRules.Values, t.Id);
                }
                finally { ImGui.EndCombo(); }
            }
            ImGui.TextUnformatted(T("rules.priority"));
            NumberInput.DrawInt("###priority", ref d.Priority, 1, 999);
            if (d.Tag == null && !d.Category)
            {
                ImGui.TextUnformatted(T("rules.carry"));
                NumberInput.DrawInt("###carry", ref d.Carry, 0, 999999);
            }
            ImGui.Combo("###preference", ref d.Preference, [T("rules.order"), T("rules.group"), T("rules.moves")], 3);
            ImGui.TextUnformatted(string.Join(" → ", d.Route.Select(RuleTargetLabel)));
            if (TextChoice.BeginCombo("rules.target", T("rules.append")))
            {
                try
                {
                    foreach (var usage in state.StorageCapacity)
                    {
                        var key = usage.Storage;
                        var value = state.Destination(key);
                        if (!d.Route.Contains(value) && ImGui.Selectable(OptimizationStorageLabel(key) + "###" + key))
                            d.Route.Add(value);
                    }
                }
                finally { ImGui.EndCombo(); }
            }
            if (d.Route.Count > 0 && Button("rules.pop", "pop"))
                d.Route.RemoveAt(d.Route.Count - 1);
            if (Button("rules.save", "save"))
                state.SaveOrganizationRule(d.Build(entry));
        }
        finally { ImGui.EndPopup(); }
    }

    private void DrawTemporarySlot(InventoryOrganizationEntry entry)
    {
        if (entry.Origin is not { } source)
            return;
        if (!entry.RawSlots.Any(x => x.Store == source))
        {
            Theme.Wrapped(T("rules.noSlot"), true);
            return;
        }
        ImGui.TextUnformatted(T("rules.slot"));
        string LabelFor(StorageLocation raw) => LocationLabel(raw) + " × " + state.FormatCount(raw.Quantity);
        if (!TextChoice.BeginCombo("rules.slot", entry.BoundSlot is { } bound ? LabelFor(bound) : T("rules.auto")))
            return;
        try
        {
            if (ImGui.Selectable(Label("rules.auto", "auto")))
                entry.Specify(entry.Requested, entry.Destination, source);
            foreach (var (store, slot) in entry.RawSlots)
                if (store == source && ImGui.Selectable(LabelFor(slot) + $"###{slot.Container}.{slot.Slot}", slot == entry.BoundSlot))
                    entry.Specify(entry.Requested, entry.Destination, source, slot);
        }
        finally { ImGui.EndCombo(); }
    }

    private void DrawTemporaryStore(InventoryOrganizationEntry entry, bool from)
    {
        var selected = from ? entry.Origin : entry.Destination;
        var id = from ? "rules.from" : "rules.to";
        ImGui.TextUnformatted(T(id));
        if (!TextChoice.BeginCombo(id, selected is { } s ? OptimizationStorageLabel(s) : T("rules.auto")))
            return;
        try
        {
            void Set(InventoryStorageKey? key) => entry.Specify(entry.Requested,
                from ? entry.Destination : key, from ? key : entry.Origin, from && key != entry.Origin ? null : entry.BoundSlot);
            if (ImGui.Selectable(Label("rules.auto", "auto")))
                Set(null);
            foreach (var usage in state.StorageCapacity)
            {
                var key = usage.Storage;
                if (from && !entry.Row.Locations.Any(l => OptimizationStorageKey(l) == key))
                    continue;
                if (ImGui.Selectable(OptimizationStorageLabel(key) + "###" + key, key == selected))
                    Set(key);
            }
        }
        finally { ImGui.EndCombo(); }
    }
}
