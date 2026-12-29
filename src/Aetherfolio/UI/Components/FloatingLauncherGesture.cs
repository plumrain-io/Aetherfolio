using System.Numerics;

namespace Aetherfolio.UI;

/// <summary>拖动一旦跨过阈值就不能在松开时触发打开，即使鼠标又回到按下位置。</summary>
internal sealed class FloatingLauncherGesture
{
    private Vector2 start;
    private bool pressed, dragged;
    public void Press(Vector2 position)
    {
        start = position;
        pressed = true;
        dragged = false;
    }
    public bool Move(Vector2 position, float threshold)
    {
        if (pressed && Vector2.DistanceSquared(start, position) >= threshold * threshold)
            dragged = true;
        return pressed && dragged;
    }
    public bool Release(bool hovered)
    {
        var click = pressed && !dragged && hovered;
        Reset();
        return click;
    }
    public void Reset()
    {
        pressed = dragged = false;
    }
}
