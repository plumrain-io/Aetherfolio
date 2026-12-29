using System.Collections.Frozen;

namespace Aetherfolio.Core;

/// <summary>只记录柜表行号。历史快照不能传入当前筛选；缺覆盖不推断为未收录。</summary>
public sealed class CabinetEvidence
{
    private readonly FrozenSet<uint> covered;
    private readonly FrozenSet<uint> stored;

    internal CabinetEvidence(FrozenSet<uint> covered, FrozenSet<uint> stored)
        => (this.covered, this.stored) = (covered, stored);

    // 当前 FFCS 只公开基础加载态。扩展区不读取未公开的状态字段，
    // 即使同区另有命中，也不能用未命中证明条目未收录。
    public bool? Contains(uint row) => !covered.Contains(row) ? null
        : stored.Contains(row) ? true : row < 1048 ? false : null;
    internal bool Same(FrozenSet<uint> scope, HashSet<uint> items) => (ReferenceEquals(covered, scope) || covered.SetEquals(scope)) && stored.SetEquals(items);
}

/// <summary>一次会话只保留一份可信结果和一份候选；两轮完整读一致才发布。调用方按会话重置。</summary>
public sealed class CabinetObservation
{
    private CabinetEvidence? pending;
    private DateTimeOffset started;
    private uint window;
    public CabinetEvidence? Current
    {
        get; private set;
    }
    public CabinetEvidence? Last
    {
        get; private set;
    }
    public DateTimeOffset? VerifiedAt
    {
        get; private set;
    }

    public void Suspend()
    {
        pending = Current = null;
        window = 0;
    }

    public void Reset()
    {
        Suspend();
        Last = null;
        VerifiedAt = null;
    }

    public void Observe(uint visibleWindow, FrozenSet<uint> scope, HashSet<uint> stored, DateTimeOffset now)
    {
        if (visibleWindow == 0 || scope.Count is 0 or > 5048 || scope.Any(row => row >= 5048) || !stored.IsSubsetOf(scope))
        {
            Suspend();
            return;
        }
        if (window != visibleWindow || now < started || now - started > TimeSpan.FromSeconds(4))
            Suspend();
        if (Current?.Same(scope, stored) == true)
        {
            VerifiedAt = started = now;
            return;
        }
        Current = null;
        if (pending?.Same(scope, stored) != true)
        {
            window = visibleWindow;
            pending = new(scope, stored.ToFrozenSet());
            started = now;
            return;
        }
        if (now - started < TimeSpan.FromMilliseconds(200))
            return;
        Last = Current = pending;
        VerifiedAt = started = now;
        pending = null;
    }
}
