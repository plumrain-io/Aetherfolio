using Aetherfolio.Core;

namespace Aetherfolio.UI;

[Flags]
internal enum JobFilterScope
{
    Crafting = 1,
    Gathering = 2,
    Combat = 4,
    NonCombat = Crafting | Gathering,
    All = NonCombat | Combat
}

internal enum JobFilterRole
{
    Tank, Healer, Damage, Crafting, Gathering
}
internal enum JobFilterBranch
{
    None, Melee, PhysicalRanged, MagicalRanged
}

// Value属于页面的筛选域；例如配方CraftType 0..7对应ClassJob 8..15，不能混用。
internal readonly record struct JobFilterChoice(uint Value, uint ClassJobId);
internal sealed record JobFilterEntry(JobFilterChoice Choice, string NameKey, JobFilterRole Role, JobFilterBranch Branch);
internal sealed record JobFilterSection(JobFilterBranch Branch, IReadOnlyList<JobFilterEntry> Entries);
internal sealed record JobFilterGroup(JobFilterRole Role, IReadOnlyList<JobFilterSection> Sections);

/// <summary>冻结本次可选集合；所有读写都受页面范围约束，不修改范围外的选择或其他筛选。</summary>
internal sealed class JobFilterSelection
{
    // 名称、英文及缩写按 ClassJob.Name / NameEnglish / Abbreviation 核对。不以筛选值或名称首字母推导职业。
    private sealed record Definition(uint Id, string Key, string Abbreviation, JobFilterRole Role, JobFilterBranch Branch = JobFilterBranch.None);
    private static readonly Definition[] Definitions = [
        new(1, "job.gladiator", "GLA", JobFilterRole.Tank), new(2, "job.pugilist", "PGL", JobFilterRole.Damage, JobFilterBranch.Melee),
        new(3, "job.marauder", "MRD", JobFilterRole.Tank), new(4, "job.lancer", "LNC", JobFilterRole.Damage, JobFilterBranch.Melee),
        new(5, "job.archer", "ARC", JobFilterRole.Damage, JobFilterBranch.PhysicalRanged), new(6, "job.conjurer", "CNJ", JobFilterRole.Healer),
        new(7, "job.thaumaturge", "THM", JobFilterRole.Damage, JobFilterBranch.MagicalRanged),
        new(8, "job.carpenter", "CRP", JobFilterRole.Crafting), new(9, "job.blacksmith", "BSM", JobFilterRole.Crafting),
        new(10, "job.armorer", "ARM", JobFilterRole.Crafting), new(11, "job.goldsmith", "GSM", JobFilterRole.Crafting),
        new(12, "job.leatherworker", "LTW", JobFilterRole.Crafting), new(13, "job.weaver", "WVR", JobFilterRole.Crafting),
        new(14, "job.alchemist", "ALC", JobFilterRole.Crafting), new(15, "job.culinarian", "CUL", JobFilterRole.Crafting),
        new(16, "job.miner", "MIN", JobFilterRole.Gathering), new(17, "job.botanist", "BTN", JobFilterRole.Gathering), new(18, "job.fisher", "FSH", JobFilterRole.Gathering),
        new(19, "job.paladin", "PLD", JobFilterRole.Tank), new(20, "job.monk", "MNK", JobFilterRole.Damage, JobFilterBranch.Melee),
        new(21, "job.warrior", "WAR", JobFilterRole.Tank), new(22, "job.dragoon", "DRG", JobFilterRole.Damage, JobFilterBranch.Melee),
        new(23, "job.bard", "BRD", JobFilterRole.Damage, JobFilterBranch.PhysicalRanged), new(24, "job.whitemage", "WHM", JobFilterRole.Healer),
        new(25, "job.blackmage", "BLM", JobFilterRole.Damage, JobFilterBranch.MagicalRanged),
        new(26, "job.arcanist", "ACN", JobFilterRole.Damage, JobFilterBranch.MagicalRanged),
        new(27, "job.summoner", "SMN", JobFilterRole.Damage, JobFilterBranch.MagicalRanged), new(28, "job.scholar", "SCH", JobFilterRole.Healer),
        new(29, "job.rogue", "ROG", JobFilterRole.Damage, JobFilterBranch.Melee), new(30, "job.ninja", "NIN", JobFilterRole.Damage, JobFilterBranch.Melee),
        new(31, "job.machinist", "MCH", JobFilterRole.Damage, JobFilterBranch.PhysicalRanged), new(32, "job.darkknight", "DRK", JobFilterRole.Tank),
        new(33, "job.astrologian", "AST", JobFilterRole.Healer), new(34, "job.samurai", "SAM", JobFilterRole.Damage, JobFilterBranch.Melee),
        new(35, "job.redmage", "RDM", JobFilterRole.Damage, JobFilterBranch.MagicalRanged),
        new(36, "job.bluemage", "BLU", JobFilterRole.Damage, JobFilterBranch.MagicalRanged), new(37, "job.gunbreaker", "GNB", JobFilterRole.Tank),
        new(38, "job.dancer", "DNC", JobFilterRole.Damage, JobFilterBranch.PhysicalRanged), new(39, "job.reaper", "RPR", JobFilterRole.Damage, JobFilterBranch.Melee),
        new(40, "job.sage", "SGE", JobFilterRole.Healer), new(41, "job.viper", "VPR", JobFilterRole.Damage, JobFilterBranch.Melee),
        new(42, "job.pictomancer", "PCT", JobFilterRole.Damage, JobFilterBranch.MagicalRanged)
    ];

