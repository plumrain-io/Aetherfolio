using Aetherfolio.Core;

static class ConsumableDetailsTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Consumable effects assertion failed.");
    }
    private static void Reject(Action body)
    {
        try
        {
            body();
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new Exception("Invalid consumable data was accepted.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Consumable definitions freeze inputs and retain relative caps separately for each quality", () =>
        {
            var normal = new List<ItemConsumableEffect> { new(1, "力量", true, 16, 12), new(3, "耐力", false, 1, 0) };
            var hq = new List<ItemConsumableEffect> { new(1, "力量", true, 20, 15), new(3, "耐力", false, 2, 0) };
            var details = new ItemConsumableDetails(normal, hq);
            normal.Clear();
            hq[0] = new(1, "错误", false, 1, 0);
            Check(details.ForQuality(false)!.Count == 2 && details.ForQuality(false)![0] is { Relative: true, Value: 16, Maximum: 12 });
            Check(details.ForQuality(true)![0] is { Relative: true, Value: 20, Maximum: 15 });
            Check(details.Normal[1] is { Relative: false, Value: 1, Maximum: 0 });
        });
        test("Missing HQ consumable evidence stays unknown and cannot reuse NQ facts", () =>
        {
            var details = new ItemConsumableDetails([new(1, "力量", true, 10, 50)]);
            Check(details.Normal.Count == 1 && details.HighQuality is null && details.ForQuality(true) is null);
            var hqOnlyParameter = new ItemConsumableDetails([], [new(3, "耐力", false, 3, 0)]);
            Check(hqOnlyParameter.Normal.Count == 0 && hqOnlyParameter.HighQuality!.Single().Value == 3);
        });
        test("Consumable definitions reject duplicates oversized rows and invalid parameters while preserving signed values", () =>
        {
            var effect = new ItemConsumableEffect(1, "力量", true, 10, 50);
            foreach (var invalid in new[] { effect with { ParameterId = 0 }, effect with { Parameter = " " },
                effect with { Value = 128 }, effect with { Value = -129 }, effect with { Maximum = -1 }, effect with { Maximum = 32768 } })
                Reject(() => new ItemConsumableDetails([invalid]));
            Reject(() => new ItemConsumableDetails([effect, effect]));
            Reject(() => new ItemConsumableDetails(Enumerable.Range(1, 4).Select(i => effect with { ParameterId = (uint)i })));
            Check(new ItemConsumableDetails([effect with { Value = -5 }]).Normal.Single().Value == -5);
        });
    }
}
