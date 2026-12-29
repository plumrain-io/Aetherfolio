namespace Aetherfolio.Core;

/// <summary>静态穿戴限制，不表示当前角色已解锁、等级足够或实际可以装备。</summary>
public readonly record struct ItemWearableJob(uint ClassJobId, string Name);

public sealed record ItemJobRestriction(uint CategoryId, string Description,
    IReadOnlyList<ItemWearableJob> Jobs, bool IsComplete)
{
    public static ItemJobRestriction Unknown { get; } = new(0, "", Array.Empty<ItemWearableJob>(), false);
}
