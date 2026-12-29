using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

internal sealed class ItemSearchInput
{
    private ItemQueryDraft draft = new();
    public void Reset() => draft = new();
    public void Resolve(Workspace state, string query)
        => draft.Sync(query, itemId => state.Game.FindItem(itemId)?.Name, resolve: true);
    public bool Draw(Workspace state, string id, string hintKey, ref string query, float width,
        ImGuiInputTextFlags flags = ImGuiInputTextFlags.EnterReturnsTrue, string? tooltipKey = null)
    {
        draft.Sync(query, itemId => state.Game.FindItem(itemId)?.Name);
        var auxiliary = draft.ExactItemId is { } exact ? "#" + exact : "";
        var auxiliaryWidth = auxiliary.Length == 0 ? 0 : ImGui.CalcTextSize(auxiliary).X + ImGui.GetStyle().ItemSpacing.X;
        var text = draft.DisplayText;
        ImGui.SetNextItemWidth(Math.Max(1, width - auxiliaryWidth));
        var submitted = TextInput.WithHint("###" + id, state.Text.T(hintKey), ref text, UserInputLimits.SearchExpression, flags);
        var edited = ImGui.IsItemEdited();
        if (ImGui.IsItemHovered())
            Theme.Tooltip(draft.ExactItemId is { } itemId
            ? state.Text.T("search.exactItem", new
            {
                name = draft.DisplayText,
                id = itemId
            }) : state.Text.T(tooltipKey ?? "search.regexHint"));
        if (edited)
            draft.Edit(text);
        query = draft.Query;
        if (auxiliary.Length > 0)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextDisabled(auxiliary);
        }
        if (submitted)
            draft.Sync(query, itemId => state.Game.FindItem(itemId)?.Name, resolve: true);
        return submitted;
    }
}
