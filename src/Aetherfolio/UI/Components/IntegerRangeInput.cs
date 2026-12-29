using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

internal static class IntegerRangeInput
{
    public static bool Draw(string id, string label, string lowerHint, string upperHint,
        IntegerRangeDraft draft, ref int lower, ref int upper, int minimum, int maximum)
    {
        draft.Synchronize(lower, upper);
        ImGui.PushID(id);
        try
        {
            ImGui.TextUnformatted(label);
            var separatorWidth = ImGui.CalcTextSize("–").X;
            var spacing = ImGui.GetStyle().ItemSpacing.X;
            var inputWidth = Math.Min(NumberInput.Width(maximum),
                Math.Max(1, (ImGui.GetContentRegionAvail().X - separatorWidth - spacing * 2) / 2));
            var changed = DrawEnd("###lower", lowerHint, ref draft.LowerText, inputWidth, draft,
                true, ref lower, ref upper, minimum, maximum);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("–");
            ImGui.SameLine();
            changed |= DrawEnd("###upper", upperHint, ref draft.UpperText, inputWidth, draft,
                false, ref lower, ref upper, minimum, maximum);
            return changed;
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private static bool DrawEnd(string id, string hint, ref string input, float width, IntegerRangeDraft draft,
        bool lowerEnd, ref int lower, ref int upper, int minimum, int maximum)
    {
        ImGui.SetNextItemWidth(width);
        var enter = NumberInput.Text(id, hint, ref input, maximum, ImGuiInputTextFlags.EnterReturnsTrue);
        return (enter || ImGui.IsItemDeactivatedAfterEdit())
            && draft.Commit(lowerEnd, ref lower, ref upper, minimum, maximum);
    }
}
