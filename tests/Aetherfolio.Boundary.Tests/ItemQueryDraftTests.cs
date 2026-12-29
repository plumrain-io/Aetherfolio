using Aetherfolio.UI;

static class ItemQueryDraftTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item query draft assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Item jump displays a literal name while preserving the exact numeric query", () =>
        {
            var draft = new ItemQueryDraft();
            draft.Sync(" 10 ", _ => "原木(精选)+");
            Check(draft.DisplayText == "原木(精选)+" && draft.Query == " 10 " && draft.ExactItemId == 10);
            draft.Sync(" 10 ", _ => throw new Exception("Already resolved"));
            Check(draft.Query == " 10 ");
            draft.Sync("20", _ => "木材");
            Check(draft.DisplayText == "木材" && draft.Query == "20" && draft.ExactItemId == 20);
        });
        test("Editing an item jump clears exact targeting and numeric typing is not replaced mid edit", () =>
        {
            var draft = new ItemQueryDraft();
            draft.Sync("10", _ => "原木");
            draft.Edit("木.*");
            draft.Sync("木.*", _ => throw new Exception("Not numeric"));
            Check(draft.Query == "木.*" && draft.DisplayText == "木.*" && draft.ExactItemId is null);
            draft.Edit("2");
            draft.Sync("2", _ => "火之碎晶");
            Check(draft.DisplayText == "2" && draft.ExactItemId is null);
            draft.Edit("20");
            draft.Sync("20", _ => "木材", resolve: true);
            Check(draft.Query == "20" && draft.DisplayText == "木材" && draft.ExactItemId == 20);
            draft.Edit("");
            Check(draft.Query == "" && draft.ExactItemId is null);
        });
        test("Unknown IDs and ordinary regex remain usable and names may resolve after catalog recovery", () =>
        {
            var draft = new ItemQueryDraft();
            draft.Sync("999", _ => null);
            Check(draft.Query == "999" && draft.DisplayText == "999" && draft.ExactItemId is null);
            draft.Sync("999", _ => "恢复名称");
            Check(draft.DisplayText == "恢复名称" && draft.Query == "999");
            draft.Sync("^(原木|木材)$", _ => throw new Exception("Not numeric"));
            Check(draft.DisplayText == "^(原木|木材)$" && draft.ExactItemId is null);
            draft.Sync("4294967296", _ => throw new Exception("Outside item ID range"));
            Check(draft.Query == "4294967296" && draft.ExactItemId is null);
        });
    }
}
