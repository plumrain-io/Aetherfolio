using System.Numerics;

using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>用同一组实际列宽安排外层页块和内层槽位。类型列为碎晶、水晶、晶簇，列内按元素排列。</summary>
internal sealed class CrystalGrid
{
    private static readonly string[] Groups = ["crystals.shards", "crystals.crystals", "crystals.clusters"];
    private static readonly string[] Elements =
        ["crystals.element.fire", "crystals.element.ice", "crystals.element.wind", "crystals.element.earth", "crystals.element.lightning", "crystals.element.water"];
    private readonly ITextLocalizer text;
    private readonly Vector2 padding;
    private readonly float elementWidth;
    private readonly float gap;
    private readonly float[] widths = new float[Groups.Length];
    public Vector2 SlotSize
    {
        get;
    }
    public float Width
    {
        get;
    }

    public CrystalGrid(ITextLocalizer text, float slotSize)
    {
        this.text = text;
        padding = ImGui.GetStyle().CellPadding;
        // 相邻列间有两侧 padding，最外侧无边框。外层布局和回流判断统一向上取整。
        gap = MathF.Ceiling(padding.X * 2);
        var quantity = ImGui.CalcTextSize(9999.ToString("N0", text.Culture)).X + 4;
        SlotSize = new(MathF.Ceiling(Math.Max(slotSize, quantity)));
        foreach (var element in Elements)
            elementWidth = Math.Max(elementWidth, ImGui.CalcTextSize(text.T(element)).X);
        Width = elementWidth;
        for (var i = 0; i < Groups.Length; i++)
        {
            widths[i] = Math.Max(SlotSize.X, ImGui.CalcTextSize(text.T(Groups[i])).X);
            Width += widths[i] + gap;
        }
    }

    public void Draw(Action<int> drawCell)
    {
        using var spacing = new StyleScope().Var(ImGuiStyleVar.CellPadding, padding);
        var available = ImGui.GetContentRegionAvail().X;
        for (var first = 0; first < Groups.Length;)
        {
            var used = elementWidth;
            var end = first;
            while (end < Groups.Length)
            {
                used += widths[end] + gap;
                if (end > first && used > available)
                    break;
                end++;
            }
            ImGui.PushID(first);
            try
            {
                DrawColumns(first, end, drawCell);
            }
            finally
            {
                ImGui.PopID();
            }
            first = end;
        }
    }

    private void DrawColumns(int first, int end, Action<int> drawCell)
    {
        if (!ImGui.BeginTable("crystal.grid", 1 + end - first, ImGuiTableFlags.SizingFixedFit | ImGuiTableFlags.NoHostExtendX))
            return;
        try
        {
            ImGui.TableSetupColumn("###element", ImGuiTableColumnFlags.WidthFixed, elementWidth);
            for (var i = first; i < end; i++)
                ImGui.TableSetupColumn(Groups[i], ImGuiTableColumnFlags.WidthFixed, widths[i]);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            for (var i = first; i < end; i++)
            {
                ImGui.TableNextColumn();
                var label = text.T(Groups[i]);
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (widths[i] - ImGui.CalcTextSize(label).X) * .5f);
                ImGui.TextDisabled(label);
            }
            for (var element = 0; element < Elements.Length; element++)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.SetCursorPosY(ImGui.GetCursorPosY() + (SlotSize.Y - ImGui.GetTextLineHeight()) * .5f);
                ImGui.TextUnformatted(text.T(Elements[element]));
                for (var i = first; i < end; i++)
                {
                    var index = i * Elements.Length + element;
                    ImGui.TableNextColumn();
                    ImGui.SetCursorPosX(ImGui.GetCursorPosX() + (widths[i] - SlotSize.X) * .5f);
                    ImGui.PushID(index);
                    try
                    {
                        drawCell(index);
                    }
                    finally
                    {
                        ImGui.PopID();
                    }
                }
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }
}
