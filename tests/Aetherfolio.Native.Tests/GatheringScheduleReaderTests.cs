using Aetherfolio.Core;
using Aetherfolio.Game;

internal static class GatheringScheduleReaderTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Level14 coordinates can complete an unassigned gathering territory but never override a real conflict", () =>
        {
            Require(GatheringSourceReader.AcceptExactLocation(152, 5, 12, 152, 5, 152, 100, 10, 20, 30));
            Require(GatheringSourceReader.AcceptExactLocation(1, 0, 0, 152, 5, 152, 100, 10, 20, 30));
            Require(GatheringSourceReader.AcceptExactLocation(0, 0, 0, 152, 5, 152, 100, 10, 20, 30));
            Require(!GatheringSourceReader.AcceptExactLocation(153, 6, 13, 152, 5, 152, 100, 10, 20, 30));
            Require(!GatheringSourceReader.AcceptExactLocation(153, 0, 13, 152, 5, 152, 100, 10, 20, 30));
            Require(!GatheringSourceReader.AcceptExactLocation(153, 6, 0, 152, 5, 152, 100, 10, 20, 30));
        });
        test("Exact gathering coordinates require a valid matching map and finite bounded positions", () =>
        {
            Require(!GatheringSourceReader.AcceptExactLocation(1, 0, 0, 0, 5, 0, 100, 10, 20, 30));
            Require(!GatheringSourceReader.AcceptExactLocation(1, 0, 0, 152, 0, 152, 100, 10, 20, 30));
            Require(!GatheringSourceReader.AcceptExactLocation(1, 0, 0, 152, 5, 153, 100, 10, 20, 30));
            Require(!GatheringSourceReader.AcceptExactLocation(1, 0, 0, 152, 5, 152, 0, 10, 20, 30));
            Require(!GatheringSourceReader.AcceptExactLocation(1, 0, 0, 152, 5, 152, 100, float.NaN, 20, 30));
            Require(!GatheringSourceReader.AcceptExactLocation(1, 0, 0, 152, 5, 152, 100, 10, float.PositiveInfinity, 30));
            Require(!GatheringSourceReader.AcceptExactLocation(1, 0, 0, 152, 5, 152, 100, 10, 20, -100001));
        });
        test("Gathering area maps require a unique territory or matching subregion and never guess a floor", () =>
        {
            Require(GatheringSourceReader.SelectAreaMap(1, 0, [new(10, 1, 0)]) == 10);
            Require(GatheringSourceReader.SelectAreaMap(1, 20, [new(10, 1, 0), new(11, 1, 20)]) == 11);
            Require(GatheringSourceReader.SelectAreaMap(1, 0, [new(10, 1, 0), new(11, 1, 0)]) is null);
            Require(GatheringSourceReader.SelectAreaMap(1, 20, [new(10, 1, 20), new(11, 1, 20)]) is null);
            Require(GatheringSourceReader.SelectAreaMap(1, 20, [new(10, 2, 20)]) is null);
            Require(GatheringSourceReader.SelectAreaMap(0, 0, [new(10, 0, 0)]) is null);
            Require(GatheringSourceReader.SelectAreaMap(1, 0, []) is null);
        });
        test("Gathering territory classification requires an existing content condition relation", () =>
        {
            Require(!GatheringSourceReader.IsSpecialContentTerritory(0, false));
            Require(!GatheringSourceReader.IsSpecialContentTerritory(722, false));
            Require(GatheringSourceReader.IsSpecialContentTerritory(722, true));
        });
        test("Static rare tables decode two-hour and three-hour durations independently for all windows", () =>
        {
            var schedule = GatheringScheduleReader.Decode(65535, 65535, 1, [1000, 2200, 100], [160, 160, 300]);
            Require(schedule.Kind == GatheringScheduleKind.Timed
                && schedule.Windows.SequenceEqual(new GatheringTimeWindow[] { new(60, 180), new(600, 120), new(1320, 120) }));
            var midnight = GatheringScheduleReader.Decode(65535, 65535, 1, [0, 1200, 65535], [160, 160, 0]);
            Require(midnight.Windows.SequenceEqual(new GatheringTimeWindow[] { new(0, 120), new(720, 120) }));
        });
        test("Ephemeral schedules preserve midnight crossing and the all-day zero pair", () =>
        {
            var crossing = GatheringScheduleReader.Decode(2000, 0, 0, [], []);
            Require(crossing.Kind == GatheringScheduleKind.Ephemeral && crossing.Windows.Single() == new GatheringTimeWindow(1200, 240));
            Require(GatheringScheduleReader.Decode(400, 800, 0, [], []).Windows.Single() == new GatheringTimeWindow(240, 240));
            Require(GatheringScheduleReader.Decode(0, 0, 0, [], []).Windows.Single() == new GatheringTimeWindow(0, 1440));
            Require(GatheringScheduleReader.Decode(2000, 2400, 0, [], []).Windows.Single() == new GatheringTimeWindow(1200, 240));
        });
        test("Absent rare timing is distinct from unknown or contradictory static definitions", () =>
        {
            Require(ReferenceEquals(GatheringScheduleReader.Decode(65535, 65535, 0, [], []), GatheringSchedule.NoTimeRestriction));
            Unknown(65535, 65535, 1, [65535, 65535, 65535], [0, 0, 0]);
            Unknown(65535, 0, 0, [], []);
            Unknown(0, 65535, 0, [], []);
            Unknown(0, 0, 1, [0, 1200, 65535], [160, 160, 0]);
            Unknown(400, 400, 0, [], []);
        });
        test("Unverified rare duration or malformed entry invalidates the whole schedule rather than hiding a window", () =>
        {
            Unknown(65535, 65535, 1, [0, 1200, 65535], [160, 120, 0]);
            Unknown(65535, 65535, 1, [0, 65535, 65535], [160, 160, 0]);
            Unknown(65535, 65535, 1, [0, 1200, 65535], [160, 0, 0]);
            Unknown(65535, 65535, 1, [0, 1200], [160, 160]);
            Unknown(65535, 65535, 1, [0, 1200, 65535], [160, 160]);
        });
        test("Out-of-range static clocks do not become plausible gathering times", () =>
        {
            foreach (var invalid in new ushort[] { 60, 199, 2360, 2400, 65534 })
            {
                Unknown(65535, 65535, 1, [invalid, 65535, 65535], [160, 0, 0]);
                Unknown(invalid, 0, 0, [], []);
            }
            Unknown(0, 2460, 0, [], []);
        });
    }
    private static void Unknown(ushort start, ushort end, uint rare, ushort[] starts, ushort[] durations)
        => Require(ReferenceEquals(GatheringScheduleReader.Decode(start, end, rare, starts, durations), GatheringSchedule.Unknown));
    private static void Require(bool value)
    {
        if (!value)
            throw new Exception("Gathering time decoder assertion failed.");
    }
}
