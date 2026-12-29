using System.Numerics;

namespace Aetherfolio.UI;

/// <summary>Absolute ImGui coordinates; no desktop resolution, monitor enumeration or platform hooks.</summary>
internal static class ViewportBounds
{
    public static Vector2 Popup(Vector2 anchor, Vector2 anchorSize, Vector2 popupSize, Vector2 origin, Vector2 available)
    {
        var position = anchor + new Vector2(0, anchorSize.Y);
        if (position.X + popupSize.X > origin.X + available.X)
            position.X = anchor.X + anchorSize.X - popupSize.X;
        if (position.Y + popupSize.Y > origin.Y + available.Y)
            position.Y = anchor.Y - popupSize.Y;
        return Clamp(position, popupSize, origin, available);
    }

    public static Vector2 Clamp(Vector2 position, Vector2 size, Vector2 origin, Vector2 available)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
            position = origin;
        return Vector2.Clamp(position, origin, Vector2.Max(origin, origin + available - size));
    }
}
