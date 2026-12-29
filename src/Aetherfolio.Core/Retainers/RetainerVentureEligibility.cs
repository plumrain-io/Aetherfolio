namespace Aetherfolio.Core;

public enum RetainerVentureStat
{
    ItemLevel, Perception, FishingPerception, Unknown
}
public sealed record RetainerVentureTier(int Minimum, int Quantity);
public sealed record RetainerVentureAssessment(bool? GearMeetsMinimum, int? ExpectedQuantity);

/// <summary>仅比较已记录装备属性和静态门槛；不证明角色已采集、任务解锁或当前可派遣。</summary>
public static class RetainerVentureEligibility
{
    public static RetainerVentureAssessment Assess(ItemVentureSource task, RetainerProfession profession,
        RetainerEquipmentSnapshot? equipment)
    {
        if (!profession.IsValid || !task.JobRequirementsKnown)
            return new(null, null);
        if (!RetainerVentureCatalog.MatchesProfession(task, profession))
            return new(false, null);
        if (equipment is null || equipment.Profession != profession)
            return new(null, null);
        var gatheringJob = profession.ClassJobId is 16 or 17 or 18;
        var minimum = gatheringJob ? task.RequiredGathering : task.RequiredItemLevel;
        var stat = gatheringJob ? equipment.Gathering : equipment.AverageItemLevel;
        bool? meets = stat is { } value ? value >= minimum : minimum == 0 ? true : null;
        var tierStat = task.QuantityStat switch
        {
            RetainerVentureStat.ItemLevel => equipment.AverageItemLevel,
            RetainerVentureStat.Perception when profession.ClassJobId is 16 or 17 => equipment.Perception,
            RetainerVentureStat.FishingPerception when profession.ClassJobId == 18 => equipment.Perception,
            _ => null
        };
        if (meets != true || tierStat is null || task.YieldTiers.Count == 0)
            return new(meets, null);
        var tier = task.YieldTiers.LastOrDefault(x => tierStat >= x.Minimum);
        return new(meets, tier?.Quantity);
    }
}
