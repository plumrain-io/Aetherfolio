namespace Aetherfolio.Core;

/// <summary>线程安全且有固定上限的事实缓存；不保留被逐出的值，不管理宿主共享缓存。</summary>
public sealed class BoundedCache<TKey, TValue>(int capacity) where TKey : notnull where TValue : class
{
    private readonly int capacity = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));
    private readonly object sync = new();
    private readonly Dictionary<TKey, TValue> values = [];
    private readonly Queue<TKey> order = new();
    public int Count
    {
        get
        {
            lock (sync)
                return values.Count;
        }
    }
    public TValue? GetOrAdd(TKey key, Func<TKey, TValue?> create)
    {
        lock (sync)
        {
            if (values.TryGetValue(key, out var cached))
                return cached;
        }
        // 工厂可能读取静态表，不在锁内调用；空结果不形成永久负缓存。
        var value = create(key);
        if (value is null)
            return null;
        lock (sync)
        {
            if (values.TryGetValue(key, out var cached))
                return cached;
            if (values.Count >= capacity)
                values.Remove(order.Dequeue());
            values.Add(key, value);
            order.Enqueue(key);
            return value;
        }
    }
    public void Clear()
    {
        lock (sync)
        {
            values.Clear();
            order.Clear();
        }
    }
}
