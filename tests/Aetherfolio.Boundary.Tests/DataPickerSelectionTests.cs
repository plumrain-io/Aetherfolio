using Aetherfolio.UI;

static class DataPickerSelectionTests
{
    private sealed record Option(string Key, string Label);
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Data picker assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Generic data picker freezes keyed options and returns selected values or records without exposing hidden state", () =>
        {
            var items = new List<Option> { new("a", "甲"), new("b", "乙"), new("a", "重复") };
            var picker = new DataPickerSelection<string, Option>(items, x => x.Key);
            items.Clear();
            HashSet<string> selected = ["a", "outside"];
            Check(picker.Items.Count == 2 && picker.Contains("a") && !picker.Contains("outside"));
            Check(picker.GetSelected(selected).SequenceEqual(["a"]) && picker.GetSelectedItems(selected).Single().Label == "甲");
            var result = picker.GetSelected(selected);
            selected.Clear();
            Check(result.SequenceEqual(["a"]));
        });
        test("Generic data picker commands are idempotent and restricted to the offered subset", () =>
        {
            var picker = new DataPickerSelection<string, string>(["a", "b"], x => x);
            HashSet<string> selected = ["outside"];
            Check(!picker.SetSelected("outside", false, selected) && !picker.Toggle("other", selected));
            Check(picker.SetSelected("a", true, selected) && !picker.SetSelected("a", true, selected));
            Check(picker.SetSelected("a", false, selected) && !picker.SetSelected("a", false, selected));
            Check(picker.SelectAll(selected) && picker.IsAllSelected(selected) && !picker.SelectAll(selected));
            Check(picker.Clear(selected) && !picker.Clear(selected) && selected.SetEquals(["outside"]));
            Check(picker.Toggle("b", selected) && picker.GetSelected(selected).SequenceEqual(["b"]));
        });
        test("Empty generic data picker does not select all or clear outside state", () =>
        {
            var picker = new DataPickerSelection<int, int>([], x => x);
            HashSet<int> selected = [1, 2];
            Check(!picker.IsAllSelected(selected) && !picker.SelectAll(selected) && !picker.Clear(selected));
            Check(!picker.SetSelected(1, false, selected) && !picker.Toggle(1, selected));
            Check(picker.GetSelected(selected).Count == 0 && picker.GetSelectedItems(selected).Count == 0 && selected.SetEquals([1, 2]));
        });
    }
}
