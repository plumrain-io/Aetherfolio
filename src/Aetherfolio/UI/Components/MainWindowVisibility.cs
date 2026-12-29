namespace Aetherfolio.UI;

/// <summary>只记录窗口可见状态，不持有页面数据；折叠窗不会进入内容绘制。</summary>
internal sealed class MainWindowVisibility
{
    private bool contentVisible;
    private bool revealRequested;
    public bool ContentVisible => contentVisible;

    public bool ShouldClose(bool isOpen) => isOpen && (contentVisible || revealRequested);
    public void Reveal() => revealRequested = true;
    public bool BeginDraw()
    {
        contentVisible = false;
        var reveal = revealRequested;
        revealRequested = false;
        return reveal;
    }
    public void ContentDrawn() => contentVisible = true;
    public void Close()
    {
        contentVisible = revealRequested = false;
    }
}
