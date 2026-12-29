namespace Aetherfolio.Core;

/// <summary>角色会话身份独立于库存扫描成败；外层据此清空跨角色目标并暂停未就绪读取。</summary>
public sealed class CharacterSessionTracker
{
    private bool wasLoggedIn;
    public ulong? ConfirmedOwner
    {
        get; private set;
    }
    public bool CanRead
    {
        get; private set;
    }

    public bool Observe(bool loggedIn, bool playerLoaded, ulong contentId)
    {
        var couldRead = CanRead;
        CanRead = loggedIn && playerLoaded && contentId != 0;
        if (!loggedIn)
        {
            var reset = wasLoggedIn || ConfirmedOwner.HasValue;
            wasLoggedIn = false;
            ConfirmedOwner = null;
            if (reset)
            {
                CoreTrace.Information(4000, "session.reset; reason=logout");
            }
            return reset;
        }
        if (!wasLoggedIn && !CanRead)
        {
            CoreTrace.Verbose(4001, "session.awaitingPlayer");
        }
        wasLoggedIn = true;
        // 加载切换期间的零值或暂存身份都不是新角色证据，保留最后一次已确认身份。
        if (!CanRead)
        {
            if (couldRead)
            {
                CoreTrace.Verbose(4001, "session.readingPaused");
            }
            return false;
        }
        if (ConfirmedOwner == contentId)
        {
            if (!couldRead)
            {
                CoreTrace.Verbose(4002, "session.readingResumed");
            }
            return false;
        }
        var changed = ConfirmedOwner.HasValue;
        ConfirmedOwner = contentId;
        CoreTrace.Information(
            4000,
            $"session.reset; reason={(changed ? "ownerChanged" : "firstConfirmedOwner")}");
        return true;
    }
}
