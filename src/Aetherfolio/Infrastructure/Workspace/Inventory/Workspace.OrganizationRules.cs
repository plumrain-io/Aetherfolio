using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private OrganizationRuleStore? organizationStore;
    private ulong rulesOwner;
    private bool organizationRulesUnavailable;
    public bool OrganizationRulesUnavailable => organizationRulesUnavailable;
    private Dictionary<Guid, OrganizationRule>? requestedRules;
    private Dictionary<Guid, OrganizationRule> rules = [];
    private long ruleRevision;
    public IReadOnlyDictionary<Guid, OrganizationRule> OrganizationRules => rules;
    public string? OrganizationRuleStatus
    {
        get; private set;
    }
    public bool CanEditRules => organizationStore != null && CanSave && session.CanRead && !updatesPaused
        && !disposed && session.ConfirmedOwner == rulesOwner && requestedRules == null && !InventoryCacheResetBusy;

    private void ReleaseOrganizationRules()
    {
        organizationStore = null;
        requestedRules = null;
        organizationRulesUnavailable = false;
        rulesOwner = 0;
        rules = [];
        ruleRevision++;
        OrganizationRuleStatus = null;
        OrganizationMode = OrganizationMode.Consolidate;
    }

    private void LoadOrganizationRules(ulong owner)
    {
        try
        {
            var file = partitions.OpenOrganizationRules(owner);
            rules = file.Load().ToDictionary();
            organizationStore = file;
            rulesOwner = owner;
        }
        catch (Exception ex)
        {
            organizationRulesUnavailable = true;
            OrganizationRuleStatus = "rules.unavailable";
            Trace.Fault("organization.rules.load", ex);
        }
    }

    public RuleDestination Destination(InventoryStorageKey key)
        => new(key.Source, key.Owner == 0 ? 0 : RetainerInventory.TokenFor(key.Owner), key.Extra);

    public InventoryStorageKey ResolveDestination(RuleDestination target)
        => new(target.Source, target.Token == 0 ? 0 : RetainerInventory.AliasFor(target.Token), target.Extra);

    // 只响应显式保存。本次指定、试算和界面绘制不写文件。
    public void SaveOrganizationRule(OrganizationRule value)
    {
        if (!CanEditRules)
            return;
        var next = new Dictionary<Guid, OrganizationRule>(rules);
        var id = rules.FirstOrDefault(x => x.Value.Item == value.Item && x.Value.Tag == value.Tag
            && x.Value.Category == value.Category).Key;
        next[id == Guid.Empty ? Guid.NewGuid() : id] = value with
        {
            Destinations = value.Destinations.ToDictionary()
        };
        requestedRules = next;
    }

    public void RemoveOrganizationRule(Guid id)
    {
        if (!CanEditRules || !rules.ContainsKey(id))
            return;
        requestedRules = new(rules);
        requestedRules.Remove(id);
    }

    private void WriteOrganizationRules()
    {
        if (requestedRules is not { } next)
            return;
        requestedRules = null;
        if (!CanEditRules)
        {
            OrganizationRuleStatus = "rules.failed";
            return;
        }
        try
        {
            organizationStore!.Save(next);
            rules = next;
            ruleRevision++;
            OrganizationRuleStatus = "rules.saved";
            AnalyzeInventory(false);
            Trace.Event("organization.rules.saved", $"count={next.Count}");
        }
        catch (Exception ex)
        {
            OrganizationRuleStatus = "rules.failed";
            Trace.Fault("organization.rules.save", ex);
        }
    }

    private OrganizationIntent MakeIntent(InventoryOrganizationEntry entry)
    {
        var row = entry.Row;
        var profile = Personal.Items.FirstOrDefault(x => x.Item == row.Key);
        var tags = Personal.TagDefinitions.Where(t => profile?.Tags.Contains(t.Name, StringComparer.OrdinalIgnoreCase) == true)
            .Select(t => t.Id).ToHashSet();
        var matches = rules.Values.Where(r => r.Matches(row.Key, row.Item.NativeCategory?.Id, tags)).ToArray();
        var routes = matches.Where(r => r.Destinations.Count > 0).OrderBy(r => r.Priority).ToArray();
        var route = routes.FirstOrDefault();
        var carry = matches.Select(r => r.Carry).DefaultIfEmpty().Max();
        var limit = row.Evidence?.BagLimit(carry, entry.Query.Basis);
        AllocationReason? block = row.Protected ? AllocationReason.Protected
            : OptimizationQuery.ExcludedTagIds?.Overlaps(tags) == true ? AllocationReason.Excluded
            : organizationRulesUnavailable ? AllocationReason.Rule
            : OrganizationEntryNeedsReview(entry) ? AllocationReason.Changed
            : row.StackCount is null ? AllocationReason.Unknown : null;
        var available = StorageCapacity.Select(x => x.Storage).ToArray();
        InventoryStorageKey[] targets;
        if (entry.Destination is { } chosen)
            targets = [chosen];
        else if (route != null)
        {
            var ordered = route.Destinations.OrderBy(x => x.Key).Select(x => x.Value).ToArray();
            if (routes.Skip(1).Any(r => r.Priority == route.Priority
                && (r.Preference != route.Preference || !ordered.SequenceEqual(r.Destinations.OrderBy(x => x.Key).Select(x => x.Value)))))
                block ??= AllocationReason.Conflict;
            targets = ordered.Select(ResolveDestination).Where(available.Contains).ToArray();
            if (targets.Length == 0)
                block ??= AllocationReason.Rule;
        }
        else
            targets = available;
        if (entry.Destination == null && route == null && rules.Values.Any(r => r.Tag.HasValue
            && !Personal.TagDefinitions.Any(t => t.Id == r.Tag)))
            block ??= AllocationReason.Rule;
        if (limit is null && row.Locations.Any(x => x.Source == "current") && entry.Origin?.Source is null or "current")
        {
            targets = targets.Where(x => x.Source == "current" && OrganizationMode == OrganizationMode.Consolidate).ToArray();
            if (targets.Length == 0)
                block ??= AllocationReason.Demand;
        }
        return new(entry.Id, row.Key, row.Item.StackSize ?? 0, entry.Query.Source, targets,
            entry.Requested, limit, block, entry.Destination.HasValue || entry.Requested.HasValue || entry.Origin.HasValue,
            entry.Destination.HasValue || route != null, entry.Origin, route?.Preference ?? StoragePreference.Concentrate,
            PreferNet: OrganizationMode == OrganizationMode.Consolidate && route == null && entry.Destination == null,
            BoundSlot: entry.BoundSlot);
    }
}
