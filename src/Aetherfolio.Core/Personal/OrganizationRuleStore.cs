namespace Aetherfolio.Core;

public enum StoragePreference
{
    Ordered, Concentrate, FewMoves
}
public sealed record RuleDestination(string Source, ulong Token = 0, bool Extra = false);
public sealed record OrganizationRule(ItemKey? Item, Guid? Tag, uint? Category, int Priority, long Carry,
    StoragePreference Preference, IReadOnlyDictionary<int, RuleDestination> Destinations)
{
    public bool Matches(ItemKey item, uint? category, IReadOnlySet<Guid> tags)
        => Item == item || Category.HasValue && Category == category || Tag is { } tag && tags.Contains(tag);
}

/// <summary>独立角色分区，仅保存稳定身份，不保存显示名、别名、格号或清单。</summary>
public sealed class OrganizationRuleStore
{
    private sealed record Rules(IReadOnlyDictionary<Guid, OrganizationRule> Entries);
    private readonly CharacterViewStateFile<Rules> file;
    public string FilePath => file.FilePath;
    internal OrganizationRuleStore(string path, string scope) => file = new(path, scope, Validate);

    public IReadOnlyDictionary<Guid, OrganizationRule> Load()
    {
        var result = file.Load();
        if (result.RecoveredFromBackup)
            throw new InvalidDataException("Organization rules require review.");
        return result.Filter?.Entries ?? new Dictionary<Guid, OrganizationRule>();
    }
    public void Save(IReadOnlyDictionary<Guid, OrganizationRule> rules) => file.Save(new(rules));
    private static void Validate(Rules data)
    {
        if (data.Entries == null || data.Entries.ContainsKey(Guid.Empty))
            throw new InvalidDataException("Invalid rule identity.");
        foreach (var rule in data.Entries.Values)
        {
            if (rule == null || (rule.Item.HasValue ? 1 : 0) + (rule.Tag.HasValue ? 1 : 0) + (rule.Category.HasValue ? 1 : 0) != 1
                || rule.Item is { ItemId: 0 } || rule.Tag == Guid.Empty || rule.Category == 0 || rule.Priority is < 1 or > 999
                || rule.Carry is < 0 or > 999999 || rule.Item == null && rule.Carry != 0 || !Enum.IsDefined(rule.Preference)
                || rule.Destinations == null || rule.Destinations.Count > 13
                || rule.Destinations.Values.Distinct().Count() != rule.Destinations.Count
                || rule.Destinations.Any(kv => kv.Key < 0 || kv.Key >= rule.Destinations.Count || kv.Value is not
                    ({ Source: "current", Token: 0, Extra: false } or { Source: "saddlebag", Token: 0 }
                        or { Source: "retainer", Token: > 0, Extra: false })))
                throw new InvalidDataException("Invalid organization rule.");
        }
    }
}
