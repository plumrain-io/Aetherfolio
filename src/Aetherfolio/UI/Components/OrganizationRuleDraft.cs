using Aetherfolio.Core;

namespace Aetherfolio.UI;

internal sealed class OrganizationRuleDraft
{
    public Guid EntryId
    {
        get; private set;
    }
    public Guid? Tag
    {
        get; private set;
    }
    public bool Category
    {
        get; private set;
    }
    public int Priority, Carry, Preference;
    public List<RuleDestination> Route { get; } = [];

    public void Open(InventoryOrganizationEntry entry, IEnumerable<OrganizationRule> rules)
    {
        EntryId = entry.Id;
        Match(entry, rules);
    }

    public void Match(InventoryOrganizationEntry entry, IEnumerable<OrganizationRule> rules, Guid? tag = null, bool category = false)
    {
        Tag = tag;
        Category = category;
        var saved = rules.FirstOrDefault(r => category ? r.Category == entry.Row.Item.NativeCategory?.Id
            : tag.HasValue ? r.Tag == tag : r.Item == entry.Row.Key);
        Priority = saved?.Priority ?? 1;
        Carry = (int)(saved?.Carry ?? 0);
        Preference = (int)(saved?.Preference ?? StoragePreference.Ordered);
        Route.Clear();
        if (saved != null)
            Route.AddRange(saved.Destinations.OrderBy(x => x.Key).Select(x => x.Value));
    }

    public OrganizationRule Build(InventoryOrganizationEntry entry) => new(
        Tag == null && !Category ? entry.Row.Key : null, Tag, Category ? entry.Row.Item.NativeCategory?.Id : null,
        Priority, Carry, (StoragePreference)Preference, Route.Select((d, i) => (d, i)).ToDictionary(x => x.i, x => x.d));
}
