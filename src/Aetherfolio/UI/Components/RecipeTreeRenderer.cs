using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

internal sealed record RecipeTreeColumn(string Heading, float Width, Func<RecipeTreeNode, string> Value);

/// <summary>普通关系树与数量/持有量表共用节点、缩进、稳定ID、提示及物品交互。</summary>
internal static class RecipeTreeRenderer
{
    public static void Draw(string id, RecipeTreeNode root, bool showOutput, bool showQuantities,
        Func<uint, string> itemName, Func<long, string> number, Func<string, object?, string> text,
        Action<RecipeTreeNode, float> itemInteraction, IReadOnlyList<RecipeTreeColumn>? columns = null,
        bool fillHeight = false, Action<RecipeTreeNode, string, Theme.TooltipTarget>? showItemTooltip = null)
    {
        // 隐藏根节点时，根级停止原因在表格外绘制，避免在未开始数据行时提交文字。
        if (!showOutput && root.Stop != RecipeTreeStop.None)
        {
            Theme.Wrapped(text(StopKey(root.Stop), null), color: Theme.Warning);
            return;
        }
        ImGui.PushID(id);
        try
        {
            var table = columns is not null;
            if (table && !ImGui.BeginTable("materials", 1 + (showQuantities ? 1 : 0) + columns!.Count,
                ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.SizingStretchProp
                    | (fillHeight ? ImGuiTableFlags.ScrollY : ImGuiTableFlags.None), fillHeight ? new(0, -1) : default))
                return;
            try
            {
                if (table)
                {
                    if (fillHeight)
                        ImGui.TableSetupScrollFreeze(0, 1);
                    ImGui.TableSetupColumn(text("ui.table.item", null), ImGuiTableColumnFlags.WidthStretch, 2.1f);
                    if (showQuantities)
                        ImGui.TableSetupColumn(text("ui.table.required", null), ImGuiTableColumnFlags.WidthFixed, Theme.Space(62));
                    foreach (var column in columns!)
                        ImGui.TableSetupColumn(column.Heading, ImGuiTableColumnFlags.WidthFixed, Theme.Space(column.Width));
                    ImGui.TableHeadersRow();
                }
                if (showOutput)
                    Row(root, true);
                else
                    Rows(root.Children);
            }
            finally
            {
                if (table)
                    ImGui.EndTable();
            }

            void Rows(IReadOnlyList<RecipeTreeNode> children)
            {
                // 同一材料可在不同分支重复出现，身份取完整树路径及配方材料槽。
                for (var i = 0; i < children.Count; i++)
                {
                    ImGui.PushID(i);
                    try
                    {
                        Row(children[i], false);
                    }
                    finally
                    {
                        ImGui.PopID();
                    }
                }
            }

            void Row(RecipeTreeNode node, bool output)
            {
                ImGui.PushID((int)node.ItemId);
                var opened = false;
                try
                {
                    if (table)
                    {
                        ImGui.TableNextRow();
                        ImGui.TableNextColumn();
                    }
                    var start = ImGui.GetCursorPos();
                    var labelStartScreenX = ImGui.GetCursorScreenPos().X + ImGui.GetTreeNodeToLabelSpacing();
                    var leaf = node.Children.Count == 0;
                    var flags = ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.OpenOnArrow
                        | (leaf ? ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen : ImGuiTreeNodeFlags.None)
                        | (output ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None);
                    opened = ImGui.TreeNodeEx("###node", flags) && !leaf;
                    // 标签用纯文本单独绘制，物品名中的##不参与ID或被截断。
                    var tooltipTarget = Theme.CaptureTooltipTarget();
                    itemInteraction(node, labelStartScreenX);
                    ImGui.SameLine();
                    ImGui.SetCursorPosX(start.X + ImGui.GetTreeNodeToLabelSpacing());
                    var label = itemName(node.ItemId);
                    if (showQuantities && !table)
                        label += " × " + Quantity(node);
                    ImGui.TextUnformatted(label);
                    if (!tooltipTarget.IsActive)
                        tooltipTarget = Theme.CaptureTooltipTarget();
                    if (tooltipTarget.IsActive)
                    {
                        var hint = itemName(node.ItemId);
                        if (node.Recipe is { } recipe)
                        {
                            hint += "\n" + text("info.recipeSummary", new
                            {
                                job = recipe.Job,
                                level = recipe.Level,
                                yield = recipe.Yield
                            });
                            if (recipe.CanHq)
                                hint += " · " + text("info.recipeHq", null);
                        }
                        if (showQuantities && node.Recipe is not null)
                            hint += "\n" + text("recipeTree.batches", new
                            {
                                count = number(node.Batches),
                                quantity = Quantity(node)
                            });
                        if (node.Stop != RecipeTreeStop.None)
                            hint += "\n" + text(StopKey(node.Stop), null);
                        if (showItemTooltip is null)
                            Theme.Tooltip(hint, target: tooltipTarget);
                        else
                            showItemTooltip(node, hint, tooltipTarget);
                    }
                    if (node.Stop != RecipeTreeStop.None)
                    {
                        ImGui.SameLine();
                        ImGui.TextColored(Theme.Warning, "(!)");
                        if (ImGui.IsItemHovered())
                            Theme.Tooltip(text(StopKey(node.Stop), null));
                    }
                    if (table)
                    {
                        if (showQuantities)
                        {
                            ImGui.TableNextColumn();
                            Number(Quantity(node));
                        }
                        foreach (var column in columns!)
                        {
                            ImGui.TableNextColumn();
                            Number(column.Value(node));
                        }
                    }
                    if (opened)
                        Rows(node.Children);
                }
                finally
                {
                    try
                    {
                        if (opened)
                            ImGui.TreePop();
                    }
                    finally
                    {
                        ImGui.PopID();
                    }
                }
            }

            string Quantity(RecipeTreeNode node) => node.Stop == RecipeTreeStop.QuantityOverflow ? text("recipeTree.quantityOverflow", null) : number(node.Quantity);
        }
        finally
        {
            ImGui.PopID();
        }
    }

    private static void Number(string value)
    {
        var width = ImGui.CalcTextSize(value).X;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Math.Max(0, ImGui.GetContentRegionAvail().X - width));
        ImGui.TextUnformatted(value);
    }
    private static string StopKey(RecipeTreeStop stop) => "recipeTree.stop." + (stop switch
    {
        RecipeTreeStop.MultipleSources => "multipleSources",
        RecipeTreeStop.Cycle => "cycle",
        RecipeTreeStop.DepthLimit => "depthLimit",
        RecipeTreeStop.NodeLimit => "nodeLimit",
        RecipeTreeStop.QuantityOverflow => "quantityOverflow",
        _ => "invalidSource"
    });
}
