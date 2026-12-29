using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    public InventoryOrganizationChecklist OrganizationChecklist { get; } = new();
    private IReadOnlyList<StorageContainer>? checklistStorage;
    private PersonalData? checklistPersonal;
    private readonly Dictionary<Guid, bool> checklistReview = [];
    private sealed record SimulationStamp(long Scope, long List, IReadOnlyList<StorageContainer> Storage,
        PersonalData Personal, IReadOnlyList<RetainerOwner> Owners, long Crafts, OrganizationMode Mode, long Rules, IReadOnlySet<Guid>? Exclusions);
    private SimulationStamp? simulationStamp;
    private Task<OrganizationSimulation>? simulationTask;
    private BackgroundOperationCancellation? simulationCancellation;
    private OrganizationSimulation? simulation;
    private bool simulationRequested;
    public OrganizationMode OrganizationMode
    {
        get; set;
    }
    public bool SimulationBusy => simulationRequested || simulationTask is not null;
    public string? SimulationError
    {
        get; private set;
    }
    public OrganizationSimulation? Simulation => SimulationCurrent ? simulation : null;
    public bool SimulationStale => simulation is not null && !SimulationCurrent;
    private bool SimulationCurrent => simulationStamp is { } stamp && optimizationActive && !updatesPaused
        && session.CanRead && !InventoryCacheResetBusy && stamp.Scope == PersonalScopeRevision
        && stamp.List == OrganizationChecklist.Revision && CapacityInputsCurrent && ReferenceEquals(stamp.Storage, capacityStorage)
        && ReferenceEquals(stamp.Owners, capacityOwners) && ReferenceEquals(stamp.Personal, Personal)
        && stamp.Crafts == CraftingListRevision && stamp.Mode == OrganizationMode && stamp.Rules == ruleRevision
        && (stamp.Exclusions?.SetEquals(OptimizationQuery.ExcludedTagIds ?? new HashSet<Guid>()) ?? OptimizationQuery.ExcludedTagIds == null);

    public void RequestSimulation() => simulationRequested = optimizationActive && !SimulationBusy
        && !InventoryCacheResetBusy && session.CanRead && !updatesPaused;

    private void InvalidateSimulation()
    {
        simulationCancellation?.Cancel();
        simulationStamp = null;
        simulation = null;
        simulationRequested = false;
        SimulationError = null;
    }

    private void UpdateSimulation()
    {
        try
        {
            if (simulationTask != null && !SimulationCurrent)
                simulationCancellation?.Cancel();
            if (simulationTask?.IsCompleted == true)
            {
                var task = simulationTask;
                simulationTask = null;
                simulationCancellation = null;
                var result = task.GetAwaiter().GetResult();
                if (SimulationCurrent)
                    simulation = result;
                else if (simulationStamp != null)
                    SimulationError = "sim.stale";
            }
            if (!simulationRequested || simulationTask != null)
                return;
            simulationRequested = false;
            simulation = null;
            SimulationError = null;
            simulationStamp = new(PersonalScopeRevision, OrganizationChecklist.Revision, capacityStorage!, Personal, capacityOwners!,
                CraftingListRevision, OrganizationMode, ruleRevision, OptimizationQuery.ExcludedTagIds);
            if (!SimulationCurrent || StorageCapacityError != null)
            {
                SimulationError = "sim.stale";
                return;
            }
            var mode = OrganizationMode;
            var storage = Storage;
            var owners = RetainerInventory.Owners.Select(x => x.Alias).ToArray();
            var intents = OrganizationChecklist.Entries.Where(e => !e.Completed).Select(MakeIntent).ToArray();
            simulationTask = background.RunCancelable(out simulationCancellation, token =>
            {
                using var operation = Trace.Start("inventory.simulate", $"items={intents.Length}");
                var result = OrganizationSimulator.Run(storage, owners, intents, mode, token);
                operation.Success($"rows={result.Rows.Count};net={result.NetReleased}");
                return result;
            });
        }
        catch (OperationCanceledException) when (!SimulationCurrent)
        {
            if (simulationStamp != null)
                SimulationError = "sim.stale";
        }
        catch (Exception ex)
        {
            Trace.Fault("inventory.simulate", ex);
            if (simulationStamp != null)
                SimulationError = "common.failed";
        }
    }

    private void ResetOrganizationChecklist()
    {
        InvalidateSimulation();
        OrganizationChecklist.Clear();
        checklistReview.Clear();
        checklistStorage = null;
        checklistPersonal = null;
    }

    public bool AddOrganizationEntry(ItemKey item)
    {
        if (disposed || updatesPaused || InventoryCacheResetBusy || !session.CanRead || !optimizationActive || OptimizationBusy
            || OptimizationSupplyChanged || runningOptimizationRevision != optimizationRevision || acceptedOptimizationQuery != OptimizationQuery)
            return false;
        // 分析结果必须仍属于当前输入；不能把旧角色、旧筛选或旧快照结果加入清单。
        if (!CapacityInputsCurrent || !ReferenceEquals(optimizationStorage, capacityStorage) || !ReferenceEquals(optimizationPersonal, Personal)
            || !ReferenceEquals(optimizationCatalog, itemCatalog) || !ReferenceEquals(optimizationKnowledge, Knowledge)
            || !ReferenceEquals(optimizationOwners, capacityOwners)
            || OptimizationResults.AllRows.FirstOrDefault(x => x.Key == item) is not { } row)
            return false;
        try
        {
            if (OrganizationChecklist.Entries.Count >= InventoryOrganizationChecklist.MaximumEntries)
            {
                NoticeKey = "checklist.full";
                return false;
            }
            var added = OrganizationChecklist.Add(row, OptimizationQuery, Storage, DateTimeOffset.UtcNow, CraftingListRevision);
            NoticeKey = added ? "checklist.added" : "checklist.duplicate";
            Trace.Event("inventory.checklist.add", $"added={added};entries={OrganizationChecklist.Entries.Count};rule={OptimizationQuery.Rule}");
            return added;
        }
        catch (Exception ex)
        {
            Fail("inventory.checklist.add", ex);
            return false;
        }
    }

    public bool OrganizationEntryNeedsReview(InventoryOrganizationEntry entry)
    {
        if (entry.Query.Supply == SupplySelection.ActiveList && entry.CraftsRevision != CraftingListRevision)
            return true;
        var reviewStorage = CapacityInputsCurrent ? capacityStorage : Storage;
        if (!ReferenceEquals(checklistStorage, reviewStorage) || !ReferenceEquals(checklistPersonal, Personal))
        {
            checklistReview.Clear();
            checklistStorage = reviewStorage;
            checklistPersonal = Personal;
        }
        if (checklistReview.TryGetValue(entry.Id, out var review))
            return review;
        // 移除/重新加入不让旧条目的诊断缓存无限增长。
        if (checklistReview.Count >= InventoryOrganizationChecklist.MaximumEntries)
            checklistReview.Clear();
        try
        {
            return checklistReview[entry.Id] = entry.NeedsReview(Storage, Personal);
        }
        catch (Exception ex)
        {
            Trace.Fault("inventory.checklist.review", ex);
            return checklistReview[entry.Id] = true;
        }
    }
}
