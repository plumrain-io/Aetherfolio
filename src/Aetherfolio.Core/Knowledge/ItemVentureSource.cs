namespace Aetherfolio.Core;

/// <summary>目标探险的静态定义，不代表当前雇员资格、解锁或实际产量；不承诺HQ。</summary>
public sealed record ItemVentureSource(uint TaskId, uint ItemId, string Jobs, int Level,
    int VentureCost, int MaxMinutes, int RequiredItemLevel, int RequiredGathering,
    IReadOnlyList<int> QuantityTiers)
{
    public RetainerVentureStat QuantityStat
    {
        get; init;
    }
    public IReadOnlyList<RetainerVentureTier> YieldTiers { get; init; } = [];
    public IReadOnlyList<uint> ClassJobIds { get; init; } = [];
    public bool JobRequirementsKnown
    {
        get; init;
    }
    public bool IsValid => TaskId > 0 && ItemId > 0 && !string.IsNullOrWhiteSpace(Jobs)
        && Level > 0 && VentureCost > 0 && MaxMinutes > 0 && RequiredItemLevel >= 0 && RequiredGathering >= 0
        && QuantityTiers.Count is > 0 and <= 5 && QuantityTiers.All(x => x > 0)
        && QuantityTiers.SequenceEqual(QuantityTiers.Order())
        && Enum.IsDefined(QuantityStat)
        && (YieldTiers.Count == 0 || QuantityStat != RetainerVentureStat.Unknown && YieldTiers.Count == QuantityTiers.Count
            && YieldTiers[0].Minimum == 0 && YieldTiers.All(x => x.Minimum >= 0)
            && YieldTiers.Select(x => x.Minimum).SequenceEqual(YieldTiers.Select(x => x.Minimum).Order())
            && YieldTiers.Select(x => x.Quantity).SequenceEqual(QuantityTiers));
}

/// <summary>只判断已经核实的职业和等级；装备、解锁及产量档位仍由游戏判定。</summary>
public static class RetainerVentureCatalog
{
    public static bool MatchesProfession(ItemVentureSource task, RetainerProfession profession)
        => profession.IsValid && task.JobRequirementsKnown
            && task.ClassJobIds.Contains(profession.ClassJobId) && task.Level <= profession.Level;

    public static IReadOnlyList<ItemVentureSource> ForProfession(IEnumerable<ItemVentureSource> tasks,
        RetainerProfession? profession) => Array.AsReadOnly(tasks
        .Where(x => profession is null || MatchesProfession(x, profession))
        .OrderBy(x => x.Level).ThenBy(x => x.ItemId).ThenBy(x => x.TaskId).ToArray());

    /// <summary>所有符合最低职业等级要求的静态任务；不推断装备、解锁、属性门槛或实际可派遣状态。</summary>
    public static IReadOnlyList<ItemVentureSource> ForRetainer(IEnumerable<ItemVentureSource> tasks,
        RetainerProfession? profession)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        if (profession is null || !profession.IsValid)
            return [];
        return ForProfession(tasks, profession);
    }
}
