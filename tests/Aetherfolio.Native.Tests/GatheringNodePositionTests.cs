using System.Text;

using Aetherfolio.Core;
using Aetherfolio.Game;

internal static class GatheringNodePositionTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Pinned gathering references stay bounded and parse the embedded dataset", () =>
        {
            var references = GatheringNodePositionReader.ReadEmbedded(CancellationToken.None);
            Require(references.Count is > 4000 and <= GatheringNodePositionReader.MaximumPoints);
            Require(references.Values.Sum(x => x.Length) is > 6000 and <= GatheringNodePositionReader.MaximumPositions);
            Require(references.All(x => x.Key != 0 && x.Value.Length is > 0 and <= 32));
        });
        test("Reference parser deduplicates positions while enforcing byte, point and total-position budgets", () =>
        {
            using var duplicate = StreamFor("""{"1":[{"X":1,"Y":2,"Z":3},{"X":1,"Y":2,"Z":3}]}""");
            Require(GatheringNodePositionReader.Read(duplicate, CancellationToken.None)[1].Length == 1);
            Reject(new string(' ', 1_000_001));
            var point = """[{"X":1,"Y":2,"Z":3}]""";
            Reject("{" + string.Join(",", Enumerable.Range(1, GatheringNodePositionReader.MaximumPoints + 1)
                .Select(i => $"\"{i}\":{point}")) + "}");
            var positions = "[" + string.Join(",", Enumerable.Repeat("""{"X":1,"Y":2,"Z":3}""", 31)) + "]";
            Reject("{" + string.Join(",", Enumerable.Range(1, 970).Select(i => $"\"{i}\":{positions}")) + "}");
        });
        test("Gathering reference parser rejects malformed, duplicate and over-budget records", () =>
        {
            Reject("""{"1":[{"X":1,"Y":2,"Z":3,"Extra":4}]}""");
            Reject("""{"1":[{"X":1,"Y":2}]}""");
            Reject("""{"1":[{"X":1,"X":2,"Y":2,"Z":3}]}""");
            Reject("""{"01":[{"X":1,"Y":2,"Z":3}],"1":[{"X":2,"Y":3,"Z":4}]}""");
            Reject("""{"0":[{"X":1,"Y":2,"Z":3}]}""");
            Reject("""{"1":[{"X":1e100,"Y":2,"Z":3}]}""");
            Reject("""{"1":[{"X":5001,"Y":2,"Z":3}]}""");
            Reject("""[]""");
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            using var cancelledStream = StreamFor("""{"1":[{"X":1,"Y":2,"Z":3}]}""");
            try
            {
                GatheringNodePositionReader.Read(cancelledStream, cancelled.Token);
                throw new Exception("Cancelled read was accepted.");
            }
            catch (OperationCanceledException) { }
        });
        test("Community node references require matching game map and area-radius evidence", () =>
        {
            var positions = new[] { new GatheringNodePosition(100, 15, -50), new GatheringNodePosition(1000, 0, 1000) };
            var resolved = GatheringNodePositionReader.Resolve(1, 2, 1, 100, "Map", 90, -60, 20, positions);
            Require(resolved == new GameMapLocation(1, 2, 100, 15, -50, "Map"));
            Require(GatheringNodePositionReader.Resolve(1, 2, 3, 100, "Map", 90, -60, 20, positions) is null);
            Require(GatheringNodePositionReader.Resolve(1, 2, 1, 0, "Map", 90, -60, 20, positions) is null);
            Require(GatheringNodePositionReader.Resolve(1, 2, 1, 100, "Map", 90, -60, 20,
                [new(115, 15, -60)]) is not null);
            Require(GatheringNodePositionReader.Resolve(1, 2, 1, 100, "Map", 90, -60, 20,
                [new(115.01f, 15, -60)]) is null);
            Require(GatheringNodePositionReader.Resolve(1, 2, 1, 100, "Map", 90, -60, 0, positions) is null);
            Require(GatheringNodePositionReader.Resolve(1, 2, 1, 100, "Map", float.NaN, -60, 20, positions) is null);
        });
    }

    private static MemoryStream StreamFor(string value) => new(Encoding.UTF8.GetBytes(value));

    private static void Reject(string value)
    {
        try
        {
            using var stream = StreamFor(value);
            GatheringNodePositionReader.Read(stream, CancellationToken.None);
            throw new Exception("Invalid reference data was accepted.");
        }
        catch (InvalidDataException) { }
    }

    private static void Require(bool value)
    {
        if (!value)
            throw new Exception("Gathering node position assertion failed.");
    }
}
