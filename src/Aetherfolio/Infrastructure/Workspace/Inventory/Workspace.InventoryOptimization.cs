using System.Collections.Frozen;

using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private IReadOnlyList<StorageContainer>? lastCapacityInput, capacityStorage;
    private IReadOnlyList<RetainerOwner>? lastCapacityRoster;
    private bool CapacityInputsCurrent => ReferenceEquals(lastCapacityInput, Storage)
        && ReferenceEquals(lastCapacityRoster, RetainerInventory.Owners);
    private IReadOnlyList<RetainerOwner>? capacityOwners;
    public IReadOnlyList<StorageUsage> StorageCapacity { get; private set; } = [];
    public string? StorageCapacityError
    {
        get; private set;
    }
    private void UpdateStorageCapacity()
    {
        var owners = RetainerInventory?.Owners ?? [];
        if (ReferenceEquals(lastCapacityInput, Storage) && ReferenceEquals(lastCapacityRoster, owners))
            return;
        lastCapacityInput = Storage;
        lastCapacityRoster = owners;
        if (capacityStorage != null && capacityOwners != null
            && capacityOwners.Select(x => x.Alias).SequenceEqual(owners.Select(x => x.Alias))
            && InventoryCapacity.SamePlanningFacts(capacityStorage, Storage))
            return;
        capacityStorage = Storage;
        capacityOwners = owners;
        try
        {
            StorageCapacity = InventoryCapacity.Calculate(Storage, owners.Select(x => x.Alias));
            StorageCapacityError = null;
        }
        catch (Exception ex)
        {
            StorageCapacity = [];
            StorageCapacityError = "optimization.capacityInvalid";
            Trace.Fault("inventory.capacity", ex);
        }
    }
    private bool optimizationActive, optimizationRequested;
    private long optimizationRevision, runningOptimizationRevision;
    private int optimizationRecipes;
    private long optimizationCrafts;
    private bool OptimizationSupplyChanged => OptimizationQuery.Supply == SupplySelection.ActiveList
        && (optimizationRecipes != Game.RecipeCatalogRevision || optimizationCrafts != CraftingListRevision);
    private Task<InventoryOptimizationPage>? optimizationTask;
    private BackgroundOperationCancellation? optimizationCancellation;
    private IReadOnlyList<CatalogItem>? optimizationCatalog;
    private IReadOnlyList<StorageContainer>? optimizationStorage;
    private IReadOnlyList<RetainerOwner>? optimizationOwners;
    private PersonalData? optimizationPersonal;
    private ItemKnowledgeIndex? optimizationKnowledge;
    private InventoryOptimizationQuery? runningOptimizationQuery, acceptedOptimizationQuery;
    public InventoryOptimizationQuery OptimizationQuery { get; set; } = new();
    public InventoryOptimizationPage OptimizationResults { get; private set; } = InventoryOptimizationPage.Empty;
    public string? OptimizationError
    {
        get; private set;
    }
    public bool OptimizationBusy => optimizationActive && !updatesPaused && (optimizationRequested || optimizationTask is not null || itemCatalogTask is not null);

    public void SetInventoryOptimizationActive(bool active)
    {
        active &= !disposed && Page == WorkspacePage.InventoryOptimization;
        if (active == optimizationActive)
            return;
        optimizationActive = active;
        if (!active)
        {
            optimizationCancellation?.Cancel();
            InvalidateSimulation();
        }
        optimizationRevision++;
        OptimizationResults = InventoryOptimizationPage.Empty;
        optimizationRequested = active;
        OptimizationError = updatesPaused ? "quick.paused" : null;
        if (active && !updatesPaused)
        {
            if (itemCatalog.Count == 0 && !ItemCatalogFailed)
                LoadItemCatalog();
            if (!KnowledgeFailed)
                LoadKnowledge();
        }
        if (!active)
            ReleaseOptimizationInputs();
    }
    private void ReleaseOptimizationInputs()
    {
        optimizationCatalog = null;
        optimizationStorage = null;
        optimizationOwners = null;
        optimizationPersonal = null;
        optimizationKnowledge = null;
        runningOptimizationQuery = acceptedOptimizationQuery = null;
    }
    public void AnalyzeInventory(bool resetPage = true)
    {
        if (disposed)
            return;
        optimizationCancellation?.Cancel();
        CaptureOptimizationTags();
        if (resetPage)
            OptimizationQuery = OptimizationQuery with
            {
                Page = 0
            };
        optimizationRevision++;
        optimizationRequested = optimizationActive && !updatesPaused;
        OptimizationResults = InventoryOptimizationPage.Empty;
        OptimizationError = updatesPaused ? "quick.paused" : null;
    }
    private void ResetStorageCapacity()
    {
        lastCapacityInput = null;
        lastCapacityRoster = null;
        capacityStorage = null;
        capacityOwners = null;
        StorageCapacity = [];
        StorageCapacityError = null;
    }
    private void ResetInventoryOptimization(bool resetQuery = true)
    {
        InvalidateSimulation();
        ResetStorageCapacity();
        if (resetQuery)
            OptimizationQuery = new();
        AnalyzeInventory(resetPage: resetQuery);
    }
    private void PauseInventoryOptimization()
    {
        InvalidateSimulation();
        ResetStorageCapacity();
        optimizationCancellation?.Cancel();
        optimizationRevision++;
        optimizationRequested = false;
        OptimizationResults = InventoryOptimizationPage.Empty;
        OptimizationError = "quick.paused";
    }
    private void UpdateInventoryOptimization()
    {
        if (disposed || updatesPaused)
            return;
        WriteOrganizationRules();
        UpdateStorageCapacity();
        if (Page != WorkspacePage.InventoryOptimization)
            SetInventoryOptimizationActive(false);
        if (!optimizationActive && optimizationTask is null && simulationTask is null)
            return;
        try
        {
            var owners = capacityOwners!;
            if (optimizationActive && OptimizationQuery.Supply == SupplySelection.ActiveList)
                EnsureRecipeCatalog();
            if (optimizationActive && (!ReferenceEquals(optimizationCatalog, itemCatalog) || !ReferenceEquals(optimizationStorage, capacityStorage)
                || !ReferenceEquals(optimizationOwners, owners) || !ReferenceEquals(optimizationPersonal, Personal)
                || !ReferenceEquals(optimizationKnowledge, Knowledge)
                || OptimizationSupplyChanged))
            {
                optimizationRecipes = Game.RecipeCatalogRevision;
                optimizationCrafts = CraftingListRevision;
                optimizationCatalog = itemCatalog;
                optimizationStorage = capacityStorage;
                optimizationOwners = owners;
                optimizationPersonal = Personal;
                optimizationKnowledge = Knowledge;
                if (optimizationActive)
                    AnalyzeInventory(false);
            }
            UpdateSimulation();
            if (optimizationTask?.IsCompleted == true)
            {
                var task = optimizationTask;
                optimizationTask = null;
                optimizationCancellation = null;
                try
                {
                    var result = task.GetAwaiter().GetResult();
                    if (optimizationActive && runningOptimizationRevision == optimizationRevision)
                    {
                        OptimizationResults = result;
                        OptimizationQuery = OptimizationQuery with
                        {
                            Page = result.Page
                        };
                        acceptedOptimizationQuery = runningOptimizationQuery is { } acceptedQuery ? acceptedQuery with
                        {
                            Page = result.Page
                        } : null;
                        OptimizationError = null;
                        Trace.Event("inventory.optimization.accept", $"rows={result.Total};page={result.Page}");
                    }
                    else
                        Trace.Event("inventory.optimization.discard", "reason=inputsChanged");
                }
                catch (OperationCanceledException) when (!optimizationActive || runningOptimizationRevision != optimizationRevision)
                {
                    Trace.Event("inventory.optimization.discard", "reason=cancelled");
                }
                catch (Exception ex)
                {
                    if (optimizationActive && runningOptimizationRevision == optimizationRevision)
                        OptimizationFailure(ex);
                    else
                        Trace.Fault("inventory.optimization.discardedFailure", ex);
                }
            }
            if (!optimizationActive || !optimizationRequested || optimizationTask is not null || itemCatalogTask is not null)
                return;
            optimizationRequested = false;
            runningOptimizationRevision = optimizationRevision;
            var catalog = itemCatalog;
            var storage = Storage;
            var query = OptimizationQuery with
            {
                ExcludedTagIds = OptimizationQuery.ExcludedTagIds?.ToFrozenSet()
            };
            var knowledge = Knowledge;
            var capacity = StorageCapacity;
            if (StorageCapacityError is not null || organizationRulesUnavailable && query.Scenario != OrganizationScenario.Lossless)
            {
                OptimizationResults = InventoryOptimizationPage.Empty;
                OptimizationError = StorageCapacityError ?? "rules.unavailable";
                return;
            }
            runningOptimizationQuery = OptimizationQuery;
            var aliases = owners.Select(x => x.Alias).ToArray();
            var carry = rules.Values.Where(r => r.Item.HasValue).GroupBy(r => r.Item!.Value)
                .ToDictionary(g => g.Key, g => g.Max(r => r.Carry));
            var recipes = Game.Recipes;
            var entries = query.Supply == SupplySelection.ActiveList ? ActiveCraftingList?.Entries.ToArray() : null;
            var policies = OptimizationPolicy.FromPersonal(Personal, query.ExcludedTagIds);
            optimizationTask = background.RunCancelable(out optimizationCancellation, token =>
            {
                using var operation = Trace.Start("inventory.optimization.query", $"source={query.Source};rule={query.Rule};queryLength={query.Text.Length}");
                try
                {
                    DirectMaterialAnalysis? materials = null;
                    if (entries is not null)
                    {
                        var ids = entries.Select(x => x.RecipeId).ToHashSet();
                        materials = CraftingMaterialAnalyzer.Analyze(entries, recipes.Where(x => ids.Contains(x.Id)).Select(x => x.Definition));
                    }
                    var result = InventoryOptimizer.Analyze(catalog, storage, aliases, policies, query, token, knowledge, capacity, materials, carry);
                    operation.Success($"rows={result.Total};storage={result.Usage.Count}");
                    return result;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    operation.Fail(ex);
                    throw;
                }
            });
        }
        catch (Exception ex)
        {
            optimizationRequested = false;
            OptimizationFailure(ex);
        }
    }
    private void OptimizationFailure(Exception ex)
    {
        OptimizationResults = InventoryOptimizationPage.Empty;
        OptimizationError = ex is ItemQueryException query ? query.Code : "common.failed";
        if (ex is ItemQueryException)
            Trace.Event("inventory.optimization.rejected", $"code={OptimizationError}");
        else
            Trace.Fault("inventory.optimization.accept", ex);
    }
}
