using Aetherfolio.Game;

static class EquipmentJobReaderTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Equipment job restriction assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Partial entry job categories retain confirmed jobs and their category identity", () =>
        {
            var partial = EquipmentJobReader.Resolve(77, "", [
                new("PGL", true),
                new("MNK", true),
                new("SAM", true),
                new("Unknown0", true)
            ], [
                new(3, "PGL", "格斗家"),
                new(20, "MNK", "武僧"),
                new(34, "SAM", "武士")
            ]);
            Check(!partial.IsComplete && VendorConditionReader.FormatEntryJobs(partial) == "格斗家 / 武僧 / 武士 (#77)");
            var unknownOnly = EquipmentJobReader.Resolve(78, "", [new("Unknown0", true)], []);
            Check(!unknownOnly.IsComplete && VendorConditionReader.FormatEntryJobs(unknownOnly) == "");
        });
        EquipmentJobDefinition[] jobs = [new(0, "ADV", "冒险者"), new(1, "GLA", "剑术师"), new(8, "CRP", "刻木匠"),
            new(19, "PLD", "骑士"), new(43, "BST", "驯兽师")];
        test("Wearable restrictions follow exact job columns without promoting base classes or mixing crafting job identities", () =>
        {
            var result = EquipmentJobReader.Resolve(9, "原始限制", [new("GLA", false), new("PLD", true), new("CRP", true)], jobs);
            Check(result.IsComplete && result.CategoryId == 9 && result.Description == "原始限制");
            Check(result.Jobs.Select(x => x.ClassJobId).SequenceEqual([8u, 19u]));
            Check(result.Jobs.Select(x => x.Name).SequenceEqual(["刻木匠", "骑士"]));
        });
        test("Active unnamed category columns remain incomplete and never become a guessed future job", () =>
        {
            var partial = EquipmentJobReader.Resolve(1, "所有职业", [new("ADV", true), new("GLA", true), new("Unknown0", true)], jobs);
            Check(!partial.IsComplete && partial.Description == "所有职业" && partial.Jobs.Single().ClassJobId == 1);
            var known = EquipmentJobReader.Resolve(2, "剑术师", [new("GLA", true), new("Unknown0", false)], jobs);
            Check(known.IsComplete && known.Jobs.Single().ClassJobId == 1);
            var future = EquipmentJobReader.Resolve(3, "驯兽师", [new("BST", true)], jobs);
            Check(future.IsComplete && future.Jobs.Single().ClassJobId == 43 && future.Jobs[0].Name == "驯兽师");
        });
        test("Missing or empty category data stays unknown rather than claiming unrestricted wearability", () =>
        {
            var missing = EquipmentJobReader.Resolve(0, "", [new("GLA", true)], jobs);
            var empty = EquipmentJobReader.Resolve(2, "", [new("GLA", false)], jobs);
            var placeholder = EquipmentJobReader.Resolve(1, "所有职业", [new("ADV", true)], jobs);
            Check(!missing.IsComplete && missing.Jobs.Count == 0 && !empty.IsComplete && empty.Jobs.Count == 0);
            Check(!placeholder.IsComplete && placeholder.Jobs.Count == 0);
        });
        test("Ambiguous job abbreviations ids and columns cannot produce a plausible complete restriction", () =>
        {
            var abbreviation = EquipmentJobReader.Resolve(1, "", [new("GLA", true)], [new(1, "GLA", "剑术师"), new(19, "GLA", "骑士")]);
            var identity = EquipmentJobReader.Resolve(1, "", [new("GLA", true)], [new(1, "GLA", "剑术师"), new(1, "PLD", "骑士")]);
            var column = EquipmentJobReader.Resolve(1, "", [new("GLA", true), new("GLA", true)], jobs);
            Check(!abbreviation.IsComplete && abbreviation.Jobs.Count == 0 && !identity.IsComplete && identity.Jobs.Count == 0);
            Check(!column.IsComplete && column.Jobs.Count == 1);
            var unnamed = EquipmentJobReader.Resolve(1, "", [new("GLA", true)], [new(1, "GLA", "")]);
            Check(!unnamed.IsComplete && unnamed.Jobs.Count == 0);
        });
        test("Restriction facts freeze input and cap unexpected schema growth without retaining source collections", () =>
        {
            var mutable = new List<EquipmentJobDefinition>(jobs);
            var flags = new List<KeyValuePair<string, bool>> { new("GLA", true) };
            var result = EquipmentJobReader.Resolve(2, "剑术师", flags, mutable);
            mutable.Clear();
            flags.Clear();
            Check(result.IsComplete && result.Jobs.Single().ClassJobId == 1);
            Check(result.Jobs is not Aetherfolio.Core.ItemWearableJob[]);
            var tooManyJobs = EquipmentJobReader.Resolve(1, "", [new("GLA", true)], Enumerable.Range(0, 129).Select(x => new EquipmentJobDefinition((uint)x, "GLA", "职业")));
            var tooManyColumns = EquipmentJobReader.Resolve(1, "", Enumerable.Range(0, 129).Select(x => new KeyValuePair<string, bool>(x.ToString(), true)), jobs);
            Check(!tooManyJobs.IsComplete && tooManyJobs.Jobs.Count == 0 && !tooManyColumns.IsComplete && tooManyColumns.Jobs.Count == 0);
        });
    }
}
