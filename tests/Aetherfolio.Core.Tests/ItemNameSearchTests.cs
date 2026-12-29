using System.Text.RegularExpressions;

using Aetherfolio.Core;

static class ItemNameSearchTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item pronunciation assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Pronunciation search supports full spelling initials case partial syllables and polyphones", () =>
        {
            var catalog = ItemNameSearchIndex.Build([new(10, "重行原木", "木材", true), new(20, "绿金锭", "金属", false)]);
            var name = catalog[0].SearchName!;
            foreach (var query in new[] { "zhongxingyuanmu", "chonghangyuanmu", "ZXYM", "CHYM", "xingyuan", "ongxingy", "xy" })
                Check(name.Matches(query));
            foreach (var query in new[] { "zhchong", "abc", "xyq", "^zhong", "", "10", new string('a', 513) })
                Check(!name.Matches(query));
            Check(catalog[1].SearchName!.Matches("lvjinding"));
            Check(catalog[0].Name == "重行原木" && catalog[0].Id == 10 && catalog[0].CanHq);
        });
        test("Pronunciation matching agrees with independent mixed reading paths and wildcard regex oracle", () =>
        {
            var name = ItemNameSearchIndex.Build([new(10, "重重", "", false)])[0].SearchName!;
            // 只在这个小样本中穷举全拼/首字母与全部三种读音，作为独立参照。
            string[] readings = ["zhong", "chong", "tong", "z", "c", "t"];
            var spellings = readings.SelectMany(first => readings.Select(second => first + second)).ToArray();
            var queries = spellings.SelectMany(s => Enumerable.Range(0, s.Length)
                .SelectMany(start => Enumerable.Range(1, s.Length - start).Select(length => s.Substring(start, length))))
                .Concat(["zhchong", "zhch", "zch", "zhongc", "chongz", "zchongz", "zzx", "zhongchongz"])
                .SelectMany(query => new[] { query, "*" + query, query + "*", query.Insert(query.Length / 2, "*"),
                    query.Insert(query.Length / 2, "**") }).Distinct();
            foreach (var query in queries)
            {
                var reference = new Regex(Regex.Escape(query).Replace("\\*", ".*"), RegexOptions.CultureInvariant);
                Check(name.Matches(query) == spellings.Any(reference.IsMatch));
            }
        });
        test("Pronunciation matching supports full pinyin, initials, fragments and wildcard gaps", () =>
        {
            var name = ItemNameSearchIndex.Build([new(10, "灵银块", "金属", true)])[0].SearchName!;
            foreach (var query in new[] { "lingyinkuai", "lyinkuai", "lYinKUAI", "lyk", "l*yinkuai", "l*kuai", "*yinkuai", "lyin*", "*yin*", "l**yin**kuai", "yin", "kuai", "ingyink", new string('*', 511) + "a" })
                Check(name.Matches(query));
            foreach (var query in new[] { "linyinkuai", "lyinkuaix", "yin*ling", "l*xkuai", "abc", "*", "**", new string('*', 511) + "z", new string('a', 513) })
                Check(!name.Matches(query));
        });
        test("Pronunciation index shares duplicate names preserves metadata and observes cancellation", () =>
        {
            var category = new GameItemCategory(1, "木材", 1, 1, 1, "木材");
            var source = new CatalogItem(10, "原木", "木材", true, NativeCategory: category);
            var result = ItemNameSearchIndex.Build([source, source with { Id = 20 }]);
            Check(source.SearchName is null && ReferenceEquals(result[0].SearchName, result[1].SearchName));
            Check(ReferenceEquals(result[0].NativeCategory, category));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try
            {
                ItemNameSearchIndex.Build([source], cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            throw new Exception("Cancelled pronunciation build was accepted.");
        });
        test("Shared pronunciation queries compose with HQ regex ID and expression filters", () =>
        {
            var catalog = ItemNameSearchIndex.Build([new(10, "原木", "木材", true), new(20, "Bronze原木2", "木材", false)]);
            var browser = new ItemBrowser(catalog, new("test", "mock", DataQuality.Unavailable), [], new());
            Check(browser.Query(new("yuanmu", ItemBrowseScope.Catalog, UseRegex: true)).Total == 2);
            Check(browser.Query(new("ym", ItemBrowseScope.Catalog, Quality: ItemQualityFilter.Hq, UseRegex: true)).Rows.Single().Item.Id == 10);
            Check(browser.Query(new("ym [hq:true]", ItemBrowseScope.Catalog)).Rows.Single().Item.Id == 10);
            Check(browser.Query(new("10", ItemBrowseScope.Catalog, UseRegex: true)).Rows.Single().Item.Id == 10);
            Check(browser.Query(new("^原.*$", ItemBrowseScope.Catalog, UseRegex: true)).Rows.Single().Item.Id == 10);
            Check(browser.Query(new("^yuanmu$", ItemBrowseScope.Catalog, UseRegex: true)).Total == 0);
            Check(catalog[1].SearchName!.Matches("bronzeyuanmu2"));
            var wildcard = ItemNameSearchIndex.Build([new(30, "灵银块", "金属", true)]);
            var wildcardBrowser = new ItemBrowser(wildcard, new("test", "mock", DataQuality.Unavailable), [], new());
            foreach (var query in new[] { "灵银块", "lyinkuai", "l*yinkuai", "*yinkuai", "l**yin*kuai" })
            {
                Check(wildcardBrowser.Query(new(query, ItemBrowseScope.Catalog, UseRegex: true)).Rows.Single().Item.Id == 30);
                Check(wildcardBrowser.Query(new(query, ItemBrowseScope.Catalog)).Rows.Single().Item.Id == 30);
            }
            Check(wildcardBrowser.Query(new("l*yinkuai [hq:true]", ItemBrowseScope.Catalog)).Rows.Single().Item.Id == 30);
            foreach (var query in new[] { "^lyinkuai$", "l.*yinkuai", "l(yin)kuai", "l*yinkuai$" })
                Check(wildcardBrowser.Query(new(query, ItemBrowseScope.Catalog, UseRegex: true)).Total == 0);
            foreach (var query in new[] { "*", "l*[", "*yin+" })
            {
                try
                {
                    wildcardBrowser.Query(new(query, ItemBrowseScope.Catalog, UseRegex: true));
                }
                catch (ItemQueryException ex) when (ex.Code == "search.invalidRegex")
                {
                    continue;
                }
                throw new Exception("An invalid non-phonetic regex was accepted.");
            }
        });
    }
}
