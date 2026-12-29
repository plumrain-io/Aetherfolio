namespace Aetherfolio.Core;

/// <summary>Display order uses the published roster; aliases remain stable identities.</summary>
public sealed class InventoryOwnerOrder
{
    private readonly Dictionary<int, int> ranks = [];

    public InventoryOwnerOrder(IEnumerable<int> owners)
    {
        foreach (var owner in owners)
            if (owner > 0)
                ranks.TryAdd(owner, ranks.Count);
    }

    public static int SourceRank(string source) => source switch
    {
        "current" => 0,
        "equipped" => 1,
        "armory" => 2,
        "retainer" => 3,
        "saddlebag" => 4,
        _ => 5
    };

    public int RetainerRank(int owner) => ranks.GetValueOrDefault(owner, int.MaxValue);

    public IOrderedEnumerable<T> Order<T>(IEnumerable<T> values, Func<T, string> source, Func<T, int> owner)
        => values.OrderBy(x => SourceRank(source(x)))
            .ThenBy(x => source(x) == "retainer" ? RetainerRank(owner(x)) : 0)
            .ThenBy(owner);
}
