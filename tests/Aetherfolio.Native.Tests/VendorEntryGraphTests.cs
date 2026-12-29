using Aetherfolio.Core;
using Aetherfolio.Game;

static class VendorEntryGraphTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Vendor entry route assertion failed.");
    }
    private static VendorConditionReference Quest(uint id) => new(VendorConditionKind.EntryQuest, id, "任务" + id);
    public static void Register(Action<string, Action> test)
    {
        test("Vendor category job restriction stays on its own path even when its ID equals the quest ID", () =>
        {
            var graph = new VendorEntryGraph<int>();
            graph.AddRoot(1);
            graph.SetQuest(1, Quest(10));
            graph.AddLink(1, 2);
            graph.SetRequirement(2, new(VendorConditionKind.ClassJobCategory, 10, "生产职业"));
            graph.AddLink(2, 4);
            graph.AddRoot(3);
            graph.AddLink(3, 4);
            var routes = graph.Resolve(default)[4];
            Check(!routes.Incomplete && routes.Paths.Count == 2);
            Check(routes.Paths.Any(x => x.Requirements.Count == 0));
            var restricted = routes.Paths.Single(x => x.Requirements.Count != 0).Requirements;
            Check(restricted.Count == 2 && restricted.Any(x => x.Kind == VendorConditionKind.ClassJobCategory)
                && restricted.Any(x => x.Kind == VendorConditionKind.EntryQuest));
        });
        test("Vendor routes keep sibling quests separate and preserve a late alternative path", () =>
        {
            var graph = new VendorEntryGraph<int>();
            graph.AddRoot(1);
            graph.AddRoot(2);
            graph.SetQuest(1, Quest(10));
            graph.SetQuest(2, Quest(20));
            Check(graph.AddLink(1, 3));
            Check(graph.AddLink(2, 4));
            Check(!graph.AddLink(2, 3));
            var result = graph.Resolve(default);
            Check(result[3].Paths.Count == 2 && result[3].Paths.All(x => x.Requirements.Count == 1));
            Check(result[4].Paths.Single().Requirements.Single().Id == 20 && !result[4].Incomplete);
        });
        test("Vendor routes preserve direct and indirect entries and bound cycles", () =>
        {
            var graph = new VendorEntryGraph<int>();
            graph.AddRoot(1);
            graph.AddLink(1, 2);
            graph.SetQuest(1, Quest(10));
            graph.AddLink(2, 3);
            graph.SetQuest(2, Quest(20));
            graph.AddLink(2, 1);
            graph.AddRoot(3);
            var paths = graph.Resolve(default)[3];
            Check(!paths.Incomplete && paths.Paths.Count == 2);
            Check(paths.Paths.Any(x => x.Requirements.Count == 0));
            Check(paths.Paths.Single(x => x.Requirements.Count != 0).Requirements.Select(x => x.Id).SequenceEqual([10u, 20u]));
        });
        test("Vendor routes deduplicate equal quest sets without losing downstream reachability", () =>
        {
            var graph = new VendorEntryGraph<int>();
            graph.AddRoot(1);
            graph.AddRoot(2);
            graph.SetQuest(1, Quest(10));
            graph.SetQuest(2, Quest(10));
            graph.AddLink(1, 3);
            graph.AddLink(2, 3);
            graph.AddLink(3, 4);
            var paths = graph.Resolve(default)[4];
            Check(!paths.Incomplete && paths.Paths.Single().Requirements.Single().Id == 10);
        });
        test("Vendor routes expose node path and quest limits instead of silently reporting no conditions", () =>
        {
            var nodes = new VendorEntryGraph<int>();
            nodes.AddRoot(0);
            for (var i = 1; i <= VendorEntryGraph<int>.MaximumNodes; i++)
                nodes.AddLink(0, i);
            Check(nodes.Resolve(default).Count == VendorEntryGraph<int>.MaximumNodes);
            Check(nodes.Resolve(default).Values.All(x => x.Incomplete));
            var paths = new VendorEntryGraph<int>();
            for (var i = 1; i <= VendorEntryRoutes.MaximumPaths + 1; i++)
            {
                paths.AddRoot(i);
                paths.SetQuest(i, Quest((uint)i));
                paths.AddLink(i, 100);
            }
            var result = paths.Resolve(default)[100];
            Check(result.Incomplete && result.Paths.Count == VendorEntryRoutes.MaximumPaths);
            var quests = new VendorEntryGraph<int>();
            quests.AddRoot(1);
            for (var i = 1; i <= VendorEntryPath.MaximumRequirements + 1; i++)
            {
                quests.SetQuest(i, Quest((uint)i));
                quests.AddLink(i, i + 1);
            }
            Check(quests.Resolve(default)[6].Incomplete && quests.Resolve(default)[6].Paths.Count == 0);
        });
        test("Vendor route traversal observes cancellation before publishing results", () =>
        {
            var graph = new VendorEntryGraph<int>();
            graph.AddRoot(1);
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            try
            {
                graph.Resolve(stop.Token);
                throw new Exception("Cancellation was ignored.");
            }
            catch (OperationCanceledException) { }
        });
        test("Vendor graph bounds dense duplicate paths edges and work while sharing empty route snapshots", () =>
        {
            var graph = new VendorEntryGraph<int>();
            graph.AddRoot(0);
            for (var i = 1; i <= 70; i++)
                graph.AddLink(0, i);
            for (var i = 1; i <= 70; i++)
                for (var j = 1; j <= 70; j++)
                    graph.AddLink(i, j);
            var dense = graph.Resolve(default);
            Check(dense.Count == 71 && dense.Values.All(x => x.Incomplete));
            var empty = new VendorEntryGraph<int>();
            empty.AddRoot(0);
            empty.AddLink(0, 1);
            var routes = empty.Resolve(default);
            Check(ReferenceEquals(routes[0], VendorEntryRoutes.Empty) && ReferenceEquals(routes[0], routes[1]));
        });
    }
}
