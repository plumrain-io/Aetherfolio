using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private long itemBatchScope;
    public PersonalItemBatch? ItemBatchPreview
    {
        get; private set;
    }
    public bool CanEditItemBatch => CanEditPersonalData;
    public bool ItemBatchIsCurrent => ItemBatchPreview is { } preview && itemBatchScope == PersonalScopeRevision && preview.IsCurrent(Personal);
    public void CancelItemBatch() => ItemBatchPreview = null;

    public bool PreviewItemBatch(IEnumerable<ItemKey> selected, BatchTagAction tags, IEnumerable<Guid> tagIds, BatchProtectionAction protection)
    {
        CancelItemBatch();
        if (!CanEditItemBatch || ItemsBusy || ItemBrowseFailed)
        {
            NoticeKey = "batch.unavailable";
            return false;
        }
        using var operation = Trace.Start("personal.batch.preview");
        try
        {
            var keys = selected.ToHashSet();
            var candidates = PersonalItemBatch.Candidates(ItemResults.Rows).Where(x => keys.Contains(x.Key)).ToArray();
            // 调用方只能提交当前可见页、当前匹配品质，不能夹带隐藏条目或另一品质。
            if (keys.Count == 0 || candidates.Length != keys.Count)
            {
                NoticeKey = "batch.selectionChanged";
                return false;
            }
            ItemBatchPreview = PersonalItemBatch.Preview(Personal, candidates, tags, tagIds, protection);
            itemBatchScope = PersonalScopeRevision;
            operation.Success($"selected={candidates.Length};changed={ItemBatchPreview.ChangedCount};tags={tags};protection={protection}");
            return true;
        }
        catch (Exception ex)
        {
            operation.Fail(ex);
            Fail("personal.batch.preview", ex);
            return false;
        }
    }

    public bool SaveItemBatch()
    {
        if (!CanEditItemBatch)
        {
            NoticeKey = "batch.unavailable";
            return false;
        }
        if (!ItemBatchIsCurrent)
        {
            CancelItemBatch();
            NoticeKey = "batch.expired";
            return false;
        }
        var preview = ItemBatchPreview!;
        using var operation = Trace.Start("personal.batch.save", $"selected={preview.Rows.Count};changed={preview.ChangedCount}");
        try
        {
            Personal = preview.Save(Personal, store!.Save);
            CancelItemBatch();
            LoadPolicy();
            BrowseItems(false);
            Recovered = false;
            NoticeKey = "common.saved";
            operation.Success();
            return true;
        }
        catch (Exception ex)
        {
            operation.Fail(ex);
            Fail("personal.batch.save", ex);
            return false;
        }
    }
}
