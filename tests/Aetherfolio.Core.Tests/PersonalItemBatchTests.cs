using Aetherfolio.Core;

static class PersonalItemBatchTests
{
    private static readonly ItemBatchCandidate Nq = new(new(10), "原木"), Hq = new(new(10, true), "原木");
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Batch assertion failed.");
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
        throw new Exception("Invalid batch accepted.");
    }
    private static (PersonalData Data, TagDefinition Existing, TagDefinition Added) Seed()
    {
        var data = new PersonalData();
        var existing = TagRegistry.Create(data, "收藏");
        var added = TagRegistry.Create(data, "材料");
        TagRegistry.Assign(data, Nq.Key, [existing.Id]);
        var nq = data.GetOrCreate(Nq.Key);
        nq.Note = "手工备注";
        nq.RetainQuantity = 7;
        data.GetOrCreate(Hq.Key).IsProtected = true;
        return (data, existing, added);
    }
    public static void Register(Action<string, Action> test)
    {
        test("Batch preview freezes identities and tags without modifying personal data", () =>
        {
            var (data, _, added) = Seed();
            var items = new List<ItemBatchCandidate> { Nq };
            var tags = new List<Guid> { added.Id };
            var preview = PersonalItemBatch.Preview(data, items, BatchTagAction.Add, tags, BatchProtectionAction.Protect);
            items.Clear();
            tags.Clear();
            Check(preview.Rows.Count == 1 && preview.Rows[0].AfterTags.SequenceEqual(["收藏", "材料"]) && preview.ChangedCount == 1);
            Check(data.Items[0].Tags.SequenceEqual(["收藏"]) && !data.Items[0].IsProtected);
            Check(preview.Rows is not ItemBatchChange[] && preview.Rows[0].AfterTags is not string[]);
        });
        test("Batch changes only selected quality and preserves notes retain quantities and other profiles", () =>
        {
            var (data, _, added) = Seed();
            var preview = PersonalItemBatch.Preview(data, [Nq], BatchTagAction.Add, [added.Id], BatchProtectionAction.Protect);
            var writes = 0;
            var saved = preview.Save(data, _ => writes++);
            Check(writes == 1 && !ReferenceEquals(data, saved));
            Check(saved.Items[0] is { Note: "手工备注", RetainQuantity: 7, IsProtected: true } && saved.Items[0].Tags.SequenceEqual(["收藏", "材料"]));
            Check(saved.Items.Single(x => x.Item == Hq.Key).IsProtected && saved.Items.Single(x => x.Item == Hq.Key).Tags.Count == 0);
            saved.Items[0].Tags.Clear();
            Check(data.Items[0].Tags.SequenceEqual(["收藏"]));
        });
        test("Batch removes only chosen tags and can unprotect HQ independently", () =>
        {
            var (data, existing, added) = Seed();
            TagRegistry.Assign(data, Hq.Key, [existing.Id, added.Id]);
            var saved = PersonalItemBatch.Preview(data, [Hq], BatchTagAction.Remove, [existing.Id], BatchProtectionAction.Unprotect).Save(data, _ => { });
            Check(saved.Items.Single(x => x.Item == Hq.Key).Tags.SequenceEqual(["材料"]) && !saved.Items.Single(x => x.Item == Hq.Key).IsProtected);
            Check(saved.Items[0].Tags.SequenceEqual(["收藏"]) && saved.Items[0].RetainQuantity == 7);
        });
        test("No-op batch does not write or create empty profiles", () =>
        {
            var (data, existing, _) = Seed();
            var writes = 0;
            var same = PersonalItemBatch.Preview(data, [Nq], BatchTagAction.Add, [existing.Id], BatchProtectionAction.Keep);
            Check(same.ChangedCount == 0 && ReferenceEquals(same.Save(data, _ => writes++), data));
            var absent = PersonalItemBatch.Preview(data, [new(new(20), "木材")], BatchTagAction.Keep, [], BatchProtectionAction.Unprotect);
            Check(ReferenceEquals(absent.Save(data, _ => writes++), data) && data.Items.Count == 2 && writes == 0);
        });
        test("Batch write failure preserves source and frozen preview for retry", () =>
        {
            var (data, _, added) = Seed();
            var preview = PersonalItemBatch.Preview(data, [Nq, Hq], BatchTagAction.Add, [added.Id], BatchProtectionAction.Protect);
            Reject<IOException>(() => preview.Save(data, candidate =>
{
    candidate.Items[0].Note = "failed candidate";
    throw new IOException("failed");
}));
            Check(data.Items[0].Note == "手工备注" && !data.Items[0].IsProtected && preview.IsCurrent(data));
            var saved = preview.Save(data, _ => { });
            Check(saved.Items.All(x => x.IsProtected) && saved.Items[0].Note == "手工备注");
        });
        test("Batch refuses replaced data or changed target policy and registry", () =>
        {
            var (data, _, added) = Seed();
            var preview = PersonalItemBatch.Preview(data, [Nq], BatchTagAction.Add, [added.Id], BatchProtectionAction.Keep);
            Reject<InvalidOperationException>(() => preview.Save(PersonalDataEditor.SaveChanges(data, _ => { }, _ => { }), _ => { }));
            data.Items[0].IsProtected = true;
            Check(!preview.IsCurrent(data));
            data.Items[0].IsProtected = false;
            data.Items[0].Tags.Add("材料");
            Check(!preview.IsCurrent(data));
            data.Items[0].Tags.Remove("材料");
            TagRegistry.Rename(data, added.Id, "木料");
            Reject<InvalidOperationException>(() => preview.Save(data, _ => { }));
        });
        test("Batch preserves unrelated edits made before saving", () =>
        {
            var (data, _, added) = Seed();
            var preview = PersonalItemBatch.Preview(data, [Nq], BatchTagAction.Add, [added.Id], BatchProtectionAction.Keep);
            data.Items[0].Note = "新备注";
            data.Items[0].RetainQuantity = 12;
            data.Items[1].Note = "HQ备注";
            var saved = preview.Save(data, _ => { });
            Check(saved.Items[0].Note == "新备注" && saved.Items[0].RetainQuantity == 12 && saved.Items[1].Note == "HQ备注");
        });
        test("Batch catalog candidates include only matching qualities and deduplicate identities", () =>
        {
            var (data, _, _) = Seed();
            var browser = new ItemBrowser([new(10, "原木", "材料", true)],
                new("test", "mock", DataQuality.Fresh, new Dictionary<ItemKey, long> { [Nq.Key] = 2, [Hq.Key] = 3 }, true), [], data);
            var all = browser.Query(new(Scope: ItemBrowseScope.Catalog)).Rows;
            Check(PersonalItemBatch.Candidates(all.Concat(all)).Select(x => x.Key).ToHashSet().SetEquals([Nq.Key, Hq.Key]));
            var hq = browser.Query(new(Scope: ItemBrowseScope.Catalog, Quality: ItemQualityFilter.Hq)).Rows;
            Check(PersonalItemBatch.Candidates(hq).Single().Key == Hq.Key);
            var protectedOnly = browser.Query(new(Scope: ItemBrowseScope.Catalog, Policy: ItemPolicyFilter.Protected)).Rows;
            Check(PersonalItemBatch.Candidates(protectedOnly).Single().Key == Hq.Key);
        });
        test("Batch rejects invalid identities tags and actions", () =>
        {
            var (data, _, _) = Seed();
            Reject<InvalidDataException>(() => PersonalItemBatch.Preview(data, [], BatchTagAction.Keep, [], BatchProtectionAction.Keep));
            Reject<InvalidDataException>(() => PersonalItemBatch.Preview(data, [Nq, Nq], BatchTagAction.Keep, [], BatchProtectionAction.Keep));
            Reject<InvalidDataException>(() => PersonalItemBatch.Preview(data, [new(new(0), "")], BatchTagAction.Keep, [], BatchProtectionAction.Keep));
            Reject<InvalidDataException>(() => PersonalItemBatch.Preview(data, [Nq], BatchTagAction.Add, [Guid.NewGuid()], BatchProtectionAction.Keep));
            Reject<ArgumentOutOfRangeException>(() => PersonalItemBatch.Preview(data, [Nq], (BatchTagAction)99, [], BatchProtectionAction.Keep));
            Reject<ArgumentOutOfRangeException>(() => PersonalItemBatch.Preview(data, [Nq], BatchTagAction.Keep, [], (BatchProtectionAction)99));
        });
        test("Batch atomically roundtrips through personal data store", () =>
        {
            var root = Path.Combine(Path.GetTempPath(), "af-batch-core-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(root);
                var store = new PersonalDataStore(Path.Combine(root, "personal-data.json"));
                var (data, _, added) = Seed();
                store.Save(data);
                var saved = PersonalItemBatch.Preview(data, [Nq, Hq], BatchTagAction.Add, [added.Id], BatchProtectionAction.Protect).Save(data, store.Save);
                var loaded = store.Load().Data;
                Check(loaded.Items.Count == 2 && loaded.Items.All(x => x.IsProtected && x.Tags.Contains("材料")) && loaded.Items[0].Note == saved.Items[0].Note);
                Check(!data.Items[0].IsProtected);
            }
            finally
            {
                if (Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        });
    }
}
