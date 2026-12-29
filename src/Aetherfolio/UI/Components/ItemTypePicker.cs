using System.Numerics;

using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>物品及配方产出物共用分类树。调用方持有选择；组件只缓存当前候选的分组。</summary>
internal sealed class ItemTypePicker
{
    private static readonly string[] GroupKeys = ["browse.all", "category.group.weapons", "category.group.tools",
        "category.group.armor", "category.group.accessories", "category.group.consumables", "category.group.materials", "category.group.other"];
    private IReadOnlyList<GameItemCategory>? observedCategories;
    private (int Key, GameItemCategory[] Categories)[] groups = [];

    public bool DrawCompact(string id, string heading, IReadOnlyList<GameItemCategory> categories,
        ref ItemTypeFilter selection, Func<string, string> text)
    {
        var preview = selection.Category.Length > 0 ? selection.Category
            : selection.Group is { } group ? text(group is >= 1 and <= 7 ? GroupKeys[group] : "category.group.other")
            : text(selection.Equippable == true ? "category.equipment" : selection.Equippable == false ? "category.nonEquipment" : "browse.all");
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(heading);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(Math.Max(1, Math.Min(Theme.Space(320), ImGui.GetContentRegionAvail().X)));
        if (!ImGui.BeginCombo("###" + id + ".picker", preview))
            return false;
        try
        {
            var visible = ImGui.BeginChild("###" + id + ".types", new(Math.Min(Theme.Space(300), ImGui.GetContentRegionAvail().X), Theme.Space(260)));
            try
            {
                var changed = visible && Draw(id, heading, categories, ref selection, text);
                if (changed)
                    ImGui.CloseCurrentPopup();
                return changed;
            }
            finally
            {
                ImGui.EndChild();
            }
        }
        finally
        {
            ImGui.EndCombo();
        }
    }

    public bool Draw(string id, string heading, IReadOnlyList<GameItemCategory> categories,
        ref ItemTypeFilter selection, Func<string, string> text)
    {
        if (!ReferenceEquals(observedCategories, categories))
        {
            groups = categories.GroupBy(x => x.MajorOrder).OrderBy(x => x.Key)
                .Select(x => (x.Key, x.DistinctBy(y => y.Id).OrderBy(y => y.MinorOrder).ThenBy(y => y.Id).ToArray())).ToArray();
            observedCategories = categories;
        }
        var before = selection;
        ImGui.PushID(id);
        try
        {
            ImGui.TextUnformatted(heading);
            var whole = selection.Group is null && selection.Category.Length == 0;
            if (Leaf(text("browse.all") + "###all", whole && selection.Equippable is null))
                selection = new();
            if (Leaf(text("category.equipment") + "###equipment", whole && selection.Equippable == true))
                selection = new(Equippable: true);
            if (Leaf(text("category.nonEquipment") + "###nonEquipment", whole && selection.Equippable == false))
                selection = new(Equippable: false);
            foreach (var group in groups)
            {
                var key = group.Key is >= 1 and <= 7 ? GroupKeys[group.Key] : "category.group.other";
                var flags = ImGuiTreeNodeFlags.SpanAvailWidth | ImGuiTreeNodeFlags.OpenOnArrow;
                if (selection.Group == group.Key && selection.Category.Length == 0)
                    flags |= ImGuiTreeNodeFlags.Selected;
                var opened = ImGui.TreeNodeEx(text(key) + "###group." + group.Key, flags);
                // 原生箭头只展开；名称或键盘Enter/Space选择整组。
                if ((ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen()) || ActivatedByKeyboard())
                    selection = new(group.Key);
                if (!opened)
                    continue;
                try
                {
                    foreach (var category in group.Categories)
                    {
                        ImGui.PushID("category." + category.Id);
                        try
                        {
                            var start = ImGui.GetCursorScreenPos();
                            var labelStart = start + new Vector2(ImGui.GetTreeNodeToLabelSpacing(), 0);
                            var right = start.X + ImGui.GetContentRegionAvail().X;
                            if (Leaf("###type", selection.Group == group.Key && selection.Category == category.Name))
                                selection = new(group.Key, category.Name);
                            var hovered = ImGui.IsItemHovered();
                            var draw = ImGui.GetWindowDrawList();
                            draw.PushClipRect(start, new(right, start.Y + ImGui.GetTextLineHeight()), true);
                            try
                            {
                                draw.AddText(labelStart, ImGui.GetColorU32(Theme.Text), category.Name);
                            }
                            finally
                            {
                                draw.PopClipRect();
                            }
                            if (hovered || ImGui.IsItemFocused())
                                Theme.Tooltip(category.Name, allowFocused: true);
                        }
                        finally
                        {
                            ImGui.PopID();
                        }
                    }
                }
                finally
                {
                    ImGui.TreePop();
                }
            }
        }
        finally
        {
            ImGui.PopID();
        }
        return selection != before;
    }

    private static bool ActivatedByKeyboard() => ImGui.IsItemFocused()
        && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.Space, false));

    private static bool Leaf(string label, bool selected)
    {
        var flags = ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen | ImGuiTreeNodeFlags.SpanAvailWidth;
        if (selected)
            flags |= ImGuiTreeNodeFlags.Selected;
        ImGui.TreeNodeEx(label, flags);
        return ImGui.IsItemClicked() || ActivatedByKeyboard();
    }

    public void Reset()
    {
        observedCategories = null;
        groups = [];
    }
}
