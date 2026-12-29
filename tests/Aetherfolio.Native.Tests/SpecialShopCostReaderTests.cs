using Aetherfolio.Game;

internal static class SpecialShopCostReaderTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Special shop costs keep item, HQ, tomestone and special currency number spaces distinct", () =>
        {
            var ids = new List<uint>();
            var reader = new SpecialShopCostReader(id =>
            {
                ids.Add(id);
                return (true, true);
            }, id => id == 1 ? 28u : null);
            Check(reader.Read(1, 2, 0, 0).ItemId == 1);
            Check(reader.Read(1, 3, 2, 0).ItemId == 28);
            Check(reader.Read(2, 4, 3, 0).ItemId == 33913);
            var hq = reader.Read(500, 5, 1, 0);
            Check(hq.Resolved && hq.IsHQ && hq.ItemId == 500 && hq.Quantity == 5 && hq.Currency == "");
            Check(ids.SequenceEqual([1u, 28u, 33913u, 500u]));
        });
        test("Known special shop currencies share scrip identifiers but collectible rewards exclude hunt seals", () =>
        {
            var reader = new SpecialShopCostReader(_ => (true, false), _ => throw new Exception());
            var expected = new uint[] { 25199, 33913, 25200, 33914, 10307, 41784, 41785 };
            for (uint id = 1; id <= expected.Length; id++)
            {
                var cost = reader.Read(id, 100, 3, 0);
                Check(cost.Resolved && cost.ItemId == expected[id - 1] && !cost.IsHQ);
            }
            Check(CollectableRewardReader.ScripItemId(5) is null);
        });
        test("Unsupported currency and collectability costs preserve quantities without a guessed item", () =>
        {
            var reader = new SpecialShopCostReader(_ => throw new Exception(), _ => null);
            foreach (var (id, type, collectability) in new (uint, byte, ushort)[]
            {
                (0, 0, 0), (1, 4, 0), (1, 255, 0), (9, 2, 0), (8, 3, 0),
                (258, 3, 0), (1, 0, 500), (1, 1, 500)
            })
            {
                var cost = reader.Read(id, 17, type, collectability);
                Check(!cost.Resolved && cost.ItemId is null && cost.Quantity == 17 && !cost.IsHQ);
            }
        });
        test("Missing item facts and impossible HQ costs never become resolved currency", () =>
        {
            var reader = new SpecialShopCostReader(id => id switch
            {
                1 => (false, true),
                2 => (false, false),
                3 => (true, false),
                _ => null
            }, _ => 99);
            foreach (var id in new uint[] { 1, 2, 99 })
                Check(!reader.Read(id, 1, 0, 0).Resolved);
            Check(!reader.Read(3, 1, 1, 0).Resolved);
            Check(reader.Read(3, 1, 0, 0).Resolved && !reader.Read(3, 1, 0, 0).IsHQ);
            Check(!reader.Read(1, 1, 2, 0).Resolved);
        });
        test("Tomestone indices ignore obsolete zero keys and reject ambiguous or missing item mappings", () =>
        {
            var index = SpecialShopCostReader.IndexTomestones(
                [(0, 23), (0, 24), (1, 28), (1, 28), (2, 48), (2, 49), (2, 48), (3, 0), (3, 49)]);
            Check(!index.ContainsKey(0) && index[1] == 28 && index[2] is null && index[3] is null);
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            try
            {
                SpecialShopCostReader.IndexTomestones([], canceled.Token);
                throw new Exception("Canceled mapping was accepted.");
            }
            catch (OperationCanceledException) { }
        });
    }

    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Special shop cost assertion failed.");
    }
}
