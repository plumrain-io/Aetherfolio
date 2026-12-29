using Aetherfolio.Core;

internal static class NotebookNavigationTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Notebook navigation assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Only known notebook conflicts are blocked by activity", () =>
        {
            for (var flags = 0; flags < 64; flags++)
            {
                var activity = (NotebookActivity)flags;
                var transition = (flags & 32) != 0;
                Check(NotebookNavigation.BlockedBy(NotebookKind.Crafting, activity)
                    == (transition ? NotebookBlockReason.Transition : (flags & 1) != 0 ? NotebookBlockReason.Crafting : NotebookBlockReason.None));
                Check(NotebookNavigation.BlockedBy(NotebookKind.Gathering, activity)
                    == (transition ? NotebookBlockReason.Transition : NotebookBlockReason.None));
            }
        });
        test("Gathering notebook index freezes bounded ordinary item IDs without truncating large IDs", () =>
        {
            var input = new List<uint> { 0, 1, 7, 8, 9, 9, 65535, 65536, uint.MaxValue };
            var index = new GatheringNotebookIndex(input);
            input.Clear();
            input.Add(10);
            Check(new uint[] { 1, 7, 8, 9, 65535 }.All(index.Contains));
            Check(new uint[] { 0, 2, 10, 65534, 65536, uint.MaxValue }.All(x => !index.Contains(x)));
        });
        test("Notebook membership survives non-recordable entries and missing evidence never produces an incomplete item", () =>
        {
            var index = new GatheringNotebookIndex([(32976, 10604), (43919, 10189), (39909, 731), (39910, 732),
                (5106, 75), (10, 817), (11, 12000), (12, 75), (12, 12000), (13, 10604), (13, 731)],
                id => id switch { 10604 or 10189 => false, 75 or 731 or 732 or 817 => true, _ => null });
            var calls = new List<ushort>();
            bool Gathered(ushort id)
            {
                calls.Add(id);
                return id == 732;
            }
            Check(index.HasRecordableEntries && index.Contains(32976) && index.Contains(43919) && index.Contains(11));
            Check(index.Completion(32976) == GatheringCompletion.NotTracked
                && index.Completion(43919, Gathered) == GatheringCompletion.NotTracked
                && index.Completion(5106) == GatheringCompletion.Unknown
                && index.Completion(11, Gathered) == GatheringCompletion.Unknown && calls.Count == 0);
            Check(index.Completion(39909, Gathered) == GatheringCompletion.Incomplete
                && index.Completion(39910, Gathered) == GatheringCompletion.Complete
                && index.Completion(10, Gathered) == GatheringCompletion.Incomplete
                && calls.SequenceEqual(new ushort[] { 731, 732, 817 }));
            Check(index.Completion(12, Gathered) == GatheringCompletion.Unknown
                && index.Completion(12, id => id == 75) == GatheringCompletion.Complete
                && index.Completion(13, Gathered) == GatheringCompletion.Incomplete);
            var noProfile = new GatheringNotebookIndex([(5106, 75)]);
            Check(!noProfile.HasRecordableEntries && noProfile.Contains(5106)
                && noProfile.Completion(5106, Gathered) == GatheringCompletion.Unknown);
            var onlyUntracked = new GatheringNotebookIndex([(32976, 10604)], _ => false);
            Check(!onlyUntracked.HasRecordableEntries && onlyUntracked.Completion(32976) == GatheringCompletion.NotTracked);
        });
        test("Gathering completion chunks accumulate into one immutable full snapshot", () =>
        {
            var progress = new GatheringCompletionAccumulator(4);
            progress.Set(0, GatheringCompletion.Complete);
            progress.Set(1, GatheringCompletion.Incomplete);
            Check(!progress.IsComplete);
            try
            {
                progress.Complete();
                throw new Exception("Partial gathering progress was published.");
            }
            catch (InvalidOperationException) { }
            progress.Set(2, GatheringCompletion.Unknown);
            progress.Set(3, GatheringCompletion.Complete);
            var snapshot = progress.Complete();
            Check(progress.IsComplete && snapshot.SequenceEqual([
                GatheringCompletion.Complete, GatheringCompletion.Incomplete,
                GatheringCompletion.Unknown, GatheringCompletion.Complete]));
            Check(!ReferenceEquals(snapshot, progress.Complete()));
        });
    }
}
