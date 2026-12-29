namespace Aetherfolio.Core;

[Flags]
public enum InventoryActivityBlock
{
    None = 0,
    Crafting = 1,
    PreparingToCraft = 2,
    ExecutingCraftingAction = 4,
    Gathering = 8,
    ExecutingGatheringAction = 16,
    Fishing = 32
}

/// <summary>普通变动尾沿合并；持续生产时每30秒读一次快照，结束后补读。</summary>
public sealed class InventoryRefreshGate
{
    public static readonly TimeSpan ActivityInterval = TimeSpan.FromSeconds(30);
    private readonly TimeSpan quiet = TimeSpan.FromMilliseconds(650);
    private readonly TimeSpan maximum = TimeSpan.FromSeconds(3);
    private readonly TimeSpan fallback = TimeSpan.FromSeconds(2);
    private DateTimeOffset? first;
    private DateTimeOffset last;
    private DateTimeOffset? sampled;
    private DateTimeOffset? followUp;
    private DateTimeOffset? resumeAfter;
    private DateTimeOffset? activityStarted;
    public bool InitialReadPending
    {
        get; private set;
    }
    public bool Pending => first.HasValue;
    public InventoryActivityBlock Activity
    {
        get; private set;
    }
    public DateTimeOffset? ResumeAfter => resumeAfter;
    public bool Deferred => Activity != InventoryActivityBlock.None || resumeAfter.HasValue;
    public DateTimeOffset? NextActivityRefresh => Deferred && activityStarted.HasValue
        ? (sampled ?? activityStarted.Value) + ActivityInterval : null;

    public void SetActivity(DateTimeOffset now, InventoryActivityBlock activity)
    {
        if (activity != InventoryActivityBlock.None)
        {
            activityStarted ??= now;
            Activity = activity;
            resumeAfter = null;
            return;
        }
        if (Activity == InventoryActivityBlock.None)
            return;
        Activity = InventoryActivityBlock.None;
        // 制作步骤/连续采集之间的短暂状态空隙不算结束；即使事件缺席也在结束后补读。
        resumeAfter = now + TimeSpan.FromSeconds(2);
        Signal(now);
    }

    public void SetActivity(DateTimeOffset now, bool value)
    {
        SetActivity(now, value ? InventoryActivityBlock.Crafting : InventoryActivityBlock.None);
    }

    public void Signal(DateTimeOffset now)
    {
        first ??= now;
        last = now;
    }
    public bool Take(DateTimeOffset now, bool force = false)
    {
        // 初始化不解除活动抑制；会话/切区安全门禁仍由调用方先检查。
        force |= InitialReadPending;
        if (!force && Deferred)
        {
            if (Activity == InventoryActivityBlock.None && now < resumeAfter!.Value)
                return false;
            if (Activity != InventoryActivityBlock.None)
            {
                // 库存事件与动作切换不能顺延这个期限；手动读取也只重置同一采样时钟。
                if (NextActivityRefresh is not { } due || now < due)
                    return false;
                force = true;
            }
            else
            {
                resumeAfter = null;
                activityStarted = null;
            }
        }
        var changed = first.HasValue;
        if (!force && (changed ? now - last < quiet && now - first!.Value < maximum
            : sampled.HasValue && now - sampled.Value < fallback && (!followUp.HasValue || now < followUp.Value)))
            return false;
        if (changed)
            followUp = now + TimeSpan.FromSeconds(1);
        else
            followUp = null;
        first = null;
        sampled = now;
        InitialReadPending = false;
        return true;
    }
    public void Reset(bool initialize = false)
    {
        first = null;
        sampled = null;
        followUp = null;
        Activity = InventoryActivityBlock.None;
        resumeAfter = null;
        activityStarted = null;
        InitialReadPending = initialize;
    }
}
