using Aetherfolio.Core;
using Aetherfolio.Game;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>目录决定可展开的分区；当前结果、职业和进度不反过来裁掉候选。</summary>
internal sealed class RecipeNotebookPicker
{
    private static readonly string[] Keys = ["goals.notebook.general", "goals.notebook.all",
        "goals.notebook.levelBased", "goals.notebook.special", "goals.notebook.master"];
    private sealed record Group(RecipeSpecialSection First, RecipeSpecialSection[] Divisions);
    private Group[] groups = [];

    public void SetSections(IEnumerable<RecipeSpecialSection?> sections)
    {
        groups = sections.OfType<RecipeSpecialSection>().DistinctBy(x => x.Key)
            .OrderBy(x => x.Order).ThenBy(x => x.Key.DivisionId)
            .GroupBy(x => x.Key.CategoryId)
            .Select(g => new Group(g.First(), g.Where(x => x.Key.DivisionId.HasValue).ToArray())).ToArray();
    }

    private static string Category(TextLocalizer text, RecipeSpecialSection section)
        => section.Key == RecipeSpecialSection.Cosmic.Key ? text.T("goals.notebook.cosmic") : section.Category;

    internal string Preview(TextLocalizer text, RecipeNotebookFilter notebook, RecipeSpecialFilter? section)
    {
        if (notebook != RecipeNotebookFilter.Special || section is not { } key)
            return text.T(Keys[(int)notebook]);
        foreach (var group in groups)
        {
            if (group.First.Key.CategoryId != key.CategoryId)
                continue;
            var category = Category(text, group.First);
            if (key.DivisionId is null)
                return category;
            foreach (var division in group.Divisions)
                if (division.Key == key)
                    return category + " / " + division.Division;
        }
        // 若客户端更新移除了已保存分区，不把原来的窄查询静默放宽为全部特殊配方。
        return text.T("goals.notebook.special") + " / " + text.T("common.unknown");
    }

    public bool Draw(TextLocalizer text, ref int notebook, ref RecipeSpecialFilter? section)
    {
        ImGui.TextUnformatted(text.T("goals.notebook"));
        ImGui.SetNextItemWidth(-1);
        var preview = Preview(text, (RecipeNotebookFilter)notebook, section);
        ImGui.SetNextWindowSizeConstraints(new(Theme.Space(260), 0), new(float.MaxValue, ImGui.GetTextLineHeightWithSpacing() * 16));
        if (!TextChoice.BeginCombo("goals.notebook.filter", preview))
        {
            if (ImGui.IsItemHovered())
                Theme.Tooltip(preview + "\n" + text.T("goals.notebookHint"));
            return false;
        }
        try
        {
            ImGui.PushID("goals.notebook.filter");
            try
            {
                var selected = DrawOptions(text, (RecipeNotebookFilter)notebook, section);
                if (selected is not { } next)
                    return false;
                ImGui.CloseCurrentPopup();
                var changed = (int)next.Notebook != notebook || next.Section != section;
                notebook = (int)next.Notebook;
                section = next.Section;
                return changed;
            }
            finally { ImGui.PopID(); }
        }
        finally { ImGui.EndCombo(); }
    }

    internal (RecipeNotebookFilter Notebook, RecipeSpecialFilter? Section)? DrawOptions(
        TextLocalizer text, RecipeNotebookFilter current, RecipeSpecialFilter? section)
    {
        for (var i = 0; i < Keys.Length; i++)
        {
            var filter = (RecipeNotebookFilter)i;
            var special = filter == RecipeNotebookFilter.Special;
            var branch = special && groups.Length > 0;
            var active = current == filter;
            var open = Node(text.T(Keys[i]), Keys[i], branch, active && section is null,
                active && section.HasValue, out var clicked);
            try
            {
                if (clicked)
                    return (filter, null);
                if (open && DrawGroups(text, section) is { } selected)
                    return (filter, selected);
            }
            finally
            {
                if (open)
                    ImGui.TreePop();
            }
        }
        return null;
    }

    private RecipeSpecialFilter? DrawGroups(TextLocalizer text, RecipeSpecialFilter? section)
    {
        foreach (var group in groups)
        {
            var key = new RecipeSpecialFilter(group.First.Key.CategoryId);
            var open = Node(Category(text, group.First), "category." + key.CategoryId, group.Divisions.Length > 0,
                key == section, section?.CategoryId == key.CategoryId && section?.DivisionId != null, out var clicked);
            try
            {
                if (clicked)
                    return key;
                if (!open)
                    continue;
                foreach (var child in group.Divisions)
                {
                    Node(child.Division, "division." + child.Key.DivisionId, false, section == child.Key, false, out clicked);
                    if (clicked)
                        return child.Key;
                }
            }
            finally
            {
                if (open)
                    ImGui.TreePop();
            }
        }
        return null;
    }

    // 与产出物类型相同：箭头不改条件，点击名称或 Enter/Space 可选整组。
    private static bool Node(string name, string id, bool branch, bool selected, bool reveal, out bool clicked)
    {
        var flags = ImGuiTreeNodeFlags.SpanAvailWidth | (branch ? ImGuiTreeNodeFlags.OpenOnArrow
            : ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen);
        if (selected)
            flags |= ImGuiTreeNodeFlags.Selected;
        if (branch && reveal && ImGui.IsWindowAppearing())
            ImGui.SetNextItemOpen(true, ImGuiCond.Always);
        var open = ImGui.TreeNodeEx(name + "###" + id, flags);
        clicked = (ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen()) || (ImGui.IsItemFocused()
            && (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || ImGui.IsKeyPressed(ImGuiKey.Space, false)));
        return branch && open;
    }
}
