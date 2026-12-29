namespace Aetherfolio.Core;

public enum OrganizationScenario
{
    Lossless, Reduce, ClearReview
}
public enum SupplyBasis
{
    Unspecified, Included, AfterCraft
}
public enum SupplySelection
{
    Unknown, NoReservation, ActiveList
}
public enum QuantityReview
{
    None, Protected, Incomplete, DemandUnknown, BasisRequired, NoFloor, Reserved, NoGain
}

/// <summary>全普通仓与背包的数量证据独立于页面来源；历史数量只用于展示，不抵扣备料。</summary>
public sealed record InventoryQuantityEvidence(long KnownTotal, long? Bag, bool Complete, long? Demand,
    long? IncludedFloor, long? AfterCraftFloor, long? Excess, long? Floor, long? NextThreshold,
    int? MinimumStacks, int? AdditionalFreed, QuantityReview Review)
{
    public long? Allocated => Demand is { } d && Bag is { } b ? Math.Min(d, b) : null;
    public long? Missing => Demand - Allocated;
    public long? Shortfall => Floor is { } floor && Complete ? Math.Max(0, floor - KnownTotal) : null;

    public static InventoryQuantityEvidence Calculate(long total, long? bag, bool complete, long? demand,
        long retain, long carry, int? stack, bool protect, SupplyBasis basis, OrganizationScenario scenario)
    {
        if (total < 0 || bag < 0 || bag > total || demand < 0 || retain < 0 || carry < 0)
            throw new InvalidDataException("Invalid inventory quantity.");
        // 随身量已在总量中；同一备料在总下限和位置下限中仅保护一次。
        var reserved = Math.Max(retain, carry);
        long? included = demand is { } d ? Math.Max(reserved, d) : null;
        long? after = demand <= long.MaxValue - reserved ? reserved + demand : null;
        var floor = basis switch
        {
            SupplyBasis.Included => included,
            SupplyBasis.AfterCraft => after,
            _ => included == after ? included : null
        };
        var minimum = stack is > 0 && total > 0 ? 1 + (total - 1) / stack.Value : (long?)null;
        int? stacks = minimum <= int.MaxValue ? (int?)minimum : null;
        long? threshold = stacks.HasValue ? (total - 1) % stack + 1 : null;
        long? excess = retain > 0 && complete ? Math.Max(0, total - retain) : null;
        var reason = protect ? QuantityReview.Protected
            : !complete || stacks is null ? QuantityReview.Incomplete
            : demand is null ? QuantityReview.DemandUnknown
            : floor is null ? QuantityReview.BasisRequired
            : scenario == OrganizationScenario.ClearReview && floor > 0 ? QuantityReview.Reserved
            : scenario == OrganizationScenario.Reduce && retain == 0 ? QuantityReview.NoFloor
            : QuantityReview.None;
        int? freed = null;
        if (reason == QuantityReview.None && scenario != OrganizationScenario.Lossless)
        {
            var left = Math.Min(total, floor!.Value);
            freed = stacks - (left == 0 ? 0 : (int)(1 + (left - 1) / stack!.Value));
            if (freed == 0)
                reason = QuantityReview.NoGain;
        }
        return new(total, bag, complete, demand, included, after, excess, floor, threshold, stacks, freed, reason);
    }

    public long? BagLimit(long carry, SupplyBasis basis)
    {
        if (Bag is not { } b || Demand is not { } d || Review == QuantityReview.Protected)
            return null;
        var included = Math.Max(carry, d);
        if (basis == SupplyBasis.Unspecified && included != (decimal)carry + d)
            return null;
        return basis == SupplyBasis.AfterCraft ? Math.Max(0, Math.Max(0, b - carry) - d) : Math.Max(0, b - included);
    }
}
