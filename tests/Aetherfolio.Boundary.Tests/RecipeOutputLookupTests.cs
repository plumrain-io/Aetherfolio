using Aetherfolio.Infrastructure;

static class RecipeOutputLookupTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Recipe lookup assertion failed.");
    }
    private static void Pump(RecipeOutputLookup lookup, Func<bool> ready, DateTimeOffset now)
        => Check(SpinWait.SpinUntil(() =>
{
    lookup.Tick(true, now);
    return ready();
}, 3000));

    public static void Register(Action<string, Action> test)
    {
        test("Recipe lookup only queues from UI and caches positive and negative answers off thread", () =>
        {
            var scope = new BackgroundWorkScope();
            var calls = 0;
            var caller = Environment.CurrentManagedThreadId;
            var lookup = new RecipeOutputLookup(scope, (ids, _) =>
            {
                Check(Environment.CurrentManagedThreadId != caller);
                Interlocked.Increment(ref calls);
                return ids.ToDictionary(x => x, x => x == 20 ? 2 : 0);
            }, _ => throw new Exception("Unexpected failure"));
            var now = DateTimeOffset.UtcNow;
            try
            {
                for (var i = 0; i < 100; i++)
                    Check(lookup.CountFor(20, now) is null);
                lookup.CountFor(21, now);
                Check(calls == 0 && lookup.PendingCount == 2);
                lookup.Tick(false, now);
                Check(calls == 0);
                Pump(lookup, () => lookup.CachedCount == 2, now);
                Check(lookup.CountFor(20, now) == 2 && lookup.CountFor(21, now) == 0 && calls == 1);
                lookup.Tick(true, now.AddSeconds(31));
                Check(lookup.CachedCount == 0 && lookup.PendingCount == 0);
            }
            finally
            {
                lookup.Reset();
                scope.Stop(TimeSpan.FromSeconds(2));
            }
        });
        test("Activity cancellation rejects even a worker that returns late and waits before retrying", () =>
        {
            var scope = new BackgroundWorkScope();
            using var started = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var calls = 0;
            var lookup = new RecipeOutputLookup(scope, (ids, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                {
                    started.Set();
                    release.Wait(TimeSpan.FromSeconds(3));
                }
                return ids.ToDictionary(x => x, _ => 3);
            }, _ => { });
            var now = DateTimeOffset.UtcNow;
            try
            {
                lookup.CountFor(20, now);
                lookup.Tick(true, now);
                Check(started.Wait(TimeSpan.FromSeconds(2)));
                lookup.Tick(false, now);
                lookup.Tick(true, now);
                Check(calls == 1);
                release.Set();
                Pump(lookup, () => calls >= 2 && lookup.CachedCount == 1, now);
                Check(lookup.CountFor(20, now) == 3);
            }
            finally
            {
                release.Set();
                lookup.Reset();
                scope.Stop(TimeSpan.FromSeconds(2));
            }
        });
        test("Scope reset drops pending identities and late results without requeueing old requests", () =>
        {
            var scope = new BackgroundWorkScope();
            using var started = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var lookup = new RecipeOutputLookup(scope, (ids, _) =>
            {
                started.Set();
                release.Wait(TimeSpan.FromSeconds(3));
                return ids.ToDictionary(x => x, _ => 4);
            }, _ => { });
            var now = DateTimeOffset.UtcNow;
            try
            {
                lookup.CountFor(20, now);
                lookup.Tick(true, now);
                Check(started.Wait(TimeSpan.FromSeconds(2)));
                lookup.Reset();
                release.Set();
                scope.Stop(TimeSpan.FromSeconds(2));
                lookup.Tick(true, now);
                Check(lookup.CachedCount == 0 && lookup.PendingCount == 0);
            }
            finally
            {
                release.Set();
                lookup.Reset();
                scope.Stop(TimeSpan.FromSeconds(2));
            }
        });
        test("Recipe lookup bounds its queue and cache and drains successful batches without cooldown", () =>
        {
            var scope = new BackgroundWorkScope();
            var lookup = new RecipeOutputLookup(scope, (ids, _) => ids.ToDictionary(x => x, _ => 1), _ => { });
            var now = DateTimeOffset.UtcNow;
            try
            {
                for (uint id = 1; id < 1000; id++)
                    lookup.CountFor(id, now);
                Check(lookup.PendingCount == 256);
                Pump(lookup, () => lookup.PendingCount == 0, now);
                Check(lookup.CachedCount == 256);
                lookup.CountFor(1000, now);
                Pump(lookup, () => lookup.PendingCount == 0, now);
                Check(lookup.CachedCount == 256 && lookup.CountFor(1000, now) == 1);
            }
            finally
            {
                lookup.Reset();
                scope.Stop(TimeSpan.FromSeconds(2));
            }
        });
        test("Unavailable lookup results stay unknown and are throttled without poisoning the cache", () =>
        {
            var scope = new BackgroundWorkScope();
            var calls = 0;
            var lookup = new RecipeOutputLookup(scope, (_, _) =>
            {
                Interlocked.Increment(ref calls);
                return new Dictionary<uint, int>();
            }, _ => { });
            var now = DateTimeOffset.UtcNow;
            try
            {
                lookup.CountFor(20, now);
                lookup.Tick(true, now);
                Check(SpinWait.SpinUntil(() => Volatile.Read(ref calls) == 1, 2000));
                for (var i = 0; i < 1000; i++)
                    lookup.Tick(true, now);
                Check(calls == 1 && lookup.CountFor(20, now) is null && lookup.CachedCount == 0);
            }
            finally
            {
                lookup.Reset();
                scope.Stop(TimeSpan.FromSeconds(2));
            }
        });
        test("Malformed partial recipe counts remain unknown with cooldown and ignore unsolicited identities", () =>
        {
            var scope = new BackgroundWorkScope();
            var calls = 0;
            var lookup = new RecipeOutputLookup(scope, (ids, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    return new Dictionary<uint, int> { [20] = -1, [21] = 2, [999] = 5 };
                return ids.ToDictionary(x => x, _ => 3);
            }, _ => { });
            var now = DateTimeOffset.UtcNow;
            try
            {
                lookup.CountFor(20, now);
                lookup.CountFor(21, now);
                Pump(lookup, () => lookup.CachedCount == 1, now);
                Check(lookup.CountFor(20, now) is null && lookup.CountFor(21, now) == 2);
                Check(lookup.PendingCount == 1 && lookup.CountFor(999, now) is null);
                for (var i = 0; i < 1000; i++)
                    lookup.Tick(true, now);
                Check(calls == 1);
                var later = now.AddSeconds(31);
                lookup.CountFor(20, later);
                Pump(lookup, () => lookup.PendingCount == 0, later);
                Check(calls == 2 && lookup.CountFor(20, later) == 3 && lookup.CountFor(999, later) == 3);
            }
            finally
            {
                lookup.Reset();
                scope.Stop(TimeSpan.FromSeconds(2));
            }
        });
        test("Recipe lookup isolates failing diagnostics and can recover after its retry interval", () =>
        {
            var scope = new BackgroundWorkScope();
            var calls = 0;
            var failures = 0;
            var lookup = new RecipeOutputLookup(scope, (ids, _) =>
            {
                if (Interlocked.Increment(ref calls) == 1)
                    throw new IOException("Unavailable index");
                return ids.ToDictionary(x => x, _ => 1);
            }, _ =>
{
    failures++;
    throw new InvalidOperationException("Unavailable diagnostic sink");
});
            var now = DateTimeOffset.UtcNow;
            try
            {
                lookup.CountFor(20, now);
                Pump(lookup, () => failures == 1, now);
                Check(lookup.CachedCount == 0 && lookup.PendingCount == 1);
                for (var i = 0; i < 1000; i++)
                    lookup.Tick(true, now);
                Check(calls == 1);
                var later = now.AddSeconds(31);
                lookup.CountFor(20, later);
                Pump(lookup, () => lookup.CachedCount == 1, later);
                Check(calls == 2 && failures == 1 && lookup.CountFor(20, later) == 1);
            }
            finally
            {
                lookup.Reset();
                scope.Stop(TimeSpan.FromSeconds(2));
            }
        });
    }
}
