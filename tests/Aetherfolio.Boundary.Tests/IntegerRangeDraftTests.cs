using Aetherfolio.UI;

static class IntegerRangeDraftTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Range draft preserves intermediate digits until Enter or focus loss commits them", () =>
        {
            var draft = new IntegerRangeDraft();
            int lower = 50, upper = 100;
            draft.Synchronize(lower, upper);
            draft.UpperText = "8";
            draft.Synchronize(lower, upper);
            Check(draft.UpperText == "8" && lower == 50 && upper == 100);
            draft.UpperText = "80";
            Check(draft.Commit(false, ref lower, ref upper, 1, 100));
            Check(lower == 50 && upper == 80 && draft.UpperText == "80");
        });
        test("Range commits clamp the edited bound without moving its peer or crossing page limits", () =>
        {
            var draft = new IntegerRangeDraft();
            int lower = 20, upper = 70;
            draft.Synchronize(lower, upper);
            draft.LowerText = "99";
            Check(draft.Commit(true, ref lower, ref upper, 1, 100) && lower == 70 && upper == 70);
            draft.UpperText = "2";
            Check(!draft.Commit(false, ref lower, ref upper, 1, 100) && upper == 70 && draft.UpperText == "70");
            draft.UpperText = "999";
            Check(draft.Commit(false, ref lower, ref upper, 1, 100) && upper == 100);
            draft.LowerText = "0";
            Check(draft.Commit(true, ref lower, ref upper, 1, 100) && lower == 1);
        });
        test("Range empty and invalid inputs restore defined bounds or last committed values", () =>
        {
            var draft = new IntegerRangeDraft();
            int lower = 20, upper = 80;
            draft.Synchronize(lower, upper);
            draft.LowerText = "";
            Check(draft.Commit(true, ref lower, ref upper, 1, 100) && lower == 1);
            draft.UpperText = "";
            Check(draft.Commit(false, ref lower, ref upper, 1, 100) && upper == 100);
            foreach (var invalid in new[] { "-1", "2.5", "+2", "abc", "99999999999999" })
            {
                draft.LowerText = invalid;
                Check(!draft.Commit(true, ref lower, ref upper, 1, 100) && lower == 1 && draft.LowerText == "1");
            }
        });
        test("Range external reset and separate picker instances cannot retain another page draft", () =>
        {
            var first = new IntegerRangeDraft();
            var second = new IntegerRangeDraft();
            first.Synchronize(20, 80);
            second.Synchronize(1, 100);
            first.LowerText = "7";
            first.Synchronize(1, 100);
            Check(first.LowerText == "1" && second.UpperText == "100");
            first.LowerText = "9";
            first.Reset();
            first.Synchronize(1, 100);
            Check(first.LowerText == "1" && first.UpperText == "100");
            int lower = 1, upper = 100;
            second.LowerText = "20";
            second.Commit(true, ref lower, ref upper, 1, 100);
            Check(first.LowerText == "1" && lower == 20);
        });
    }

    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Integer range draft assertion failed.");
    }
}
