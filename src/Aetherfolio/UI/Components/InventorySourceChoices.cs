using System.Numerics;

using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

internal static class InventorySourceChoices
{
    // 显示顺序与已保存的枚举值解耦；全部始终位于首项。
    private static readonly InventorySourceFilter[] Order = [InventorySourceFilter.All, InventorySourceFilter.Current,
        InventorySourceFilter.Equipped, InventorySourceFilter.Armory, InventorySourceFilter.Retainers, InventorySourceFilter.Saddlebags];
    public static string Key(InventorySourceFilter value) => value switch
    {
        InventorySourceFilter.Current => "storage.source.current",
        InventorySourceFilter.Equipped => "storage.source.equipped",
        InventorySourceFilter.Armory => "storage.source.armory",
        InventorySourceFilter.Retainers => "storage.source.retainers",
        InventorySourceFilter.Saddlebags => "storage.source.saddlebags",
        _ => "storage.source.all"
    };
    private static FontAwesomeIcon Icon(InventorySourceFilter value) => value switch
    {
        InventorySourceFilter.Current => FontAwesomeIcon.User,
        InventorySourceFilter.Equipped => FontAwesomeIcon.Tshirt,
        InventorySourceFilter.Armory => FontAwesomeIcon.ShieldAlt,
        InventorySourceFilter.Retainers => FontAwesomeIcon.Users,
        InventorySourceFilter.Saddlebags => FontAwesomeIcon.Horse,
        _ => FontAwesomeIcon.LayerGroup
    };
    public static bool DrawCompact(string id, InventorySourceFilter value, Func<string, string> text, out InventorySourceFilter selected,
        bool includeEquipment = true)
    {
        selected = value;
        ImGui.SetNextItemWidth(Math.Min(Theme.Space(150), Math.Max(Theme.Space(100), ImGui.GetContentRegionAvail().X)));
        if (!TextChoice.BeginCombo(id, text(Key(value))))
            return false;
        try
        {
            foreach (var option in Order)
                if ((includeEquipment || option is not (InventorySourceFilter.Equipped or InventorySourceFilter.Armory))
                    && ImGui.Selectable(text(Key(option)) + "###source." + option, value == option))
                    selected = option;
        }
        finally
        {
            ImGui.EndCombo();
        }
        return selected != value;
    }
    public static bool Draw(string id, InventorySourceFilter value, Func<string, string> text, out InventorySourceFilter selected)
    {
        selected = value;
        var size = new Vector2(Theme.Space(36));
        var gap = Theme.Space(4);
        var start = ImGui.GetCursorPosX();
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        ImGui.PushID(id);
        try
        {
            ImGui.BeginGroup();
            try
            {
                using var spacing = new StyleScope().Var(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap));
                foreach (var option in Order)
                {
                    if (option != Order[0])
                    {
                        if (ImGui.GetItemRectMax().X + gap + size.X <= right)
                            ImGui.SameLine();
                        else
                            ImGui.SetCursorPosX(start);
                    }
                    // 单选，不允许取消当前项；全部也是明确的一项，不使用多选语义。
                    using (var style = Theme.Button(false, option == selected))
                    {
                        ImGui.PushFont(UiBuilder.IconFont);
                        try
                        {
                            if (ImGui.Button(Icon(option).ToIconString() + "###source." + option, size))
                                selected = option;
                        }
                        finally
                        {
                            ImGui.PopFont();
                        }
                    }
                    if (option == selected)
                    {
                        var min = ImGui.GetItemRectMin();
                        var max = ImGui.GetItemRectMax();
                        var draw = ImGui.GetWindowDrawList();
                        var color = ImGui.GetColorU32(Theme.Accent);
                        draw.AddRect(min, max, color, Theme.Space(3), ImDrawFlags.None, Theme.Space(2));
                        draw.AddRectFilled(max - new Vector2(Theme.Space(7)), max - new Vector2(Theme.Space(3)), color);
                    }
                    if (ImGui.IsItemHovered() || ImGui.IsItemFocused())
                        Theme.Tooltip(text(Key(option)) + "\n" + text("storage.sourceHint"), allowFocused: true);
                }
            }
            finally
            {
                ImGui.EndGroup();
            }
        }
        finally
        {
            ImGui.PopID();
        }
        return selected != value;
    }
}
