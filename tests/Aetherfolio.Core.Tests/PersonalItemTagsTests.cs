using Aetherfolio.Core;

static class PersonalItemTagsTests
{
    private static readonly ItemKey Nq = new(10), Hq = new(10, true);
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Item tag assertion failed.");
    }
    private static void Reject<T>(Action body) where T : Exception
    {
        try
        {
            body();
        }
        catch (T)
        {
            return;
        }
        throw new Exception("Invalid item tag operation accepted.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Item tags are idempotent and isolate NQ HQ additions and removals", () =>
        {
            var data = new PersonalData();
            var tag = TagRegistry.Create(data, "材料");
            PersonalItemTags.Set(data, Hq, tag.Id, true);
            PersonalItemTags.Set(data, Hq, tag.Id, true);
            Check(data.Items.Single().Item == Hq && data.Items[0].Tags.SequenceEqual(["材料"]));
            PersonalItemTags.Set(data, Nq, tag.Id, true);
            PersonalItemTags.Set(data, Nq, tag.Id, false);
            Check(data.Items.Single().Item == Hq && data.TagDefinitions.Count == 1);
            PersonalItemTags.Set(data, Hq, tag.Id, false);
            Check(data.Items.Count == 0 && data.TagDefinitions.Count == 1);
        });
        test("Item tag quick creation trims and reuses a case insensitive registry identity", () =>
        {
            var data = new PersonalData();
            var tag = PersonalItemTags.CreateAndAssign(data, Nq, "  Craft  ");
            var reused = PersonalItemTags.CreateAndAssign(data, Hq, "cRaFt");
            PersonalItemTags.CreateAndAssign(data, Hq, " CRAFT ");
            Check(tag.Id == reused.Id && tag.Name == "Craft" && data.TagDefinitions.Count == 1);
            Check(data.Items.Count == 2 && data.Items.All(x => x.Tags.SequenceEqual(["Craft"])));
        });
        test("Removing the last item tag preserves independent notes protection and retention", () =>
        {
            foreach (var mode in new[] { "note", "protect", "retain" })
            {
                var data = new PersonalData();
                var tag = PersonalItemTags.CreateAndAssign(data, Nq, "收藏");
                var profile = data.GetOrCreate(Nq);
                if (mode == "note")
                    profile.Note = "不修改";
                if (mode == "protect")
                    profile.IsProtected = true;
                if (mode == "retain")
                    profile.RetainQuantity = 12;
                PersonalItemTags.Set(data, Nq, tag.Id, false);
                Check(data.Items.Single() == profile && profile.Tags.Count == 0);
                Check(profile.Note == (mode == "note" ? "不修改" : "") && profile.IsProtected == (mode == "protect")
                    && profile.RetainQuantity == (mode == "retain" ? 12 : 0));
            }
        });
        test("Item tags survive a real store roundtrip and filter only the tagged quality", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "af-item-tags-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                var store = new PersonalDataStore(Path.Combine(root, "personal.json"));
                var data = PersonalDataEditor.SaveChanges(new(), x => PersonalItemTags.CreateAndAssign(x, Hq, "古武##收藏"), store.Save);
                var restored = store.Load().Data;
                Check(restored.TagDefinitions.Single() == data.TagDefinitions.Single());
                var browser = new ItemBrowser([new(10, "武器", "武器", true)], new("current", "current", DataQuality.Unavailable), [], restored);
                var result = browser.Query(new(Scope: ItemBrowseScope.Personal, Tag: "古武##收藏"));
                Check(result.Rows.Single().Key == Hq);
            }
            finally
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        });
        test("Item tag persistence failure leaves the registry and profiles unchanged", () =>
        {
            var original = new PersonalData();
            var tag = PersonalItemTags.CreateAndAssign(original, Nq, "保留");
            Reject<IOException>(() => PersonalDataEditor.SaveChanges(original,
                x =>
{
    PersonalItemTags.Set(x, Nq, tag.Id, false);
    PersonalItemTags.CreateAndAssign(x, Hq, "新建");
},
                _ => throw new IOException("Test write failure.")));
            Check(original.TagDefinitions.Single() == tag && original.Items.Single().Item == Nq
                && original.Items[0].Tags.SequenceEqual(["保留"]));
        });
        test("Invalid item tag identities and names cannot publish a partially edited transaction", () =>
        {
            var original = new PersonalData();
            foreach (var name in new[] { "", " ", "坏,标签", "坏，标签", "坏\n标签" })
                Reject<InvalidDataException>(() => PersonalDataEditor.SaveChanges(original,
                    x => PersonalItemTags.CreateAndAssign(x, Hq, name), _ => throw new Exception("Must not persist.")));
            Reject<InvalidDataException>(() => PersonalItemTags.CreateAndAssign(original, default, "有效"));
            Reject<InvalidDataException>(() => PersonalItemTags.Set(original, default, Guid.NewGuid(), true));
            Reject<InvalidOperationException>(() => PersonalItemTags.Set(original, Hq, Guid.NewGuid(), true));
            Check(original.Items.Count == 0 && original.TagDefinitions.Count == 0);
        });
    }
}
