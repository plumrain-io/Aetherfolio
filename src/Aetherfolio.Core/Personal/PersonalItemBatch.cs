namespace Aetherfolio.Core;

public enum BatchTagAction
{
    Keep, Add, Remove
}
public enum BatchProtectionAction
{
    Keep, Protect, Unprotect
}
public sealed record ItemBatchCandidate(ItemKey Key, string Name);
public sealed record ItemBatchChange(ItemBatchCandidate Item, IReadOnlyList<string> BeforeTags,
    IReadOnlyList<string> AfterTags, bool BeforeProtected, bool AfterProtected)
{
    public bool Changed => BeforeProtected != AfterProtected
        || !new HashSet<string>(BeforeTags, StringComparer.OrdinalIgnoreCase).SetEquals(AfterTags);
}

/// <summary>冻结逐品质预览；只更改标签/保护，保存成功后才发布新的个人数据。</summary>
public sealed class PersonalItemBatch
{
    private readonly PersonalData source;
    private readonly TagDefinition[] registry;
    public IReadOnlyList<ItemBatchChange> Rows
    {
        get;
    }
    public int ChangedCount
    {
        get;
    }

    private PersonalItemBatch(PersonalData source, ItemBatchChange[] rows)
    {
        this.source = source;
        registry = source.TagDefinitions.ToArray();
        Rows = Array.AsReadOnly(rows);
        ChangedCount = rows.Count(x => x.Changed);
    }

    public static IReadOnlyList<ItemBatchCandidate> Candidates(IEnumerable<ItemBrowseRow> rows)
        => Array.AsReadOnly(rows.SelectMany(row => row.CatalogQualities is { } pair
            ? new[] { pair.MatchesNq ? pair.Nq : null, pair.MatchesHq ? pair.Hq : null }.OfType<ItemBrowseRow>()
            : [row]).Select(row => new ItemBatchCandidate(row.Key, row.Item.Name)).DistinctBy(x => x.Key).ToArray());

    public static PersonalItemBatch Preview(PersonalData data, IEnumerable<ItemBatchCandidate> items,
        BatchTagAction tagAction, IEnumerable<Guid> tags, BatchProtectionAction protection)
    {
        if (!Enum.IsDefined(tagAction) || !Enum.IsDefined(protection))
            throw new ArgumentOutOfRangeException(nameof(tagAction));
        var selected = items.ToArray();
        if (selected.Length is < 1 or > 1000 || selected.Any(x => x.Key.ItemId == 0)
            || selected.Select(x => x.Key).Distinct().Count() != selected.Length)
            throw new InvalidDataException("Invalid batch selection.");
        var ids = tags.Distinct().ToArray();
        if (ids.Any(id => !data.TagDefinitions.Any(x => x.Id == id)))
            throw new InvalidDataException("Unknown batch tag.");
        var names = ids.Select(id => data.TagDefinitions.Single(x => x.Id == id).Name).ToArray();
        var rows = selected.Select(item =>
        {
            var profile = data.Items.FirstOrDefault(x => x.Item == item.Key);
            var before = profile?.Tags.ToArray() ?? [];
            var after = tagAction switch
            {
                BatchTagAction.Add => before.Concat(names).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                BatchTagAction.Remove => before.Except(names, StringComparer.OrdinalIgnoreCase).ToArray(),
                _ => before.ToArray(),
            };
            var protect = profile?.IsProtected ?? false;
            return new ItemBatchChange(item, Array.AsReadOnly(before), Array.AsReadOnly(after), protect,
                protection == BatchProtectionAction.Keep ? protect : protection == BatchProtectionAction.Protect);
        }).ToArray();
        return new(data, rows);
    }

    public bool IsCurrent(PersonalData data) => ReferenceEquals(source, data) && registry.SequenceEqual(data.TagDefinitions)
        && Rows.All(row =>
        {
            var profile = data.Items.FirstOrDefault(x => x.Item == row.Item.Key);
            return (profile?.IsProtected ?? false) == row.BeforeProtected
                && new HashSet<string>(profile?.Tags ?? [], StringComparer.OrdinalIgnoreCase).SetEquals(row.BeforeTags);
        });

    public PersonalData Save(PersonalData current, Action<PersonalData> persist)
    {
        if (!IsCurrent(current))
            throw new InvalidOperationException("Batch preview is no longer current.");
        if (ChangedCount == 0)
            return current;
        return PersonalDataEditor.SaveChanges(current, candidate =>
        {
            foreach (var row in Rows.Where(x => x.Changed))
            {
                var profile = candidate.GetOrCreate(row.Item.Key);
                profile.Tags = [.. row.AfterTags];
                profile.IsProtected = row.AfterProtected;
            }
        }, persist);
    }
}
