using Aetherfolio.Core;

static class GameReadinessTests
{
    public static void Register(Action<string, Action> test)
    {
        void Check(bool value)
        {
            if (!value)
                throw new Exception("Readiness gate assertion failed.");
        }
        var start = DateTimeOffset.UnixEpoch;
        test("Runtime reads require a stable session and nonzero territory", () =>
        {
            var gate = new GameReadinessGate();
            gate.Observe(start, true, false, 0, 0);
            Check(!gate.CanRead);
            gate.Observe(start, true, false, 10, 0);
            Check(!gate.CanRead);
            gate.Observe(start.AddSeconds(1.9), true, false, 10, 0);
            Check(!gate.CanRead);
            gate.Observe(start.AddSeconds(2), true, false, 10, 0);
            Check(gate.CanRead);
            gate.Observe(start.AddSeconds(3), false, false, 10, 0);
            Check(!gate.CanRead);
        });
        test("Duty transition restarts settling after the last loading observation", () =>
        {
            var gate = new GameReadinessGate();
            gate.Observe(start, true, false, 10, 0);
            gate.Observe(start.AddSeconds(3), true, false, 10, 0);
            Check(gate.CanRead);
            gate.Observe(start.AddSeconds(4), true, true, 10, 0);
            Check(!gate.CanRead);
            gate.Observe(start.AddSeconds(20), true, true, 10, 0);
            Check(!gate.CanRead);
            gate.Observe(start.AddSeconds(21), true, false, 10, 0);
            Check(!gate.CanRead);
            gate.Observe(start.AddSeconds(22), true, false, 10, 0);
            Check(!gate.CanRead);
            gate.Observe(start.AddSeconds(23), true, false, 10, 0);
            Check(gate.CanRead);
        });
        test("Territory and instance changes block even without a loading flag", () =>
        {
            var gate = new GameReadinessGate();
            gate.Observe(start, true, false, 10, 1);
            gate.Observe(start.AddSeconds(3), true, false, 10, 1);
            Check(gate.CanRead);
            gate.Observe(start.AddSeconds(4), true, false, 10, 2);
            Check(!gate.CanRead);
            gate.Observe(start.AddSeconds(6), true, false, 10, 2);
            Check(gate.CanRead);
            gate.Observe(start.AddSeconds(7), true, false, 11, 2);
            Check(!gate.CanRead);
            gate.Reset();
            Check(!gate.CanRead);
            gate.Observe(start.AddSeconds(20), true, false, 11, 2);
            Check(!gate.CanRead);
        });
        test("Index construction and queries support cooperative cancellation", () =>
        {
            using var cancellation = new CancellationTokenSource();
            IEnumerable<CatalogItem> Catalog()
            {
                for (uint i = 1; i <= 300; i++)
                {
                    if (i == 100)
                        cancellation.Cancel();
                    yield return new(i, "synthetic", "", false);
                }
            }
            try
            {
                _ = new ItemBrowser(Catalog(), new("test", "", DataQuality.Unknown), [], new(), cancellationToken: cancellation.Token);
            }
            catch (OperationCanceledException)
            {
                var index = new ItemBrowser([], new("test", "", DataQuality.Unknown), [], new());
                try
                {
                    index.Query(new(), cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            throw new Exception("Canceled work did not stop.");
        });
    }
}
