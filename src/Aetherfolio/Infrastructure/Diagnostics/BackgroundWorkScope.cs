namespace Aetherfolio.Infrastructure;

/// <summary>查询取消与完成释放可以来自不同线程；二者必须串行访问取消源。</summary>
internal sealed class BackgroundOperationCancellation : IDisposable
{
    private readonly object sync = new();
    private readonly CancellationTokenSource source = new();
    private bool disposed;
    public CancellationToken Token
    {
        get;
    }
    public bool IsCancellationRequested => Token.IsCancellationRequested;

    public BackgroundOperationCancellation() => Token = source.Token;

    public bool Cancel()
    {
        lock (sync)
        {
            if (disposed || source.IsCancellationRequested)
                return false;
            source.Cancel();
            return true;
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
                return;
            disposed = true;
            source.Dispose();
        }
    }
}

/// <summary>统一后台任务寿命；卸载先关闭入口、协作取消，再有界等待，不强杀线程。</summary>
internal sealed class BackgroundWorkScope
{
    private readonly object sync = new();
    private readonly CancellationTokenSource cancellation = new();
    private readonly HashSet<Task> pending = [];
    private bool stopped;

    public Task<T> RunCancelable<T>(out BackgroundOperationCancellation operation, Func<CancellationToken, T> work)
    {
        var cancellation = new BackgroundOperationCancellation();
        try
        {
            var task = Run(work, cancellation.Token);
            _ = task.ContinueWith(_ => cancellation.Dispose(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            operation = cancellation;
            return task;
        }
        catch
        {
            cancellation.Dispose();
            throw;
        }
    }

    public Task<T> Run<T>(Func<CancellationToken, T> work, CancellationToken operationCancellation = default)
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(stopped, this);
            var scopeToken = cancellation.Token;
            CancellationTokenSource? linked = null;
            var token = scopeToken;
            if (operationCancellation.CanBeCanceled)
            {
                linked = CancellationTokenSource.CreateLinkedTokenSource(scopeToken, operationCancellation);
                token = linked.Token;
            }
            Task<T> task;
            try
            {
                task = Task.Run(() => work(token), token);
            }
            catch
            {
                linked?.Dispose();
                throw;
            }
            pending.Add(task);
            _ = task.ContinueWith(done =>
            {
                _ = done.Exception;
                lock (sync)
                    pending.Remove(done);
                linked?.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }

    public bool Stop(TimeSpan timeout)
    {
        Task[] tasks;
        lock (sync)
        {
            if (stopped)
                return pending.Count == 0;
            stopped = true;
            tasks = pending.ToArray();
        }
        var completion = Task.WhenAll(tasks);
        try
        {
            cancellation.Cancel();
        }
        finally
        {
            // 即使取消回调抛错或等待超时，也要等全部工作结束再释放，不能在 Cancel 中途释放。
            _ = completion.ContinueWith(done =>
            {
                _ = done.Exception;
                cancellation.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        try
        {
            return completion.Wait(timeout);
        }
        catch (AggregateException)
        {
            return true;
        } // 失败/取消已完成，由原接收边界报告，卸载不再抛出。
    }
}
