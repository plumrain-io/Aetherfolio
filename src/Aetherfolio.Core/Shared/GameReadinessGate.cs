namespace Aetherfolio.Core;

/// <summary>切区不是登出；保留角色会话，但原生读取必须等区域和玩家状态稳定。</summary>
public sealed class GameReadinessGate
{
    private DateTimeOffset? readyAfter;
    private (uint Territory, uint Instance)? location;
    private bool transitionActive;
    public bool CanRead
    {
        get; private set;
    }
    public string Reason { get; private set; } = "session.notReady";

    public void Observe(DateTimeOffset now, bool sessionReady, bool betweenAreas, uint territory, uint instance)
    {
        if (!sessionReady || territory == 0)
        {
            Reset();
            return;
        }
        var current = (territory, instance);
        if (betweenAreas)
        {
            location = current;
            readyAfter = null;
            transitionActive = true;
            CanRead = false;
            Reason = "zone.transition";
            return;
        }
        if (transitionActive || location != current)
        {
            location = current;
            readyAfter = now + TimeSpan.FromSeconds(2);
            transitionActive = false;
            CanRead = false;
            Reason = "zone.settling";
            return;
        }
        CanRead = readyAfter.HasValue && now >= readyAfter.Value;
        Reason = CanRead ? "ready" : "zone.settling";
    }

    public void Reset()
    {
        readyAfter = null;
        location = null;
        transitionActive = false;
        CanRead = false;
        Reason = "session.notReady";
    }
}
