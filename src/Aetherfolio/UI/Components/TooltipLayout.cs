using System.Numerics;

namespace Aetherfolio.UI;

internal readonly record struct TooltipBounds(Vector2 Position, Vector2 Size);
internal readonly record struct TooltipHighlight(int Start, int Length);

internal static class TooltipLayout
{
    // 所有位置使用屏幕坐标；根窗口与viewport交集防止窗口部分移出屏幕时提示一起越界。
    public static TooltipBounds Intersect(TooltipBounds root, TooltipBounds viewport, float margin)
    {
        var viewportEnd = viewport.Position + Vector2.Max(Vector2.One, viewport.Size);
        var min = Vector2.Clamp(root.Position, viewport.Position, viewportEnd - Vector2.One);
        var max = Vector2.Clamp(root.Position + root.Size, min + Vector2.One, viewportEnd);
        var inset = Vector2.Min(new Vector2(Math.Max(0, margin)), (max - min - Vector2.One) / 2);
        return new(min + inset, max - min - inset * 2);
    }

    public static TooltipBounds Place(TooltipBounds bounds, Vector2 pointer, Vector2 requestedSize, float gap)
    {
        var size = Vector2.Clamp(requestedSize, Vector2.One, Vector2.Max(Vector2.One, bounds.Size));
        var end = bounds.Position + bounds.Size;
        gap = Math.Max(0, gap);
        // 共用四角候选：优先鼠标右下，依次尝试左下、右上、左上；都放不下才选可见面积最大的方向。
        ReadOnlySpan<Vector2> candidates = [pointer + new Vector2(gap),
            pointer + new Vector2(-size.X - gap, gap), pointer + new Vector2(gap, -size.Y - gap),
            pointer - size - new Vector2(gap)];
        var position = candidates[0];
        var bestArea = -1f;
        foreach (var candidate in candidates)
        {
            if (candidate.X >= bounds.Position.X && candidate.Y >= bounds.Position.Y
                && candidate.X + size.X <= end.X && candidate.Y + size.Y <= end.Y)
                return new(candidate, size);
            var visible = Vector2.Max(Vector2.Zero, Vector2.Min(candidate + size, end) - Vector2.Max(candidate, bounds.Position));
            var area = visible.X * visible.Y;
            if (area > bestArea)
            {
                bestArea = area;
                position = candidate;
            }
        }
        position = Vector2.Clamp(position, bounds.Position, Vector2.Max(bounds.Position, end - size));
        return new(position, size);
    }
}
