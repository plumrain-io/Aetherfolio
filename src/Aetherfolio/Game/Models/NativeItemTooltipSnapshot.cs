using Aetherfolio.Core;

namespace Aetherfolio.Game;

/// <summary>
/// 原生物品提示需要的最小不可变文本，不保留 Workspace、库存集合或游戏指针。
/// </summary>
public sealed record NativeItemTooltipSnapshot(ItemKey Key, string Text);

/// <summary>
/// 每个发布代次最多缓存64项最近悬停结果，生成时直接按当次物品键读取托管投影，
/// 不等待下一次 Framework 更新。可选的当前物品读取只在受检 Framework 回调中执行，
/// 结果不进入静态缓存。替换或清空源即可释放旧代次全部引用。
/// </summary>
internal sealed class NativeItemTooltipSnapshotSource(Func<ItemKey, string?> build, Func<ItemKey, string?>? readLive = null)
{
    private const int MaximumCachedItems = 64;

    private readonly Dictionary<ItemKey, LinkedListNode<CachedSnapshot>> snapshots = [];
    private readonly LinkedList<CachedSnapshot> recency = [];
    private bool liveReadFailed;

    public NativeItemTooltipSnapshot? Read(ulong hoveredItem)
    {
        if (!NativeItemTooltipIdentity.TryDecode(hoveredItem, out var key))
            return null;

        if (snapshots.TryGetValue(key, out var cached))
        {
            recency.Remove(cached);
            recency.AddFirst(cached);
            return WithLive(key, cached.Value.Snapshot);
        }

        // 先记下空结果，投影异常时也不会在每次原生重绘中重复抛错。
        var entry = recency.AddFirst(new CachedSnapshot(key, null));
        snapshots.Add(key, entry);
        if (snapshots.Count > MaximumCachedItems)
        {
            var expired = recency.Last!;
            recency.RemoveLast();
            snapshots.Remove(expired.Value.Key);
        }

        var text = build(key);
        if (text is { Length: > 4096 })
            text = text[..4096];
        var snapshot = string.IsNullOrWhiteSpace(text) ? null : new NativeItemTooltipSnapshot(key, text);
        entry.Value = new CachedSnapshot(key, snapshot);
        return WithLive(key, snapshot);
    }

    private NativeItemTooltipSnapshot? WithLive(ItemKey key, NativeItemTooltipSnapshot? snapshot)
    {
        // 仅由Framework原生回调调用；动态记录不进入64项静态文本缓存。
        // 动态读取失败不能抹掉已有的位置数量等信息。
        if (readLive is null || liveReadFailed)
            return snapshot;
        string? live;
        try
        {
            live = readLive(key);
        }
        catch
        {
            // 意外异常仅停用当前发布代次的附加读取，避免每次原生重绘重复抛错。
            // 正常的暂时不可读由读取器返回未知，不会触发此熔断。
            liveReadFailed = true;
            return snapshot;
        }
        if (string.IsNullOrWhiteSpace(live))
            return snapshot;
        var text = snapshot is null ? live : snapshot.Text + Environment.NewLine + Environment.NewLine + live;
        return new(key, text.Length > 4096 ? text[..4096] : text);
    }

    private sealed record CachedSnapshot(ItemKey Key, NativeItemTooltipSnapshot? Snapshot);
}

internal static class NativeItemTooltipIdentity
{
    public static bool TryDecode(ulong hoveredItem, out ItemKey key)
    {
        key = default;
        if (hoveredItem == 0 || hoveredItem > uint.MaxValue)
            return false;

        const uint hqOffset = 1_000_000;
        const uint collectableOffset = 500_000;
        if (hoveredItem >= hqOffset + collectableOffset)
            return false;
        if (hoveredItem >= hqOffset && hoveredItem < hqOffset + collectableOffset)
        {
            var id = (uint)(hoveredItem - hqOffset);
            if (id == 0)
                return false;
            key = new(id, true);
            return true;
        }

        // 收藏品身份与普通/HQ 身份不同，当前公共提示不把它误当作 HQ。
        if (hoveredItem >= collectableOffset && hoveredItem < hqOffset)
            return false;
        var normalId = (uint)hoveredItem;
        if (normalId == 0)
            return false;
        key = new(normalId, false);
        return true;
    }
}
