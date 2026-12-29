namespace Aetherfolio.Core;

public sealed record WithdrawalSource(ulong Token, DateTimeOffset? CapturedAt,
    IReadOnlyDictionary<ItemKey, long> Quantities, IReadOnlyList<RetainerWithdrawalSlot>? Slots)
{
    public static WithdrawalSource From(ulong token, RetainerSnapshot? snapshot)
    {
        if (snapshot is null || snapshot.Token != token)
            return new(token, null, new Dictionary<ItemKey, long>(), null);
        var locations = snapshot.Containers.SelectMany(x => x.Locations).ToArray();
        return new(token, snapshot.CapturedAt, locations.GroupBy(x => x.Item).ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity)),
            snapshot.HasPositions ? locations.Select(x => new RetainerWithdrawalSlot(x.Item, x.Container, x.Slot, x.Quantity)).ToArray() : null);
    }
}

public sealed record WithdrawalVisit(ulong Token, IReadOnlyDictionary<ItemKey, long> Contribution, int? Splits);
public sealed record WithdrawalVisitPlan(IReadOnlyList<WithdrawalVisit> Visits, IReadOnlyDictionary<ItemKey, long> Missing)
{
    // 最多十人。每轮仅比较仍短缺的品质；不把分摊量或缓存格位当作实际动作许可。
    public static WithdrawalVisitPlan Estimate(IReadOnlyDictionary<ItemKey, long> needed,
        IReadOnlyList<WithdrawalSource> allowed)
    {
        if (allowed.Count > 10 || allowed.Any(x => x.Token == 0) || allowed.DistinctBy(x => x.Token).Count() != allowed.Count)
            throw new ArgumentException("Invalid withdrawal sources.");
        var remaining = needed.Where(x => x.Value > 0).ToDictionary();
        var visits = new List<WithdrawalVisit>();
        var candidates = allowed.ToList();
        while (remaining.Count > 0 && candidates.Count > 0)
        {
            var next = candidates.Select(source =>
            {
                var covers = remaining.Where(kv => source.Quantities.GetValueOrDefault(kv.Key) > 0)
                    .ToDictionary(x => x.Key, x => Math.Min(x.Value, source.Quantities[x.Key]));
                int? splits = null;
                if (source.Slots is { } slots)
                    splits = covers.Count(kv => kv.Value < source.Quantities[kv.Key]
                        && !slots.Any(s => s.Item == kv.Key && s.Quantity == kv.Value));
                return (Source: source, Covers: covers, Splits: splits);
            }).OrderByDescending(x => x.Covers.Count).ThenByDescending(x => x.Covers.Values.Sum())
                .ThenBy(x => x.Splits ?? int.MaxValue).ThenByDescending(x => x.Source.CapturedAt).First();
            if (next.Covers.Count == 0)
                break;
            visits.Add(new(next.Source.Token, next.Covers, next.Splits));
            candidates.Remove(next.Source);
            foreach (var (key, amount) in next.Covers)
                if ((remaining[key] -= amount) == 0)
                    remaining.Remove(key);
        }
        return new(visits.AsReadOnly(), remaining);
    }
}
