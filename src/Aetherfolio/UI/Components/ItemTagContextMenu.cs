using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>目录、库存格子和独立检索共用的角色标签菜单。</summary>
internal static class ItemTagContextMenu
{
    private static string T(Workspace state, string key) => state.Text.T(key);

    public static void Draw(Workspace state, ItemKey item, ref string newTagName, Action<Guid> filterByTag)
        => Draw(state, [item], ref newTagName, filterByTag);

    /// <summary>用于目录合并行：标签仍按NQ/HQ身份分别分配，不影响标签过滤范围。</summary>
    public static void DrawQualities(Workspace state, uint itemId, ref string newTagName, Action<Guid> filterByTag)
        => Draw(state, [new ItemKey(itemId), new ItemKey(itemId, true)], ref newTagName, filterByTag);

    private static void Draw(Workspace state, IReadOnlyList<ItemKey> assignableItems,
        ref string newTagName, Action<Guid> filterByTag)
    {
        if (assignableItems.Count == 0)
            return;
        var canEdit = state.CanEditPersonalData;
        var tags = state.Personal.TagDefinitions.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        // 编辑子菜单只分配标签；有导航行为的“按标签筛选”独立列在外层。
        if (ImGui.BeginMenu(T(state, "tags.context.assign")))
        {
            try
            {
                if (assignableItems.Count == 1)
                {
                    DrawAssignments(state, assignableItems[0], tags, canEdit, ref newTagName);
                }
                else
                {
                    foreach (var item in assignableItems)
                    {
                        ImGui.PushID(item.IsHQ ? "hq" : "nq");
                        try
                        {
                            var label = T(state, item.IsHQ ? "info.equipment.highQuality" : "info.equipment.normal");
                            if (ImGui.BeginMenu(label))
                            {
                                try
                                {
                                    DrawAssignments(state, item, tags, canEdit, ref newTagName);
                                }
                                finally
                                {
                                    ImGui.EndMenu();
                                }
                            }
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
                ImGui.EndMenu();
            }
        }

        if (ImGui.BeginMenu(T(state, "tags.context.filter"), tags.Length > 0))
        {
            try
            {
                foreach (var tag in tags)
                {
                    ImGui.PushID(tag.Id.ToString("N"));
                    try
                    {
                        DrawNamedItem(tag.Name, "filter", false, enabled: true, () =>
                        {
                            filterByTag(tag.Id);
                            return true;
                        });
                    }
                    finally
                    {
                        ImGui.PopID();
                    }
                }
            }
            finally
            {
                ImGui.EndMenu();
            }
        }
    }

    private static void DrawAssignments(Workspace state, ItemKey item, IReadOnlyList<TagDefinition> tags,
        bool canEdit, ref string newTagName)
    {
        var assigned = state.Personal.Items.FirstOrDefault(x => x.Item == item)?.Tags
            .ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in tags)
        {
            ImGui.PushID(tag.Id.ToString("N"));
            try
            {
                var isAssigned = assigned.Contains(tag.Name);
                DrawNamedItem(tag.Name, "assign", isAssigned, canEdit,
                    () => state.SetItemTag(item, tag.Id, !isAssigned), closeOnSuccess: false);
            }
            finally
            {
                ImGui.PopID();
            }
        }

        ImGui.Separator();
        ImGui.TextUnformatted(T(state, "tags.context.newName"));
        ImGui.SetNextItemWidth(Theme.Space(174));
        TextInput.WithHint("###item.context.newTag." + (item.IsHQ ? "hq" : "nq"), T(state, "tags.nameHint"), ref newTagName, UserInputLimits.TagName);
        ImGui.SameLine();
        ImGui.BeginDisabled(!canEdit || !TagRegistry.IsValidName(newTagName));
        try
        {
            if (ImGui.Button(T(state, "tags.context.create") + "###item.context.create." + (item.IsHQ ? "hq" : "nq"))
                && state.CreateAndAssignItemTag(item, newTagName))
            {
                newTagName = "";
                ImGui.CloseCurrentPopup();
            }
        }
        finally
        {
            ImGui.EndDisabled();
        }

        if (!canEdit)
            ImGui.TextDisabled(T(state, state.PolicyDirty ? "browse.resolveDraftFirst" : "tags.context.readOnly"));
    }

    private static void DrawNamedItem(string name, string id, bool selected, bool enabled, Func<bool> action,
        bool closeOnSuccess = true)
    {
        ImGui.BeginDisabled(!enabled);
        try
        {
            var flags = closeOnSuccess ? ImGuiSelectableFlags.None : ImGuiSelectableFlags.DontClosePopups;
            var activated = TextChoice.Draw("tag." + id, name, selected, flags, showCheckmark: true);
            if (activated && action() && closeOnSuccess)
                ImGui.CloseCurrentPopup();
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }
}
