using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private Task<ItemKnowledgeIndex>? knowledgeTask;
    private BackgroundOperationCancellation? knowledgeCancellation;
    private DateTimeOffset knowledgeLastUsed;
    public ItemKnowledgeIndex? Knowledge
    {
        get; private set;
    }
    public bool KnowledgeBusy => knowledgeTask is not null;
    public bool HasKnownVendorSource(ItemKey item)
        => ItemDetailPresentation.HasVendorSource(item, Knowledge);
    public bool KnowledgeFailed
    {
        get; private set;
    }
    public void UseKnowledge()
    {
        knowledgeLastUsed = DateTimeOffset.UtcNow;
        if (!KnowledgeFailed)
            LoadKnowledge();
    }
    private sealed record MapRequest(GameMapLocation Location, uint NpcId, long ScopeRevision);
    private MapRequest? requestedMap;
    public void RequestMap(GameMapLocation location, uint npcId)
        => Interlocked.Exchange(ref requestedMap, new(location, npcId, PersonalScopeRevision));
    public void RetryKnowledge()
    {
        if (knowledgeTask is not null)
            return;
        Knowledge = null;
        LoadKnowledge();
    }
    private void OpenRequestedMap()
    {
        if (Interlocked.Exchange(ref requestedMap, null) is not { } request || request.ScopeRevision != PersonalScopeRevision)
            return;
        ExceptionBoundary.Run("items.map.open", () =>
        {
            var attempt = MapOpenAttempt.Execute(
                GetMapOpenBlockReason,
                () => gameGui.OpenMapWithMapLink(
                    request.Location.TerritoryId,
                    request.Location.MapId,
                    new(request.Location.X, request.Location.Y, request.Location.Z)));
            if (!attempt.Opened)
            {
                NoticeKey = "info.mapUnavailable";
                Trace.Event("items.map.open", $"outcome=blocked reason={attempt.Reason} npcId={request.NpcId} mapId={request.Location.MapId}");
                return;
            }

            if (NoticeKey == "info.mapUnavailable")
                NoticeKey = null;
            Trace.Event("items.map.open", $"outcome=opened npcId={request.NpcId} mapId={request.Location.MapId}");
        }, (name, error) =>
        {
            NoticeKey = "info.mapUnavailable";
            Trace.Fault(name, error);
        });
    }

    private MapOpenBlockReason GetMapOpenBlockReason()
    {
        if (disposed)
            return MapOpenBlockReason.Disposed;
        if (updatesPaused)
            return MapOpenBlockReason.UpdatesPaused;
        if (!session.CanRead)
            return MapOpenBlockReason.SessionUnavailable;
        if (!Game.IsCompatible)
            return MapOpenBlockReason.GameIncompatible;
        if (!Game.IsRuntimeReady)
            return MapOpenBlockReason.RuntimeNotReady;
        return MapOpenBlockReason.None;
    }

    public void LoadKnowledge()
    {
        knowledgeLastUsed = DateTimeOffset.UtcNow;
        if (disposed || Knowledge is not null || knowledgeTask is not null)
            return;
        KnowledgeFailed = false;
        try
        {
            knowledgeTask = background.RunCancelable(out knowledgeCancellation, token =>
        {
            using var operation = Trace.Start("items.knowledge.read");
            try
            {
                var index = Game.ReadItemKnowledge(token);
                operation.Success($"recipes={index.RecipeCount} offers={index.OfferCount} gathering={index.GatheringSourceCount} gatheringAvailable={index.GatheringDataAvailable}; fishing={index.FishingSourceCount} fishingAvailable={index.FishingDataAvailable}; collectables={index.CollectableUseCount} collectablesAvailable={index.CollectableDataAvailable}");
                return index;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                operation.Fail(ex);
                throw;
            }
        });
        }
        catch
        {
            knowledgeCancellation = null;
            throw;
        }

    }

    private void UpdateKnowledge()
    {
        var idle = DateTimeOffset.UtcNow - knowledgeLastUsed > TimeSpan.FromSeconds(60);
        if (idle)
        {
            knowledgeCancellation?.Cancel();
            if (Knowledge is not null)
            {
                Knowledge = null;
                Trace.Event("items.knowledge.released", "reason=idle");
            }
        }
        if (knowledgeTask?.IsCompleted != true)
            return;
        var task = knowledgeTask;
        knowledgeTask = null;
        var cancelled = knowledgeCancellation?.IsCancellationRequested == true;
        knowledgeCancellation = null;
        try
        {
            var result = task.GetAwaiter().GetResult();
            // 已完成的操作可能先于本帧释放取消源，空闲时也不能重新发布旧索引。
            if (!idle && !cancelled)
                Knowledge = result;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            KnowledgeFailed = true;
            Trace.Fault("items.knowledge.accept", ex);
        }
    }

    private void DisposeKnowledge()
    {
        var cancellation = knowledgeCancellation;
        knowledgeCancellation = null;
        knowledgeTask = null;
        cancellation?.Cancel();
    }
}
