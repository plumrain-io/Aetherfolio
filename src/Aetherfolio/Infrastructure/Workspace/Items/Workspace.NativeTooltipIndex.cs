using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private RefreshableSnapshotSlot<IngredientPatchIndex>? nativeTooltipIngredientPatchSlot;
    private int nativeTooltipIngredientPatchRefreshRequested;
    internal IngredientPatchIndex? TooltipIngredientPatchIndex => nativeTooltipIngredientPatchSlot?.Value;

    public bool IngredientPatchIndexBusy => nativeTooltipIngredientPatchSlot?.IsBusy == true;
    public bool IngredientPatchIndexRefreshPending => Volatile.Read(ref nativeTooltipIngredientPatchRefreshRequested) != 0
        || nativeTooltipIngredientPatchSlot?.RefreshPending == true;
    public bool IngredientPatchIndexFailed => nativeTooltipIngredientPatchSlot?.Failed == true;
    public bool IngredientPatchIndexReady => TooltipIngredientPatchIndex is not null;

    /// <summary>外部只安排刷新；静态扫描及结果替换由 Framework 维护，不受 Hover 时机影响。</summary>
    public void RequestIngredientPatchIndexRefresh()
        => Interlocked.Exchange(ref nativeTooltipIngredientPatchRefreshRequested, 1);

    private void UpdateNativeTooltipIngredientPatchIndex(bool canBuild)
    {
        var enabled = !disposed && ShowIngredientPatchTooltip.Value;
        var refresh = Interlocked.Exchange(ref nativeTooltipIngredientPatchRefreshRequested, 0) != 0;
        if (!enabled && nativeTooltipIngredientPatchSlot is null)
            return;
        nativeTooltipIngredientPatchSlot ??= new(
            token => background.Run(ReadNativeTooltipIngredientPatchIndex, token),
            error => Trace.Fault("items.nativeTooltip.patchIndex", error));
        canBuild &= !updatesPaused && session.CanRead && Game.IsRuntimeReady;
        nativeTooltipIngredientPatchSlot.Update(enabled, canBuild, refresh);
        if (!enabled && nativeTooltipPatchIndex is not null)
            ClearNativeItemTooltipSnapshot();
    }

    private IngredientPatchIndex ReadNativeTooltipIngredientPatchIndex(CancellationToken token)
    {
        using var operation = Trace.Start("items.nativeTooltip.patchIndexRead");
        try
        {
            var result = Game.ReadIngredientPatchIndex(token);
            operation.Success($"edges={result.EdgeCount}");
            return result;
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
    }

    private void ReleaseNativeTooltipIngredientPatchIndex()
    {
        Interlocked.Exchange(ref nativeTooltipIngredientPatchRefreshRequested, 0);
        nativeTooltipIngredientPatchSlot?.Dispose();
        ClearNativeItemTooltipSnapshot();
    }
}
