using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

static class RetainerMarketSourceTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Market source assertion failed.");
    }
    private static RetainerMarketSnapshot Sample(DateTimeOffset at, long quantity = 3, ulong token = 55)
        => new(token, at, Enumerable.Range(0, 20).Select(i => i == 0 && quantity > 0
            ? new StorageSlot(i, new ItemKey(10), quantity) : new StorageSlot(i, null, 0)));
    private static RetainerObservation Context(DateTimeOffset at, ulong token = 55, uint obj = 1, bool list = false)
        => new(new(at, [new(55, "测试"), new(56, "另一位")]), token, obj, list);
    private static StorageContainer[] Present(RetainerMarketSource source) => source.Present(new Dictionary<ulong, int> { [55] = 1, [56] = 2 }, [55ul, 56ul]).ToArray();
    public static void Register(Action<string, Action> test)
    {
        test("Opening only the retainer list updates all stable owners and tooltips, and a real list replaces an estimate at equal count", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var trace = new DiagnosticTrace();
            var inventory = new InventorySnapshot("test", "test", DataQuality.Unknown);
            RetainerMarketSnapshot Uniform(DateTimeOffset time, int count, uint item, long quantity) => new(55, time,
                Enumerable.Range(0, 20).Select(i => i < count ? new StorageSlot(i, new ItemKey(item, true), quantity) : new(i, null, 0)));
            parts.OpenRetainerMarket(1).Save([Uniform(at.AddMinutes(-2), 20, 10, 5), Sample(at.AddMinutes(-1), token: 56)]);
            var list = true;
            var reads = 0;
            var count = 17;
            using var source = new RetainerInventorySource(trace, parts, _ => null,
                time => Context(time, list ? 0ul : 55ul, list: list) with
                {
                    MarketCounts = new Dictionary<ulong, int> { [56] = 0, [55] = count }
                }, (_, _) => [], time =>
                {
                    reads++;
                    return Uniform(time, 17, 20, 2);
                });
            source.SwitchScope(1);
            source.Refresh(at);
            var old = new ItemTooltipHoldingsIndex(source.Containers);
            Check(old.Read(10, inventory).Count == 2);
            source.Refresh(at.AddMilliseconds(180));
            var estimated = source.Containers;
            Check(reads == 0 && estimated.Count == 2);
            Check(new ItemTooltipHoldingsIndex(estimated).Read(10, inventory).Single() is { ForSale: true, Hq: 85, Estimated: true });
            Check(RetainerInventorySummary.Create(2, estimated, null).MarketListings == 0);
            Check(RetainerInventorySummary.Create(1, estimated, null).MarketListings == 17);
            source.Refresh(at.AddMilliseconds(380));
            Check(ReferenceEquals(estimated, source.Containers));
            count = 15;
            source.Refresh(at.AddMilliseconds(550));
            source.Refresh(at.AddMilliseconds(750));
            Check(new ItemTooltipHoldingsIndex(source.Containers).Read(10, inventory).Single().Hq == 75);
            count = 17;
            source.Refresh(at.AddMilliseconds(950));
            source.Refresh(at.AddMilliseconds(1150));
            list = false;
            source.Refresh(at.AddSeconds(2));
            var actual = new ItemTooltipHoldingsIndex(source.Containers);
            Check(reads == 1 && actual.Read(10, inventory).Count == 0);
            Check(actual.Read(20, inventory).Single() is { Hq: 34, Estimated: false });
            Check(old.Read(10, inventory).Count == 2);
            source.Tick(at.AddSeconds(5));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.market.cache.saved"), TimeSpan.FromSeconds(3)));
            var saved = parts.OpenRetainerMarket(1).Load();
            Check(saved.Single(x => x.Token == 55).Slots.Count == 20 && saved.Single(x => x.Token == 56).RosterCount?.Listings == 0);
            source.SwitchScope(2);
            Check(source.Containers.Count == 0);
        }));
        test("A stale zero on return from a live sale list does not undo a fresh listing; a later confirmed zero clears it", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            using var source = new RetainerMarketSource(new(), new(root), time => Sample(time));
            source.SwitchScope(1);
            void Observe(int ms, int? count, bool list = true)
            {
                var time = at.AddMilliseconds(ms);
                var context = Context(time, list ? 0ul : 55ul, list: list) with
                {
                    MarketCounts = count is null ? null : new Dictionary<ulong, int> { [55] = count.Value }
                };
                source.Refresh(time, context, () => context);
            }
            Observe(0, 0, false);
            source.Refresh(at.AddMilliseconds(100), Context(at.AddMilliseconds(100), 0), () => null);
            Observe(200, 0);
            Observe(400, 0);
            Check(Present(source).Single().Locations.Single().Quantity == 3);
            Observe(600, 1);
            Observe(800, 1);
            Observe(1000, 0);
            Observe(1200, null);
            Observe(1400, 21);
            Observe(1600, 21);
            Observe(1800, 0);
            Check(Present(source).Single().Locations.Single().Quantity == 3);
            Observe(2000, 0);
            Check(Present(source).Single().RosterListings == 0 && !Present(source).Single().Locations.Any());
        }));
        test("No prior sale data still allows counting slots, never assigns an item, and ignores a closed manager", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            using var source = new RetainerMarketSource(new(), new(root), _ => null);
            source.SwitchScope(1);
            for (var i = 0; i < 4; i++)
            {
                var time = at.AddSeconds(i);
                var context = Context(time, 0, list: i < 2) with
                {
                    MarketCounts = new Dictionary<ulong, int> { [55] = i < 2 ? 13 : 0, [99] = 17 }
                };
                source.Refresh(time, context, () => context);
            }
            Check(source.CachedOwners == 1 && Present(source).Single() is { RosterListings: 13, Slots.Count: 0 });
        }));
        test("A short sale-list visit publishes checked quantities immediately and closing cannot discard the update", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var trace = new DiagnosticTrace();
            var parts = new CharacterDataPartition(root);
            parts.OpenRetainerMarket(1).Save([Sample(at.AddDays(-1), 8)]);
            using var source = new RetainerInventorySource(trace, parts, _ => null, time => Context(time),
                (_, _) => [], time => Sample(time, 2));
            source.SwitchScope(1);
            source.Refresh(at);
            Check(source.MarketStage == "accepted" && source.Containers.Single().Locations.Single().Quantity == 2
                && source.Owners.Single().MarketCapturedAt == at);
            source.Suspend();
            Check(source.Containers.Single().Locations.Single().Quantity == 2);
            source.Tick(at.AddSeconds(3));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.market.cache.saved"),
                TimeSpan.FromSeconds(3)));
            Check(parts.OpenRetainerMarket(1).Load().Single().Slots[0].Quantity == 2);
        }));
        test("Market changes publish within the polling interval without waiting for two seconds of unchanged contents", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var quantity = 3L;
            var reads = 0;
            using var source = new RetainerMarketSource(new(), new(root), time =>
            {
                reads++;
                return Sample(time, quantity);
            });
            source.SwitchScope(1);
            void Read(int milliseconds)
            {
                var now = at.AddMilliseconds(milliseconds);
                source.Refresh(now, Context(now), () => Context(now));
            }
            Read(0);
            Check(Present(source).Single().Locations.Single().Quantity == 3);
            quantity = 2;
            Read(100);
            Check(reads == 1);
            Read(250);
            Check(reads == 2 && Present(source).Single().Locations.Single().Quantity == 2);
            quantity = 1;
            Read(500);
            Check(Present(source).Single().Locations.Single().Quantity == 1);
            quantity = 0;
            Read(750);
            Check(!Present(source).Single().Locations.Any());
            var revision = source.Revision;
            Read(1000);
            Check(source.Revision == revision && source.Stage == "unchanged");
        }));
        test("Inventory events advance sale-list polling without postponing it and force refresh bypasses the interval", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var quantity = 3L;
            using var source = new RetainerInventorySource(new(), new(root), _ => null, time => Context(time),
                (_, _) => [], time => Sample(time, quantity));
            source.SwitchScope(1);
            source.Refresh(at);
            var oldContainers = source.Containers;
            var oldHoldings = new ItemTooltipHoldingsIndex(oldContainers);
            var unknown = new InventorySnapshot("test", "test", DataQuality.Unknown);
            Check(oldHoldings.Read(10, unknown).Single() is { ForSale: true, Nq: 3 });
            quantity = 2;
            source.MarkPending(at.AddMilliseconds(10));
            for (var milliseconds = 20; milliseconds <= 100; milliseconds += 10)
                source.MarkPending(at.AddMilliseconds(milliseconds));
            source.Refresh(at.AddMilliseconds(110));
            Check(source.Containers.Single().Locations.Single().Quantity == 2);
            Check(!ReferenceEquals(oldContainers, source.Containers)
                && new ItemTooltipHoldingsIndex(source.Containers).Read(10, unknown).Single() is { ForSale: true, Nq: 2 });
            quantity = 0;
            source.Refresh(at.AddMilliseconds(120), force: true);
            Check(!source.Containers.Single().Locations.Any());
            Check(new ItemTooltipHoldingsIndex(source.Containers).Read(10, unknown).Count == 0
                && oldHoldings.Read(10, unknown).Single().Nq == 3);
        }));
        test("Reopening an unchanged sale list refreshes its observation time without rebuilding it every poll", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var open = true;
            using var source = new RetainerMarketSource(new(), new(root), time => open ? Sample(time) : null);
            source.SwitchScope(1);
            void Read(int milliseconds)
            {
                var now = at.AddMilliseconds(milliseconds);
                source.Refresh(now, Context(now), () => Context(now));
            }
            Read(0);
            var revision = source.Revision;
            Read(250);
            Check(source.Revision == revision && source.CapturedAt(55) == at);
            open = false;
            Read(500);
            open = true;
            Read(750);
            Check(source.Revision == revision + 1 && source.CapturedAt(55) == at.AddMilliseconds(750));
        }));
        test("Market write failures keep accepted listings visible and retry persistence without rereading the game", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var trace = new DiagnosticTrace();
            using var source = new RetainerMarketSource(trace, parts, time => Sample(time));
            source.SwitchScope(1);
            source.Refresh(at, Context(at), () => Context(at));
            source.Refresh(at.AddSeconds(2), Context(at), () => Context(at));
            var path = parts.OpenRetainerMarket(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                source.Tick(at.AddSeconds(5));
                Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.market.cache.save"),
                    TimeSpan.FromSeconds(3)));
                Check(source.CacheWritePending && source.CacheWriteFailed && !source.CacheWritable
                    && source.CacheLoadFailure is null && Present(source).Single().Locations.Single().Quantity == 3);
            }
            source.Tick(at.AddSeconds(20));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.market.cache.saved")
                && !source.CacheWritePending, TimeSpan.FromSeconds(3)));
            Check(!source.CacheWriteFailed && source.CacheWritable
                && parts.OpenRetainerMarket(1).Load().Single().CapturedAt == at);
        }));
        test("Market diagnostics separate corrupt loading accepted samples pending persistence and scope reset", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var path = parts.OpenRetainerMarket(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{");
            var trace = new DiagnosticTrace();
            using var source = new RetainerMarketSource(trace, parts, time => Sample(time));
            source.SwitchScope(1);
            Check(source.CacheLoadFailure is { Code: RetainerCacheFailureCode.InvalidJson, RequiresReset: true }
                && source.CacheWritable && !source.CacheWritePending && !source.CacheRecoveredOnLoad);
            source.Refresh(at, Context(at), () => Context(at));
            Check(source.Stage == "accepted" && source.CacheWritePending && source.CachedOwners == 1);
            source.Refresh(at.AddSeconds(2), Context(at), () => Context(at));
            Check(source.Stage == "unchanged" && source.CacheWritePending && source.CachedOwners == 1);
            source.Tick(at.AddSeconds(5));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.market.cache.saved")
                && !source.CacheWritePending, TimeSpan.FromSeconds(3)));
            Check(parts.OpenRetainerMarket(1).Load().Count == 1);
            source.SwitchScope(2);
            Check(source.CacheLoadFailure is null && !source.CacheRecoveredOnLoad && !source.CacheWritePending);
        }));
        test("Market diagnostics report recovery and protect future schemas without treating history as a fresh sample", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow.AddDays(-1);
            var parts = new CharacterDataPartition(root);
            var store = parts.OpenRetainerMarket(1);
            store.Save([Sample(at)]);
            File.Copy(store.FilePath, store.FilePath + ".bak");
            File.WriteAllText(store.FilePath, "{");
            using var source = new RetainerMarketSource(new(), parts, _ => null);
            source.SwitchScope(1);
            Check(source.CacheRecoveredOnLoad && source.CacheLoadFailure is null
                && source.Stage == "restoredHistory" && source.CapturedAt(55) == at);
            source.SwitchScope(2);
            File.WriteAllText(store.FilePath, "{\"schema\":99}");
            source.SwitchScope(1);
            Check(source.CacheLoadFailure is { Code: RetainerCacheFailureCode.FutureSchema, RequiresReset: false }
                && !source.CacheWritable && !source.CacheWritePending && !source.CacheRecoveredOnLoad);
        }));
        test("A confirmed roster shrink persists market removal even with fewer than ten cached owners", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            var old = parts.OpenRetainerMarket(1);
            old.Save([Sample(at.AddDays(-1)), Sample(at.AddDays(-1), token: 56)]);
            var trace = new DiagnosticTrace();
            using var source = new RetainerMarketSource(trace, parts, _ => null);
            source.SwitchScope(1);
            source.RetainOwners(new(at, [new(55, "更名")]), at);
            source.Tick(at.AddSeconds(3));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.market.cache.saved"), TimeSpan.FromSeconds(3)));
            old.Save([Sample(at.AddSeconds(4), token: 56)]);
            source.SwitchScope(2);
            source.SwitchScope(1);
            Check(source.Tokens.SequenceEqual([55ul]) && parts.OpenRetainerMarket(1).Load().Count == 1);
        }));
        test("A confirmed full roster replacement frees retired market listings for the new owner", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var parts = new CharacterDataPartition(root);
            parts.OpenRetainerMarket(1).Save(Enumerable.Range(55, 10)
                .Select(token => Sample(at.AddDays(-1), token: (ulong)token)).ToArray());
            var entries = Enumerable.Range(55, 9)
                .Select(token => new RetainerRosterEntry((ulong)token, null))
                .Append(new(99, "替补")).ToArray();
            var trace = new DiagnosticTrace();
            using var source = new RetainerInventorySource(trace, parts, _ => null,
                time => new(new(time, entries), 99, 1, false), (_, _) => [],
                time => Sample(time, 7, token: 99));

            source.SwitchScope(1);
            var retiredAlias = source.Owners.Last().Alias;
            source.Refresh(at);
            source.Refresh(at.AddMilliseconds(100));
            source.Refresh(at.AddSeconds(2));

            var replacement = source.Owners.Single(owner => owner.Name == "替补");
            Check(replacement.Alias > retiredAlias);
            Check(source.Containers.All(container => container.Owner != retiredAlias));
            var listing = source.Containers.Single(container => container.Owner == replacement.Alias);
            Check(listing.Container == 12002 && listing.Locations.Single().Quantity == 7);

            source.Tick(at.AddSeconds(5));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.market.cache.saved"),
                TimeSpan.FromSeconds(3)));
            var saved = parts.OpenRetainerMarket(1).Load();
            Check(saved.Count == 10 && saved.Any(sample => sample.Token == 99)
                && saved.All(sample => sample.Token != 64));
        }));
        test("Market-only cache restores owners without a normal inventory or roster cache", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            parts.OpenRetainerMarket(1).Save([Sample(at)]);
            using var source = new RetainerInventorySource(new(), parts, _ => null, _ => null, (_, _) => [], _ => null);
            source.SwitchScope(1);
            Check(source.Owners.Single() is { Name: null, InventoryCapturedAt: null, MarketCapturedAt: var captured } && captured == at);
            Check(source.Containers.Single().Container == 12002 && source.Containers.Single().Locations.Single().Quantity == 3);
        }));
        test("Market source captures without loaded retainer bags and survives close persistence and restore", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var trace = new DiagnosticTrace();
            var at = DateTimeOffset.UtcNow;
            using (var source = new RetainerInventorySource(trace, parts, _ => null, t => Context(t), (_, _) => [], t => Sample(t)))
            {
                source.SwitchScope(1);
                source.Refresh(at);
                source.Refresh(at.AddSeconds(2));
                Check(source.Containers.Single().Container == 12002 && source.Owners.Single(x => x.Alias == 1).MarketCapturedAt == at);
                Check(source.Owners.All(x => x.InventoryCapturedAt is null));
                source.Suspend();
                source.Tick(at.AddSeconds(5));
                Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.market.cache.saved"), TimeSpan.FromSeconds(3)));
            }
            using var restored = new RetainerInventorySource(trace, parts, _ => null, _ => null, (_, _) => [], _ => null);
            restored.SwitchScope(1);
            Check(restored.Containers.Single().Locations.Single().Quantity == 3);
            restored.SwitchScope(2);
            Check(restored.Containers.Count == 0);
        }));
        test("Market source rejects wrong owner and a visit switching during capture", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var context = Context(at);
            var wrong = true;
            using var source = new RetainerMarketSource(new(), new(root), t =>
{
    if (!wrong)
        context = Context(t, 56);
    return Sample(t, token: wrong ? 56ul : 55ul);
});
            source.SwitchScope(1);
            source.Refresh(at, context, () => context);
            source.Refresh(at.AddSeconds(2), context, () => context);
            Check(Present(source).Length == 0);
            wrong = false;
            context = Context(at);
            source.Refresh(at.AddSeconds(3), context, () => context);
            Check(Present(source).Length == 0);
        }));
        test("Market accepts checked replacement visits and read failures preserve old listings until confirmed removal", () => WithDirectory(root =>
        {
            var at = DateTimeOffset.UtcNow;
            var fail = false;
            var qty = 3L;
            var trace = new DiagnosticTrace();
            using var source = new RetainerMarketSource(trace, new(root), t => fail ? null : Sample(t, qty));
            source.SwitchScope(1);
            void Read(int seconds, uint obj = 1)
            {
                var context = Context(at.AddSeconds(seconds), obj: obj);
                source.Refresh(at.AddSeconds(seconds), context, () => context);
            }
            Read(0);
            Check(Present(source).Single().Locations.Single().Quantity == 3);
            qty = 4;
            Read(1, 2);
            Read(2, 2);
            Check(Present(source).Single().Locations.Single().Quantity == 4);
            Read(3, 2);
            Check(Present(source).Single().Locations.Single().Quantity == 4);
            fail = true;
            Read(5, 2);
            Check(Present(source).Single().Locations.Single().Quantity == 4);
            fail = false;
            qty = 0;
            Read(6, 2);
            Read(8, 2);
            Check(!Present(source).Single().Locations.Any());
            source.Tick(at.AddSeconds(10));
            Check(SpinWait.SpinUntil(
                () => trace.Events.Contains("inventory.retainer.market.cache.saved"),
                TimeSpan.FromSeconds(3)));
        }));
        test("Market source preserves cache on capture exception and forget rejects pending state", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            parts.OpenRetainerMarket(1).Save([Sample(at)]);
            using var source = new RetainerMarketSource(new(), parts, _ => throw new IOException("unavailable"));
            source.SwitchScope(1);
            var context = Context(at);
            source.Refresh(at, context, () => context);
            Check(Present(source).Single().Locations.Single().Quantity == 3);
            source.ForgetCurrentCache();
            parts.ClearInventoryCaches(1);
            Check(Present(source).Length == 0);
            source.Tick(at.AddSeconds(20));
            Check(parts.OpenRetainerMarket(1).Load().Count == 0);
        }));
        test("Market capture cannot overwrite future cache formats and can rebuild corrupt files after a real stable read", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var trace = new DiagnosticTrace();
            var path = parts.OpenRetainerMarket(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{\"schema\":99}");
            using (var source = new RetainerMarketSource(trace, parts, t => Sample(t)))
            {
                source.SwitchScope(1);
                var context = Context(at);
                source.Refresh(at, context, () => context);
                source.Refresh(at.AddSeconds(2), context, () => context);
                source.Tick(at.AddSeconds(5));
                Check(File.ReadAllText(path) == "{\"schema\":99}" && !trace.Events.Contains("inventory.retainer.market.cache.saved"));
            }
            File.WriteAllText(path, "corrupt");
            using (var source = new RetainerMarketSource(trace, parts, t => Sample(t)))
            {
                source.SwitchScope(1);
                var context = Context(at);
                source.Refresh(at, context, () => context);
                source.Refresh(at.AddSeconds(2), context, () => context);
                source.Tick(at.AddSeconds(5));
                Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.market.cache.saved"), TimeSpan.FromSeconds(3)));
            }
            Check(parts.OpenRetainerMarket(1).Load().Single().Slots[0].Quantity == 3);
        }));
        test("Market capture rebuilds syntactically valid damaged metadata after a stable sample", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var path = parts.OpenRetainerMarket(1).FilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{\"schema\":1}");
            var trace = new DiagnosticTrace();
            using var source = new RetainerMarketSource(trace, parts, t => Sample(t));
            source.SwitchScope(1);
            var context = Context(at);
            source.Refresh(at, context, () => context);
            source.Refresh(at.AddSeconds(2), context, () => context);
            source.Tick(at.AddSeconds(5));
            Check(SpinWait.SpinUntil(() => trace.Events.Contains("inventory.retainer.market.cache.saved"), TimeSpan.FromSeconds(3)));
            Check(parts.OpenRetainerMarket(1).Load().Single().Slots[0].Quantity == 3);
        }));
        test("Market capture cannot replace a foreign primary with a valid local backup", () => WithDirectory(root =>
        {
            var parts = new CharacterDataPartition(root);
            var at = DateTimeOffset.UtcNow;
            var store = parts.OpenRetainerMarket(1);
            store.Save([Sample(at)]);
            var original = File.ReadAllText(store.FilePath);
            var foreign = System.Text.Json.Nodes.JsonNode.Parse(original)!;
            foreign["scope"] = "another-character";
            File.WriteAllText(store.FilePath, foreign.ToJsonString());
            File.WriteAllText(store.FilePath + ".bak", original);
            var trace = new DiagnosticTrace();
            using (var source = new RetainerMarketSource(trace, parts, t => Sample(t)))
            {
                source.SwitchScope(1);
                Check(Present(source).Length == 0);
                var context = Context(at);
                source.Refresh(at, context, () => context);
                source.Refresh(at.AddSeconds(2), context, () => context);
                source.Tick(at.AddSeconds(5));
            }
            Check(File.ReadAllText(store.FilePath) == foreign.ToJsonString()
                && File.ReadAllText(store.FilePath + ".bak") == original
                && !trace.Events.Contains("inventory.retainer.market.cache.saved"));
        }));
    }
    private static void WithDirectory(Action<string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-market-source-" + Guid.NewGuid().ToString("N"));
        try
        {
            run(root);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
}