    private static readonly IReadOnlyDictionary<uint, Definition> ByClassJob = Definitions.ToDictionary(x => x.Id);

    public static JobFilterRole? RoleOf(uint classJobId) => ByClassJob.GetValueOrDefault(classJobId)?.Role;

    public static string JobLabel(ITextLocalizer text, uint classJobId, string fallback, bool compact = false)
    {
        // 仅展示已识别的职业，不据此扩展可筛选或可派遣职业范围。
        var (key, abbreviation) = classJobId switch
        {
            43 => ("job.beastmaster", "BST"),
            _ when ByClassJob.TryGetValue(classJobId, out var job) => (job.Key, job.Abbreviation),
            _ => (null, null)
        };
        if (key is null || abbreviation is null)
            return fallback;
        if (text.Locale != "en-US")
            return text.T(key);
        return compact ? abbreviation : text.T("job.withAbbreviation", new
        {
            name = text.T(key),
            abbreviation
        });
    }

    public static string CraftLabel(ITextLocalizer text, uint craftType, string clientName, bool compact = true)
        => craftType < 8 && (!compact || text.Locale == "en-US")
            ? JobLabel(text, craftType + 8, clientName, compact) : clientName;

    // 已保存的列过滤可能是客户端 ClassJob 或 CraftType 名。保留该别名，同时允许按屏幕上的缩写或英文全名过滤。
    public static string JobFilterText(ITextLocalizer text, uint classJobId, string clientName)
    {
        var label = JobLabel(text, classJobId, clientName);
        return label == clientName ? clientName : clientName + " " + label;
    }

    public static string CraftFilter(ITextLocalizer text, uint craftType, string clientName)
        => text.Locale == "en-US" && craftType < 8
            ? JobFilterText(text, craftType + 8, clientName) : clientName;

    private readonly DataPickerSelection<uint, JobFilterEntry> selection;
    public JobFilterScope Scope
    {
        get;
    }
    public IReadOnlyList<JobFilterEntry> Entries
    {
        get;
    }
    public IReadOnlyList<JobFilterGroup> Groups
    {
        get;
    }

    private JobFilterSelection(JobFilterScope scope, JobFilterEntry[] entries)
    {
        Scope = scope;
        selection = new(entries, x => x.Choice.Value);
        Entries = selection.Items;
        Groups = Array.AsReadOnly(entries.GroupBy(x => x.Role).OrderBy(x => x.Key)
            .Select(role => new JobFilterGroup(role.Key, Array.AsReadOnly(role.GroupBy(x => x.Branch).OrderBy(x => x.Key)
                .Select(branch => new JobFilterSection(branch.Key, Array.AsReadOnly(branch.OrderBy(x => x.Choice.ClassJobId).ToArray())))
                .ToArray()))).ToArray());
    }

    // 显式传空集合表示无可选项，不回退全部。动态集合与模式取交集。
    public static JobFilterSelection Create(JobFilterScope scope, IEnumerable<JobFilterChoice>? choices = null)
    {
        var offered = choices ?? Definitions.Select(x => new JobFilterChoice(x.Id, x.Id));
        var entries = new List<JobFilterEntry>();
        var seen = new HashSet<uint>();
        foreach (var choice in offered)
        {
            if (!ByClassJob.TryGetValue(choice.ClassJobId, out var definition))
                continue;
            var category = definition.Role switch
            {
                JobFilterRole.Crafting => JobFilterScope.Crafting,
                JobFilterRole.Gathering => JobFilterScope.Gathering,
                _ => JobFilterScope.Combat
            };
            if ((scope & category) == 0 || !seen.Add(choice.Value))
                continue;
            entries.Add(new(choice, definition.Key, definition.Role, definition.Branch));
        }
        return new(scope, entries.ToArray());
    }

    public IReadOnlyList<uint> GetSelected(ISet<uint> selected)
        => selection.GetSelected(selected);
    public bool IsAllSelected(ISet<uint> selected) => selection.IsAllSelected(selected);
    public bool SelectAll(ISet<uint> selected) => selection.SelectAll(selected);
    public bool Clear(ISet<uint> selected) => selection.Clear(selected);
    public bool Toggle(uint value, ISet<uint> selected) => selection.Toggle(value, selected);
}
