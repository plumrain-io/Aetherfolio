using System.Globalization;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>编辑指定详情 Session 的草稿；持久化继续走既有个人数据服务。</summary>
public sealed class ItemPolicyEditor(Workspace services, ItemInformationSession session)
{
    private string retain = "0";
    private long observedRetain;
    private string newTag = "";
    private bool initialized;
    private string observedTags = "";
    private HashSet<string> selectedTags = new(StringComparer.OrdinalIgnoreCase);
    private string T(string key) => services.Text.T(key);

    public void Reset()
    {
        initialized = false;
        newTag = "";
        observedTags = "";
        selectedTags.Clear();
    }

    public void Draw()
    {
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextUnformatted(T("item.policy"));
        ImGui.TextDisabled(T("item.tags"));
        if (observedTags != session.Tags)
        {
            observedTags = session.Tags;
            selectedTags = PersonalDataEditor.ParseTags(session.Tags).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        var selected = selectedTags;
        foreach (var tag in services.Personal.TagDefinitions)
        {
            ImGui.PushID(tag.Id.ToString("N"));
            try
            {
                var assigned = selected.Contains(tag.Name);
                var changed = ImGui.Checkbox("###assigned", ref assigned);
                ImGui.SameLine();
                // Keep the label clickable like Checkbox(text), but never pass the
                // user text through ImGui's label parser (where "##" is special).
                var labelClicked = TextChoice.ClickableLabel("assigned.label", tag.Name);
                if (changed || labelClicked)
                {
                    if (labelClicked)
                        assigned = !assigned;
                    if (assigned)
                        selected.Add(tag.Name);
                    else
                        selected.Remove(tag.Name);
                    session.Tags = string.Join(", ", selected);
                    observedTags = session.Tags;
                }
            }
            finally
            {
                ImGui.PopID();
            }
        }
        if (services.Personal.TagDefinitions.Count == 0)
            Theme.Wrapped(T("info.noTagsYet"), true);
        ImGui.SetNextItemWidth(Math.Max(1, ImGui.GetContentRegionAvail().X - ImGui.CalcTextSize(T("tags.create")).X - Theme.Space(28)));
        TextInput.WithHint("###information.newTag", T("tags.nameHint"), ref newTag, UserInputLimits.TagName);
        ActionFlow.Next(T("tags.create"));
        ImGui.BeginDisabled(!TagRegistry.IsValidName(newTag));
        try
        {
            using var button = Theme.Button(false);
            if (ImGui.Button(T("tags.create") + "###information.createTag") && services.CreateItemInformationTag(newTag))
                newTag = "";
        }
        finally
        {
            ImGui.EndDisabled();
        }
        ImGui.TextDisabled(T("common.note"));
        var note = session.Note;
        if (TextInput.Multiline("###information.note", ref note, UserInputLimits.ItemNote, new(-1, Theme.Space(72))))
            session.Note = note;
        var protect = session.Protected;
        if (ImGui.Checkbox(T("item.protected") + "###information.protect", ref protect))
            session.Protected = protect;
        if (!initialized || observedRetain != session.Retain)
        {
            initialized = true;
            observedRetain = session.Retain;
            retain = observedRetain.ToString(CultureInfo.InvariantCulture);
        }
        ImGui.TextDisabled(T("item.retain"));
        var savedRetain = services.Personal.Items.FirstOrDefault(x => x.Item == session.Key)?.RetainQuantity;
        var maximumRetain = PolicyQuantityInput.EditorMaximum(savedRetain);
        NumberInput.SetWidth(maximumRetain);
        if (NumberInput.Text("###information.retain", "", ref retain, maximumRetain)
            && PolicyQuantityInput.TryParseEdit(retain, savedRetain, out var quantity))
        {
            session.Retain = quantity;
            observedRetain = quantity;
        }
        var noteValid = session.Note.Length <= UserInputLimits.ItemNote
            || session.Note == services.Personal.Items.FirstOrDefault(x => x.Item == session.Key)?.Note;
        var retainValid = PolicyQuantityInput.TryParseEdit(retain, savedRetain, out _);
        session.InputValid = retainValid && noteValid;
        DrawSavedRetention();
        if (session.IsDirty(services.Personal))
            Theme.Wrapped(T("browse.unsaved"), true);
        if (!retainValid)
            Theme.Wrapped(T("ui.item.invalidRetain"), color: Theme.Warning);
        if (!noteValid)
            Theme.Wrapped(T("ui.item.invalidNote"), color: Theme.Warning);
        ImGui.BeginDisabled(!services.CanSave || !session.InputValid);
        try
        {
            using var button = Theme.Button(true);
            if (ImGui.Button(T("common.save") + "###information.save"))
                services.SavePolicy();
        }
        finally
        {
            ImGui.EndDisabled();
        }
    }

    private void DrawSavedRetention()
    {
        var profile = services.Personal.Items.FirstOrDefault(x => x.Item == session.Key);
        if (profile?.RetainQuantity is not > 0)
            return;
        var count = services.Game.Snapshot.GetCount(session.Key);
        if (count.Quality != DataQuality.Fresh || !count.Quantity.HasValue)
        {
            Theme.Wrapped(T("browse.retainUnknown"), true);
            return;
        }
        var excess = profile.IsProtected ? 0 : Math.Max(0, count.Quantity.Value - profile.RetainQuantity);
        Theme.Wrapped(services.Text.T("browse.retainSummary", new
        {
            retain = profile.RetainQuantity,
            excess
        }));
        Theme.Wrapped(T("browse.retainHint"), true);
    }
}
