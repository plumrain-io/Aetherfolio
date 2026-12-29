namespace Aetherfolio.Infrastructure;

/// <summary>UI只排队；Framework消费结果。缓存/队列有界，活动取消与晚结果拒收共用同一代次。</summary>
internal sealed class RecipeOutputLookup(BackgroundWorkScope background,
    Func<uint[], CancellationToken, IReadOnlyDictionary<uint, int>> read,
    Action<Exception> failed)
{
    private const int Capacity = 256;
    private readonly Dictionary<uint, int> counts = [];
    private readonly HashSet<uint> requested = [];
    private Task<IReadOnlyDictionary<uint, int>>? task;
    private uint[] runningIds = [];
    private BackgroundOperationCancellation? cancellation;
    private DateTimeOffset lastUsed, retryAfter;
    private bool discard;
    public int CachedCount => counts.Count;
    public int PendingCount => requested.Count;

    public int? CountFor(uint itemId, DateTimeOffset now)
    {
        if (itemId == 0)
            return 0;
        lastUsed = now;
        if (counts.TryGetValue(itemId, out var count))
            return count;
        if (requested.Count < Capacity)
            requested.Add(itemId);
        return null;
    }

    public void Tick(bool idle, DateTimeOffset now)
    {
        if (!idle || now - lastUsed > TimeSpan.FromSeconds(30))
            Cancel();
        if (task?.IsCompleted == true)
        {
            var completed = task;
            task = null;
            cancellation = null;
            try
            {
                var result = completed.GetAwaiter().GetResult();
                if (!discard)
                {
                    foreach (var id in runningIds)
                    {
                        if (!result.TryGetValue(id, out var count) || count < 0)
                        {
                            retryAfter = now + TimeSpan.FromSeconds(30);
                            continue;
                        }
                        if (counts.Count >= Capacity)
                            counts.Remove(counts.Keys.First());
                        counts[id] = count;
                        requested.Remove(id);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                retryAfter = now + TimeSpan.FromSeconds(30);
                if (!discard)
                {
                    try
                    {
                        failed(error);
                    }
                    catch { /* 诊断失败不能破坏结果清理或穿透Framework边界。 */ }
                }
            }
            runningIds = [];
        }
        if (now - lastUsed > TimeSpan.FromSeconds(30))
        {
            counts.Clear();
            requested.Clear();
            return;
        }
        if (!idle || task is not null || requested.Count == 0 || now < retryAfter)
            return;
        var ids = requested.Take(32).ToArray();
        runningIds = ids;
        var operation = new BackgroundOperationCancellation();
        cancellation = operation;
        discard = false;
        try
        {
            task = background.Run(token => read(ids, token), operation.Token);
        }
        catch
        {
            cancellation = null;
            operation.Dispose();
            throw;
        }
        _ = task.ContinueWith(_ => operation.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private void Cancel()
    {
        discard = true;
        cancellation?.Cancel();
    }
    public void Reset()
    {
        Cancel();
        counts.Clear();
        requested.Clear();
        lastUsed = retryAfter = default;
    }
}
