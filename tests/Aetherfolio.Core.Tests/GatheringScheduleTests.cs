using Aetherfolio.Core;

internal static class GatheringScheduleTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Gathering schedules freeze caller windows and share facts across item relationships", () =>
        {
            var windows = new List<GatheringTimeWindow> { new(1320, 180), new(600, 120) };
            var schedule = GatheringSchedule.Create(GatheringScheduleKind.Timed, windows);
            windows.Clear();
            var sources = new[] { Source(10), Source(11) };
            ItemGatheringSource Source(uint id) => new(id, 1, 2, 3, "节点", "采矿", 100,
                null, null, 0, false, false, new(1, 1, 0, 0, 0, "地区"), GatheringLocationKind.Node, schedule);
            var knowledge = new ItemKnowledgeIndex([], [], gathering: sources);
            Require(ReferenceEquals(knowledge.Gathering(10)[0].Schedule, knowledge.Gathering(11)[0].Schedule));
            Require(schedule.Windows.Count == 2 && schedule.Windows[0].StartMinute == 600
                && schedule.Windows[1].EndMinute == 60);
            try
            {
                ((IList<GatheringTimeWindow>)schedule.Windows)[0] = new(0, 1);
            }
            catch (NotSupportedException)
            {
                return;
            }
            throw new Exception("Schedule windows were mutable.");
        });
        test("Gathering relationships keep schedules without coordinates and reject contradictory location evidence", () =>
        {
            var source = new ItemGatheringSource(10, 1, 2, 3, "地区", "采矿", 100, null, null, 0, false, false,
                null, GatheringLocationKind.Unknown, GatheringSchedule.Create(GatheringScheduleKind.Timed, [new(0, 120)]));
            var knowledge = new ItemKnowledgeIndex([], [], gathering: [source]);
            Require(knowledge.Gathering(10).Single() == source);
            var location = new GameMapLocation(1, 1, 0, 0, 0, "地区");
            Reject(() => new ItemKnowledgeIndex([], [], gathering: [source with { Location = location }]));
            Reject(() => new ItemKnowledgeIndex([], [], gathering: [source with { LocationKind = GatheringLocationKind.Node }]));
            Reject(() => new ItemKnowledgeIndex([], [], gathering: [source with { Location = location, LocationKind = (GatheringLocationKind)99 }]));
            var area = source with
            {
                Location = location,
                LocationKind = GatheringLocationKind.AreaReference
            };
            Require(new ItemKnowledgeIndex([], [], gathering: [area]).Gathering(10).Single().LocationKind == GatheringLocationKind.AreaReference);
            var communityReference = area with
            {
                LocationKind = GatheringLocationKind.CommunityNodeReference
            };
            Require(new ItemKnowledgeIndex([], [], gathering: [communityReference]).Gathering(10).Single()
                .LocationKind == GatheringLocationKind.CommunityNodeReference);
        });
        test("Gathering schedules reject invalid clocks durations modes and unbounded windows", () =>
        {
            foreach (var window in new[] { new GatheringTimeWindow(-1, 120), new(1440, 120), new(0, 0), new(0, 1441) })
                Reject(() => GatheringSchedule.Create(GatheringScheduleKind.Timed, [window]));
            Reject(() => GatheringSchedule.Create(GatheringScheduleKind.Unknown, [new(0, 120)]));
            Reject(() => GatheringSchedule.Create(GatheringScheduleKind.Timed, []));
            Reject(() => GatheringSchedule.Create(GatheringScheduleKind.Timed, Enumerable.Repeat(new GatheringTimeWindow(0, 120), 4).ToArray()));
            Reject(() => GatheringSchedule.Create(GatheringScheduleKind.Ephemeral, [new(0, 120), new(120, 120)]));
            Require(GatheringSchedule.Unknown.Windows.Count == 0 && GatheringSchedule.NoTimeRestriction.Windows.Count == 0);
        });
    }
    private static void Reject(Action action)
    {
        try
        {
            action();
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new Exception("Invalid schedule was accepted.");
    }
    private static void Require(bool value)
    {
        if (!value)
            throw new Exception("Gathering schedule assertion failed.");
    }
}
