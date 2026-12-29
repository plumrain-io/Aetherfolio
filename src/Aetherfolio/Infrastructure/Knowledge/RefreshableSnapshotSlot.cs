namespace Aetherfolio.Infrastructure;

/// <summary>
/// 由 Framework 独占更新的有界静态快照槽。刷新保留旧值，取消不提前腾出任务槽，
/// 避免不响应取消的读取器与下一轮全表扫描并行；结果只在当前代次发布。
/// </summary>
internal sealed class RefreshableSnapshotSlot<T>(
    Func<CancellationToken, Task<T>> start,
    Action<Exception> reportFailure) : IDisposable where T : class
{
    private Task<T>? pending;
    private BackgroundOperationCancellation? cancellation;
    private long revision;
    private long pendingRevision;
    private bool enabled;
    private bool refreshRequested;
    private bool disposed;

    public T? Value
    {
        get; private set;
    }
    public bool IsBusy => pending is not null;
    public bool RefreshPending => refreshRequested;
    public bool Failed
    {
        get; private set;
    }

    public void Update(bool isEnabled, bool canBuild, bool requestRefresh = false)
    {
        if (disposed)
            return;
        if (enabled != isEnabled)
        {
            enabled = isEnabled;
            revision++;
            refreshRequested = isEnabled;
            Failed = false;
            if (!isEnabled)
            {
                Value = null;
                cancellation?.Cancel();
            }
        }
        if (enabled && requestRefresh)
        {
            revision++;
            refreshRequested = true;
            Failed = false;
            cancellation?.Cancel();
        }

        if (pending?.IsCompleted == true)
        {
            var task = pending;
            var accept = enabled && pendingRevision == revision
                && cancellation?.IsCancellationRequested != true;
            pending = null;
            cancellation?.Dispose();
            cancellation = null;
            try
            {
                var result = task.GetAwaiter().GetResult();
                if (accept)
                {
                    Value = result;
                    Failed = false;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (accept)
                    Fail(error);
            }
        }

        if (!enabled || !canBuild || !refreshRequested || pending is not null)
            return;
        refreshRequested = false;
        pendingRevision = revision;
        cancellation = new();
        try
        {
            pending = start(cancellation.Token);
        }
        catch (Exception error)
        {
            cancellation.Dispose();
            cancellation = null;
            Fail(error);
        }
    }

    private void Fail(Exception error)
    {
        Failed = true;
        // 诊断回调也不能使维护槽抛回 Framework。
        try
        {
            reportFailure(error);
        }
        catch { }
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        enabled = false;
        refreshRequested = false;
        revision++;
        Value = null;
        cancellation?.Cancel();
        if (pending is { } task && cancellation is { } operation)
        {
            // 不捕获 Workspace/slot；晚完成只观察异常并释放独立取消源。
            _ = task.ContinueWith(static (completed, state) =>
            {
                _ = completed.Exception;
                ((BackgroundOperationCancellation)state!).Dispose();
            }, operation, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        else
            cancellation?.Dispose();
        pending = null;
        cancellation = null;
    }
}
