namespace Aetherfolio.Infrastructure;

/// <summary>库存缓存共用单写入者。按文件合并最新不可变快照，旧角色写入不访问新会话状态。</summary>
internal sealed class InventoryCacheWriter<T>(DiagnosticTrace trace, string operation) : IDisposable where T : class
{
    private sealed record Job(string Path, T Snapshot, Action<T> Save);
    private readonly object sync = new();
    private readonly Dictionary<string, Job> pending = [];
    private readonly HashSet<string> failed = [];
    private Task writer = Task.CompletedTask;
    private bool running;
    private DateTimeOffset lastAttempt;

    public T? Find(string path)
    {
        lock (sync)
            return pending.GetValueOrDefault(path)?.Snapshot;
    }
    public bool HasFailed(string path)
    {
        lock (sync)
            return failed.Contains(path);
    }
    public bool IsPending(string path)
    {
        lock (sync)
            return pending.ContainsKey(path);
    }
    // 清理取消尚未开始的旧值；已执行的写入由文件代次门禁拒绝在清理后复活。
    public void Discard(string path)
    {
        lock (sync)
        {
            pending.Remove(path);
            failed.Remove(path);
        }
    }
    public void Put(string path, T snapshot, Action<T> save)
    {
        lock (sync)
        {
            pending[path] = new(path, snapshot, save);
            if (!running && (!failed.Contains(path) || DateTimeOffset.UtcNow - lastAttempt >= TimeSpan.FromSeconds(10)))
                Start();
        }
    }
    public void Tick(DateTimeOffset now)
    {
        lock (sync)
            if (pending.Count > 0 && !running && now - lastAttempt >= TimeSpan.FromSeconds(10))
                Start();
    }
    private void Start()
    {
        running = true;
        lastAttempt = DateTimeOffset.UtcNow;
        writer = Task.Run(WritePending);
    }
    private void WritePending()
    {
        var attempted = new HashSet<string>();
        while (true)
        {
            Job job;
            lock (sync)
            {
                var next = pending.Values.FirstOrDefault(x => !attempted.Contains(x.Path));
                if (next is null)
                {
                    running = false;
                    return;
                }
                job = next;
            }
            try
            {
                job.Save(job.Snapshot);
                lock (sync)
                {
                    if (pending.TryGetValue(job.Path, out var latest) && ReferenceEquals(latest, job))
                        pending.Remove(job.Path);
                    failed.Remove(job.Path);
                }
                trace.Event(operation + ".saved");
            }
            catch (Exception ex)
            {
                bool firstFailure;
                lock (sync)
                {
                    if (!pending.TryGetValue(job.Path, out var latest) || !ReferenceEquals(latest, job))
                        continue;
                    firstFailure = failed.Add(job.Path);
                }
                attempted.Add(job.Path);
                if (firstFailure)
                    trace.Fault(operation + ".save", ex);
            }
        }
    }
    public void Dispose()
    {
        // 不阻塞宿主卸载；写入仅持有托管快照及文件操作，不保留游戏服务或原生指针。
        try
        {
            writer.Wait(TimeSpan.FromMilliseconds(100));
        }
        catch (Exception ex)
        {
            trace.Fault(operation + ".dispose", ex);
        }
    }
}
