namespace Aetherfolio.Core;

public enum CollectableRewardKind
{
    Scrip, Item
}

/// <summary>静态每次交付奖励。货币枚举未核实时保留数量，ItemId为null；不包含经验推算。</summary>
public sealed record ItemCollectableReward(CollectableRewardKind Kind, uint? ItemId,
    int LowQuantity, int MidQuantity, int HighQuantity)
{
    public bool IsValid => Enum.IsDefined(Kind) && ItemId != 0
        && LowQuantity >= 0 && MidQuantity >= 0 && HighQuantity >= 0;
}
