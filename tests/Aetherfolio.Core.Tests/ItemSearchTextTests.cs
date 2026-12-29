using Aetherfolio.Core;

static class ItemSearchTextTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item search text assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Uppercase HQ suffix accepts adjacent or spaced text and exact IDs", () =>
        {
            foreach (var (input, expected) in new[] { ("原木HQ", "原木"), ("原木 HQ", "原木"),
                (" \t原木 HQ \r\n", "原木"), ("10 HQ", "10"), ("^原木$ HQ", "^原木$"),
                ("原木HQHQ", "原木HQ"), ("yHQ", "y") })
                Check(ItemSearchText.TryRemoveHqSuffix(input, out var text) && text == expected);
        });
        test("Bare HQ and lowercase or mixed-case suffixes remain ordinary queries", () =>
        {
            foreach (var input in new[] { "", " \t", "hq", " HQ ", "Hq", "HQ原木", "原木HQ$", "[hq]", "原木",
                "yhq", "yHq", "yhQ", "10 hq", "10 Hq", "10 hQ" })
                Check(!ItemSearchText.TryRemoveHqSuffix(input, out var text) && text == input);
        });
    }
}
