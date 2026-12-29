using Aetherfolio.Core;
using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

static class JobFilterSelectionTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Job filter assertion failed.");
    }
    public static void Register(Action<string, Action> test)
    {
        test("Job filter modes constrain crafting gathering noncombat combat and all independently", () =>
        {
            var crafting = JobFilterSelection.Create(JobFilterScope.Crafting);
            var gathering = JobFilterSelection.Create(JobFilterScope.Gathering);
            var nonCombat = JobFilterSelection.Create(JobFilterScope.NonCombat);
            var combat = JobFilterSelection.Create(JobFilterScope.Combat);
            var all = JobFilterSelection.Create(JobFilterScope.All);
            Check(crafting.Entries.Count == 8 && gathering.Entries.Count == 3 && nonCombat.Entries.Count == 11 && combat.Entries.Count == 31);
            Check(all.Entries.Count == 42 && all.Entries.Select(x => x.Choice.ClassJobId).Distinct().Count() == 42);
            Check(!combat.Entries.Any(x => x.Role is JobFilterRole.Crafting or JobFilterRole.Gathering));
            Check(nonCombat.Groups.Select(x => x.Role).SequenceEqual([JobFilterRole.Crafting, JobFilterRole.Gathering]));
        });
        test("Combat jobs group tank healer damage first with damage split into melee physical and magical ranged", () =>
        {
            var combat = JobFilterSelection.Create(JobFilterScope.Combat);
            Check(combat.Groups.Select(x => x.Role).SequenceEqual([JobFilterRole.Tank, JobFilterRole.Healer, JobFilterRole.Damage]));
            Check(combat.Groups[2].Sections.Select(x => x.Branch).SequenceEqual([
                JobFilterBranch.Melee, JobFilterBranch.PhysicalRanged, JobFilterBranch.MagicalRanged]));
            Check(combat.Entries.Single(x => x.Choice.ClassJobId == 37).Role == JobFilterRole.Tank);
            Check(combat.Entries.Single(x => x.Choice.ClassJobId == 40).Role == JobFilterRole.Healer);
            Check(combat.Entries.Single(x => x.Choice.ClassJobId == 41).Branch == JobFilterBranch.Melee);
            Check(combat.Entries.Single(x => x.Choice.ClassJobId == 38).Branch == JobFilterBranch.PhysicalRanged);
            Check(combat.Entries.Single(x => x.Choice.ClassJobId == 42).Branch == JobFilterBranch.MagicalRanged);
        });
        test("Subset all clear toggle and selected reads never escape the page domain or confuse CraftType with ClassJob", () =>
        {
            var options = JobFilterSelection.Create(JobFilterScope.Crafting, [new(0, 8), new(2, 10)]);
            HashSet<uint> selected = [2, 4, 19];
            Check(options.GetSelected(selected).SequenceEqual([2u]) && !options.IsAllSelected(selected));
            Check(options.SelectAll(selected) && selected.SetEquals([0u, 2u, 4u, 19u]));
            Check(options.IsAllSelected(selected) && !options.SelectAll(selected));
            Check(!options.Toggle(8, selected) && !options.Toggle(4, selected));
            Check(options.Clear(selected) && selected.SetEquals([4u, 19u]));
            Check(!options.Clear(selected) && options.GetSelected(selected).Count == 0);
            Check(options.Toggle(0, selected) && options.GetSelected(selected).SequenceEqual([0u]));
            Check(options.Toggle(0, selected) && selected.SetEquals([4u, 19u]));
        });
        test("Dynamic subset intersects mode and explicit empty never expands into all jobs", () =>
        {
            var options = JobFilterSelection.Create(JobFilterScope.Crafting, [new(0, 8), new(1, 19), new(2, 16), new(3, 999)]);
            Check(options.Entries.Count == 1 && options.Entries[0].Choice == new JobFilterChoice(0, 8));
            HashSet<uint> selected = [19, 16];
            var empty = JobFilterSelection.Create(JobFilterScope.All, []);
            Check(empty.Groups.Count == 0 && empty.Entries.Count == 0 && !empty.IsAllSelected(selected));
            Check(!empty.Clear(selected) && !empty.SelectAll(selected) && !empty.Toggle(19, selected));
            Check(empty.GetSelected(selected).Count == 0 && selected.SetEquals([19u, 16u]));
        });
        test("Changing job subsets freezes choices and preserves hidden selections while selected reads remain local", () =>
        {
            var dynamicChoices = new List<JobFilterChoice> { new(0, 8), new(1, 9) };
            var original = JobFilterSelection.Create(JobFilterScope.Crafting, dynamicChoices);
            HashSet<uint> selected = [0, 1];
            dynamicChoices.RemoveAt(0);
            var narrowed = JobFilterSelection.Create(JobFilterScope.Crafting, dynamicChoices);
            Check(original.Entries.Count == 2 && narrowed.GetSelected(selected).SequenceEqual([1u]));
            Check(narrowed.Clear(selected) && selected.SetEquals([0u]));
            Check(original.GetSelected(selected).SequenceEqual([0u]));
            var frozen = original.GetSelected(selected);
            selected.Clear();
            Check(frozen.SequenceEqual([0u]));
        });
        test("Current job and crafting tooltips use official English ClassJob labels without changing game data or CraftType identity", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            Check(JobFilterSelection.JobLabel(text, 19, "骑士") == "骑士");
            Check(text.SetLocale("en-US"));
            var job = JobFilterSelection.JobLabel(text, 19, "骑士");
            Check(text.T("overview.character", new
            {
                name = "角色",
                level = 100,
                job
            }) == "角色 · Lv. 100 Paladin (PLD)");
            var expected = new[] { "Carpenter (CRP)", "Blacksmith (BSM)", "Armorer (ARM)", "Goldsmith (GSM)",
                "Leatherworker (LTW)", "Weaver (WVR)", "Alchemist (ALC)", "Culinarian (CUL)",
                "Miner (MIN)", "Botanist (BTN)", "Fisher (FSH)" };
            Check(JobFilterSelection.Create(JobFilterScope.NonCombat).Entries
                .Select(x => JobFilterSelection.JobLabel(text, x.Choice.ClassJobId, "")).SequenceEqual(expected));
            Check(JobFilterSelection.CraftLabel(text, 0, "木工") == "CRP");
            Check(JobFilterSelection.CraftLabel(text, 7, "烹调", compact: false) == "Culinarian (CUL)");
            Check(JobFilterSelection.CraftFilter(text, 5, "裁缝") == "裁缝 Weaver (WVR)");
            var miner = JobFilterSelection.JobFilterText(text, 16, "采矿工");
            Check(LocalTableQuery.MatchesFilter(miner, "采矿工 MIN Miner") && !LocalTableQuery.MatchesFilter(miner, "BTN"));
            Check(JobFilterSelection.JobFilterText(text, 999, "client") == "client");
            Check(JobFilterSelection.RoleOf(16) == JobFilterRole.Gathering && JobFilterSelection.RoleOf(43) is null);
            Check(JobFilterSelection.CraftLabel(text, 8, "unknown") == "unknown");
            Check(JobFilterSelection.JobLabel(text, 43, "") == "Beastmaster (BST)");
            Check(JobFilterSelection.JobLabel(text, 999, "client") == "client");
            Check(text.SetLocale("zh-CN") && JobFilterSelection.CraftLabel(text, 5, "裁缝") == "裁缝");
            Check(JobFilterSelection.JobLabel(text, 13, "") == "裁衣匠");
        });
        test("Every selectable job has a localized hover name and duplicate page identities cannot create conflicting buttons", () =>
        {
            foreach (var entry in JobFilterSelection.Create(JobFilterScope.All).Entries)
                Check(UiText.Resources.TryGetValue(entry.NameKey, out var name) && name.Length > 0 && name != entry.NameKey);
            var duplicate = JobFilterSelection.Create(JobFilterScope.All, [new(5, 8), new(5, 19), new(6, 16)]);
            Check(duplicate.Entries.Count == 2 && duplicate.Entries[0].Choice.ClassJobId == 8);
        });
    }
}
