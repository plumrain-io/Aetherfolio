using System.Collections.Frozen;

using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private OptimizationTagSelectionStore? optimizationTagStore;
    private IReadOnlySet<Guid>? pendingOptimizationTags, persistedOptimizationTags;
    private long optimizationTagScope;
    private ulong optimizationTagOwner;

    private void CaptureOptimizationTags()
    {
        if (disposed || !CanSave || optimizationTagStore is null || optimizationTagScope != PersonalScopeRevision
            || session.ConfirmedOwner != optimizationTagOwner || !session.CanRead)
        {
            return;
        }
        var selected = OptimizationQuery.ExcludedTagIds;
        var current = Personal.TagDefinitions.Where(x => selected?.Contains(x.Id) == true)
            .Select(x => x.Id).ToFrozenSet();
        if (current.Count > OptimizationTagSelectionStore.MaximumTags)
        {
            return;
        }
        pendingOptimizationTags = current;
    }

    public void FlushOptimizationTags()
    {
        if (optimizationTagStore is null || pendingOptimizationTags is not { } tags
            || persistedOptimizationTags?.SetEquals(tags) == true)
        {
            return;
        }
        try
        {
            optimizationTagStore.Save(tags);
            persistedOptimizationTags = tags;
            Trace.Event("views.optimizationTags.saved", $"tags={tags.Count}");
        }
        catch (Exception ex)
        {
            Trace.Fault("views.optimizationTags.save", ex);
        }
    }

    private void ReleaseOptimizationTags()
    {
        ReleaseOrganizationRules();
        optimizationTagStore = null;
        pendingOptimizationTags = persistedOptimizationTags = null;
        optimizationTagScope = 0;
        optimizationTagOwner = 0;
        OptimizationQuery = OptimizationQuery with
        {
            ExcludedTagIds = null
        };
    }

    private void LoadOptimizationTags(ulong owner)
    {
        if (owner == 0 || !CanSave || !session.CanRead || session.ConfirmedOwner != owner)
        {
            return;
        }
        try
        {
            var store = partitions.OpenOptimizationTags(owner);
            var loaded = store.Load();
            var current = Personal.TagDefinitions.Where(x => loaded.TagIds.Contains(x.Id))
                .Select(x => x.Id).ToFrozenSet();
            optimizationTagStore = store;
            optimizationTagScope = PersonalScopeRevision;
            optimizationTagOwner = owner;
            pendingOptimizationTags = current;
            persistedOptimizationTags = loaded.TagIds;
            OptimizationQuery = OptimizationQuery with
            {
                ExcludedTagIds = current.Count == 0 ? null : current
            };
            Trace.Event("views.optimizationTags.loaded", $"tags={current.Count};recovered={loaded.RecoveredFromBackup}");
        }
        catch (Exception ex)
        {
            ReleaseOptimizationTags();
            Trace.Fault("views.optimizationTags.load", ex);
        }
        LoadOrganizationRules(owner);
    }
}
