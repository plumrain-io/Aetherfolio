using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    public bool SavePolicy()
    {
        if (disposed || updatesPaused || InventoryCacheResetBusy || !CanSave || store is null
            || !session.CanRead || !PolicyInputValid || SelectedItem is null
            || ItemInformation.Scope != PersonalScopeRevision)
            return false;
        var stamp = ItemInformation.Stamp;
        var destination = store;
        var tags = PersonalDataEditor.ParseTags(Tags).ToArray();
        var note = Note;
        if (note.Length > UserInputLimits.ItemNote && note != Personal.Items.FirstOrDefault(x => x.Item == stamp.Item)?.Note)
        {
            NoticeKey = "ui.item.invalidNote";
            return false;
        }
        var protect = Protected;
        var retain = Math.Max(0, Retain);
        if (retain > UserInputLimits.InventoryQuantity && retain != Personal.Items.FirstOrDefault(x => x.Item == stamp.Item)?.RetainQuantity)
        {
            NoticeKey = "ui.item.invalidRetain";
            return false;
        }
        using var operation = Trace.Start("personal.save", $"itemId={SelectedKey.ItemId} hq={SelectedKey.IsHQ}");
        try
        {
            var saved = PersonalDataEditor.SaveChanges(Personal, candidate =>
            {
                var policy = candidate.GetOrCreate(stamp.Item);
                TagRegistry.Assign(candidate, stamp.Item, tags.Select(name => candidate.TagDefinitions.Single(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)).Id));
                policy.Note = note;
                policy.IsProtected = protect;
                policy.RetainQuantity = retain;
            }, destination.Save);
            if (!ItemInformation.IsCurrent(stamp) || stamp.Scope != PersonalScopeRevision || !ReferenceEquals(store, destination))
                return false;
            Personal = saved;
            BrowseItems(false);
            NoticeKey = "common.saved";
            Recovered = false;
            operation.Success($"policies={Personal.Items.Count}");
            return true;
        }
        catch (Exception ex)
        {
            operation.Fail(ex);
            if (ItemInformation.IsCurrent(stamp) && stamp.Scope == PersonalScopeRevision)
                Fail("personal.save", ex);
            return false;
        }
    }
}
