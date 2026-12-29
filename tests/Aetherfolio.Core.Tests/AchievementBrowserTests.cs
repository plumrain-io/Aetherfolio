using System.Text;
using System.Text.Json;

using Aetherfolio.Core;

internal static class AchievementBrowserTests
{
    internal static AchievementEntry Row(uint id, string name = "名称", uint kind = 1, uint category = 1, int order = 0)
        => new(id, name, "完成指定描述", new(kind, "大类", (int)kind), new(category, "分类", (int)category),
            order, 10, 42, "奖励道具", "奖励称号", ["关联成就"]);
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Achievement browser assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Achievement search includes every user-facing fact and numeric IDs stay exact", () =>
        {
            var rows = new[] { Row(12), Row(123) };
            foreach (var text in new[] { "名称", "描述", "奖励道", "奖励称", "关联成" })
                Check(AchievementBrowser.Query(rows, new(text, UseRegex: false), new Dictionary<uint, AchievementCompletion>()).Total == 2);
            var exact = AchievementBrowser.Query(rows, new("12"), new Dictionary<uint, AchievementCompletion>());
            Check(exact.Total == 1 && exact.Rows[0].Id == 12);
        });
        test("Achievement category kind completion filters intersect and unknown differs from incomplete", () =>
        {
            var rows = new[] { Row(1), Row(2), Row(3, kind: 2), Row(4, category: 2), Row(5) };
            var states = new Dictionary<uint, AchievementCompletion> { [1] = AchievementCompletion.Complete, [2] = AchievementCompletion.Incomplete };
            Check(AchievementBrowser.Query(rows, new(Kind: 1, Category: 1, Completion: AchievementCompletion.Unknown), states).Rows.Single().Id == 5);
            Check(AchievementBrowser.Query(rows, new(Completion: AchievementCompletion.Incomplete), states).Rows.Single().Id == 2);
            Check(AchievementBrowser.Query(rows, new(Completion: AchievementCompletion.Complete), states).Rows.Single().Id == 1);
        });
        test("Achievement availability rules use row IDs and only hide confirmed incomplete achievements", () =>
        {
            const string json = """
                [
                  { "group": "legacy", "reason": "hide this kind", "sources": ["https://example.test/kind"], "achievementKindIds": [13], "achievementIds": [] },
                  { "group": "unavailable", "reason": "unavailable", "sources": ["https://example.test/achievement"], "achievementKindIds": [], "achievementIds": [1166] }
                ]
                """;
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
            var rules = AchievementAvailabilityRules.Parse(stream);
            var rows = new[]
            {
                Row(1166, kind: 1, category: 10),
                Row(1419, kind: 1, category: 10),
                Row(1540, kind: 1, category: 10),
                Row(20000, kind: 13, category: 20),
                Row(20002, kind: 13, category: 20),
                Row(20003, kind: 13, category: 20),
                Row(20001, kind: 2, category: 30)
            };
            var states = new Dictionary<uint, AchievementCompletion>
            {
                [1166] = AchievementCompletion.Incomplete,
                [1419] = AchievementCompletion.Unknown,
                [1540] = AchievementCompletion.Complete,
                [20000] = AchievementCompletion.Complete,
                [20002] = AchievementCompletion.Incomplete,
                [20001] = AchievementCompletion.Incomplete
            };

            var hidden = AchievementBrowser.Query(rows, new(), states, availability: rules);
            Check(hidden.Rows.Select(x => x.Id).SequenceEqual([1419u, 1540u, 20001u, 20000u, 20003u]));
            var full = AchievementBrowser.Query(rows, new(HideUnavailableAndLegacy: false), states, availability: rules);
            Check(full.Rows.Select(x => x.Id).SequenceEqual([1166u, 1419u, 1540u, 20001u, 20000u, 20002u, 20003u]));

            var duplicate = json.Replace("\"achievementIds\": [1166]", "\"achievementIds\": [1166, 1166]", StringComparison.Ordinal);
            using var duplicateStream = new MemoryStream(Encoding.UTF8.GetBytes(duplicate));
            try
            {
                _ = AchievementAvailabilityRules.Parse(duplicateStream);
            }
            catch (InvalidDataException)
            {
                return;
            }
            throw new Exception("Duplicate achievement IDs in maintenance data were accepted.");
        });
        test("Achievement reward item filter uses the exact item identity", () =>
        {
            var rows = new[] { Row(1), Row(2) with { RewardItemId = 99, RewardItemName = "另一个奖励" } };
            var result = AchievementBrowser.Query(rows, new(RewardItemId: 42), new Dictionary<uint, AchievementCompletion>());
            Check(result.Total == 1 && result.Rows[0].Id == 1);
        });
        test("Achievement matching supports regular expressions and retains stable native ordering", () =>
        {
            var rows = new[] { Row(7, "Alpha", order: 2), Row(3, "ALPHA", order: 1), Row(1, "Beta", kind: 2) };
            var result = AchievementBrowser.Query(rows, new("^alpha$"), new Dictionary<uint, AchievementCompletion>());
            Check(result.Rows.Select(x => x.Id).SequenceEqual([3u, 7u]));
        });
        test("Achievement query rejects invalid regex overlong text and cancellation", () =>
        {
            foreach (var pair in new[] { ("[", "search.invalidRegex"), (new string('a', 513), "achievement.searchTooLong") })
            {
                try
                {
                    AchievementBrowser.Query([Row(1)], new(pair.Item1), new Dictionary<uint, AchievementCompletion>());
                }
                catch (AchievementQueryException ex)
                {
                    Check(ex.Code == pair.Item2);
                    continue;
                }
                throw new Exception("Invalid achievement query accepted.");
            }
            using var cancel = new CancellationTokenSource();
            cancel.Cancel();
            try
            {
                AchievementBrowser.Query([Row(1)], new(), new Dictionary<uint, AchievementCompletion>(), cancel.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            throw new Exception("Cancelled achievement query accepted.");
        });
        test("Achievement JSON exports complete filtered scope with unknown counters and no identity fields", () =>
        {
            var rows = Enumerable.Range(1, 180).Select(x => Row((uint)x)).ToArray();
            var time = DateTimeOffset.Parse("2026-10-23T01:02:03Z");
            var states = new Dictionary<uint, AchievementCompletion> { [1] = AchievementCompletion.Incomplete };
            var counters = new Dictionary<uint, AchievementCounter> { [1] = new(0, 10, time) };
            using var json = JsonDocument.Parse(AchievementExport.Create(rows, states, counters, time, false));
            var exported = json.RootElement.GetProperty("rows");
            Check(exported.GetArrayLength() == 180 && exported[0].GetProperty("current").GetUInt32() == 0);
            Check(exported[1].GetProperty("current").ValueKind == JsonValueKind.Null);
            Check(exported[0].GetProperty("completion").GetString() == "incomplete"
                && exported[1].GetProperty("completion").GetString() == "unknown");
            Check(json.RootElement.EnumerateObject().Select(x => x.Name).SequenceEqual(["schema", "capturedAt", "rows"]));
            Check(exported[0].EnumerateObject().Select(x => x.Name).SequenceEqual(["id", "name", "description", "kind", "category",
                "points", "completion", "current", "maximum", "counterObservedAt", "rewardItemId", "rewardItem", "rewardTitle"]));
        });
        test("Achievement files use timestamped names and preserve Chinese, existing files and cancellation", () =>
        {
            var root = Directory.CreateTempSubdirectory();
            try
            {
                var time = new DateTimeOffset(2026, 12, 29, 14, 5, 6, 123, TimeSpan.FromHours(8));
                var first = AchievementExport.Save(root.FullName, "成就", time, true);
                var second = AchievementExport.Save(root.FullName, "计数", time, true);
                var json = AchievementExport.Save(root.FullName, "{}", time, false);
                Check(Path.GetFileName(first) == "AF-Achievement-20261229-140506-123.csv"
                    && Path.GetFileName(json) == "AF-Achievement-20261229-140506-123.json");
                Check(first != second && File.ReadAllText(first) == "成就" && File.ReadAllText(second) == "计数");
                Check(File.ReadAllBytes(first).AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble)
                    && File.ReadAllBytes(json).AsSpan().SequenceEqual("{}"u8));
                try
                {
                    AchievementExport.Save(root.FullName, "ignored", time, false, new CancellationToken(true));
                    throw new Exception("Cancelled export wrote a file.");
                }
                catch (OperationCanceledException)
                {
                    Check(root.GetFiles().Length == 3);
                }
            }
            finally
            {
                root.Delete(true);
            }
        });
        test("Achievement CSV quotes free text and neutralizes spreadsheet formulas", () =>
        {
            var row = Row(1, " =SUM(A1)\"\n行") with
            {
                Description = "a,b",
                RewardTitle = "@formula"
            };
            var csv = AchievementExport.Create([row], new Dictionary<uint, AchievementCompletion>(), new Dictionary<uint, AchievementCounter>(), DateTimeOffset.UtcNow, true);
            Check(csv.Contains("\"' =SUM(A1)\"\"\n行\"", StringComparison.Ordinal)
                && csv.Contains("\"a,b\"", StringComparison.Ordinal) && csv.Contains("\"'@formula\"", StringComparison.Ordinal)
                && csv.Contains(",unknown,,,", StringComparison.Ordinal));
        });
    }
}
