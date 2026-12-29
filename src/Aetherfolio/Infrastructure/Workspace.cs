using System.Text.Json;

using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Integrations;

using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Inventory.InventoryEventArgTypes;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace : IDisposable
{
    private readonly IFramework framework;
    private readonly IGameInventory inventory;
    private readonly IClientState client;
    private readonly IPlayerState player;
    private readonly IGameGui gameGui;
    private readonly ICondition conditions;
    private PersonalDataStore? store;
    private readonly CharacterDataPartition partitions;
    private readonly CharacterSessionTracker session = new();
    private readonly GameReadinessGate runtimeReadiness = new();
    private readonly DeveloperApi? developerApi;
    private bool disposed;
    private readonly BackgroundWorkScope background = new();
    private bool updatesPaused;
    private volatile bool refreshRequested;
    private volatile bool progressRequested;
    private volatile bool integrationRequested;
    private readonly InventoryRefreshGate inventoryRefresh = new();
    private int inventoryInvalidated;
    private bool rebuildPlanAfterRefresh;
    public bool InventoryPending => inventoryRefresh.Pending || Volatile.Read(ref inventoryInvalidated) != 0 || refreshRequested;
    public bool InventoryRefreshDeferred => inventoryRefresh.Deferred;
    public InventoryActivityBlock InventoryRefreshActivity => inventoryRefresh.Activity;
    public DateTimeOffset? InventoryRefreshResumeAfter => inventoryRefresh.ResumeAfter;
    public string RuntimeReadinessReason => runtimeReadiness.Reason;
    private DateTimeOffset lastIntegrationCheck;
    private DateTimeOffset lastDiagnosticPublish;
    private Task<IReadOnlyList<RecipeFact>>? catalogTask;
    public TextLocalizer Text { get; } = new(UiText.LoadAll());
    public DiagnosticTrace Trace
    {
        get;
    }
    public LocalTableStateStore LocalTableStates
    {
        get;
    }
    public ShortcutCommands? Shortcuts
    {
        get; internal set;
    }
    public NamePrivacy Privacy { get; internal set; } = new();
    public PersonalData Personal { get; private set; } = new();
    public bool CanSave
    {
        get; private set;
    }
    public long PersonalScopeRevision
    {
        get; private set;
    }
    public bool HasUnassignedLegacy => partitions.HasUnassignedLegacy;
    public bool Recovered
    {
        get; private set;
    }
    public LocalGameData Game
    {
        get;
    }
    public OptionalPlugins Integrations
    {
        get;
    }
    public RetainerInventorySource RetainerInventory
    {
        get;
    }
    public CharacterInventorySource CharacterInventory
    {
        get;
    }
    public SaddlebagInventorySource SaddlebagInventory
    {
        get;
    }
    public IReadOnlyList<StorageContainer> Storage { get; private set; } = [];
    private IReadOnlyList<StorageContainer>? observedCurrentStorage;
    private IReadOnlyList<StorageContainer>? observedRetainerStorage;
    private IReadOnlyList<StorageContainer>? observedSaddlebagStorage;
    private string? noticeKey;
    public long NoticeRevision
    {
        get; private set;
    }
    public string? NoticeKey
    {
        get => noticeKey;
        set
        {
            noticeKey = value;
            // 同一文案也可能来自新操作，不能靠字符串变化判断是否需要再次反馈。
            NoticeRevision++;
        }
    }
    public string? DiagnosticCode
    {
        get; private set;
    }
    public string Query
    {
        get => ItemPage.Query; set => ItemPage.Query = value;
    }
    // 尚未迁移的业务保存入口复用 Session 草稿，实际状态所有者不再是目录或 Workspace。
    public ItemFact? SelectedItem => ItemInformation.Item;
    public bool SelectedHq => ItemInformation.Hq;
    public ItemKey SelectedKey => ItemInformation.Key;
    public string Tags
    {
        get => ItemInformation.Tags; set => ItemInformation.Tags = value;
    }
    public string Note
    {
        get => ItemInformation.Note; set => ItemInformation.Note = value;
    }
    public bool Protected
    {
        get => ItemInformation.Protected; set => ItemInformation.Protected = value;
    }
    public long Retain
    {
        get => ItemInformation.Retain; set => ItemInformation.Retain = value;
    }
    public bool PolicyInputValid
    {
        get => ItemInformation.InputValid; set => ItemInformation.InputValid = value;
    }
    public bool PolicyDirty => ItemInformation.IsDirty(Personal);
    public HashSet<uint> SelectedRecipes { get; } = [];
    public HashSet<ItemKey> DirectPurchase { get; } = [];
    public MaterialPlan? Plan
    {
        get; private set;
    }
    public bool IsLoadingCatalog => catalogTask is not null;

    public Workspace(IDalamudPluginInterface pluginInterface, IDataManager data, IPlayerState player,
        IClientState client, IGameInventory inventory, IUnlockState unlocks, IFramework framework, DiagnosticTrace trace, IGameGui gameGui, IGameInteropProvider interop, IChatGui chat, ICondition conditions)
    {
        this.player = player;
        this.client = client;
        this.inventory = inventory;
        this.framework = framework;
        Trace = trace;
        this.gameGui = gameGui;
        this.conditions = conditions;
        // Print 只排队本地聊天显示，不向游戏聊天频道发送消息。
        printItemLink = key => chat.Print(Dalamud.Game.Text.SeStringHandling.SeString.CreateItemLink(key.ItemId, key.IsHQ), "Aetherfolio");
        Game = new(data, player, client, unlocks, framework, trace, gameGui, interop);
        retainerInterlock = new(pluginInterface);
        Integrations = new(retainerInterlock, trace);
        partitions = new(pluginInterface.GetPluginConfigDirectory());
        achievementCounterWriter = new(trace, "achievements.cache");
        LocalTableStates = new(Path.Combine(pluginInterface.GetPluginConfigDirectory(), "local-table-states.json"),
            error => Trace.Fault("ui.tables.preferences", error));
        StaticGameIndex = new(Path.Combine(pluginInterface.GetPluginConfigDirectory(), "static-index", "game-data.sqlite3"),
            StaticGameDataFingerprint.Create(data));
        relatedRecipeLookup = new(background, ReadRelatedRecipeCounts, error => Trace.Fault("staticIndex.recipeOutputs", error));
        Trace.Event("staticIndex.available", StaticGameIndex.IsEnabled ? "candidate=recipeOutputs" : "candidate=none");
        CharacterInventory = new(trace, partitions);
        RetainerInventory = new(trace, partitions,
            Game.ReadRetainerInventory,
            now => conditions[ConditionFlag.OccupiedSummoningBell] ? Game.ObserveRetainers(now) : null,
            Game.ReadRetainerFinder, Game.ReadRetainerMarket, Game.ReadRetainerEquipment);
        SaddlebagInventory = new(trace, partitions, Game.ReadSaddlebagInventory);
        Text.MissingKey += OnMissingKey;
        Text.LocaleChanged += OnLocaleChanged;
        developerApi = DeveloperApi.TryStart(pluginInterface.IsDev, pluginInterface.GetPluginConfigDirectory(), (level, details) => Trace.Event("developerApi." + level.ToLowerInvariant(), details));
        inventory.InventoryChangedRaw += OnInventoryChanged;
        framework.Update += OnUpdate;
        LoadItemCatalog();
        Trace.Info(
            "workspace.ready",
            $"apiCompatible={Game.IsCompatible} nativeCompatible={Game.IsNativeCompatible} inventoryOrderCompatible={Game.IsInventoryOrderCompatible} retainerCompatible={Game.IsRetainerCompatible} saddlebagCompatible={Game.IsSaddlebagCompatible} developerApi={developerApi is not null}");
    }

    private void OnMissingKey(string key) => Trace.Event("localization.missing", $"key={key}");
    private void OnLocaleChanged(object? sender, EventArgs e)
    {
        Personal.Locale = Text.Locale;
    }
    private void OnInventoryChanged(IReadOnlyCollection<InventoryEventArgs> events) => Interlocked.Exchange(ref inventoryInvalidated, 1);
    public void RequestRefresh()
    {
        updatesPaused = false;
        refreshRequested = true;
        Trace.Event("inventory.request");
    }

    private void OnUpdate(IFramework sender)
    {
        if (disposed)
            return;
        try
        {
            if (developerApi?.TakeRefreshRequest() == true)
            {
                RequestRefresh();
                progressRequested = true;
                integrationRequested = true;
                if (catalogTask is null && Game.Recipes.Count == 0)
                    LoadRecipes();
            }
            var now = DateTimeOffset.UtcNow;
            var couldRead = session.CanRead;
            var sessionChanged = session.Observe(client.IsLoggedIn, player.IsLoaded, player.IsLoaded ? player.ContentId : 0);
            if (sessionChanged || couldRead && !session.CanRead)
                developerApi?.ClearMcpModel();
            if (sessionChanged)
            {
                StopRetainerAutomation(reset: true);
                ResetInventoryExport();
                ReleaseSupply();
                Game.Clear("session.changed");
                Plan = null;
                SelectedRecipes.Clear();
                RecipeSelectionRevision++;
                DirectPurchase.Clear();
                ResetGatheringNotebookProgressState();
                Storage = [];
                observedCurrentStorage = observedRetainerStorage = observedSaddlebagStorage = null;
                ResetRecipeProgressState(requestAgain: true);
                ResetAchievements();
                ResetRelatedRecipes();
                var owner = session.CanRead ? player.ContentId : 0;
                var inventoryOwner = cacheResetTask is not null && cacheResetRunningOwner == owner ? 0 : owner;
                CharacterInventory.SwitchScope(inventoryOwner);
                if (CharacterInventory.Sample is { } cached)
                    Game.RestoreInventory(cached);
                RetainerInventory.SwitchScope(inventoryOwner);
                SaddlebagInventory.SwitchScope(inventoryOwner);
                ClearNativeItemTooltipSnapshot();
                inventoryRefresh.Reset(initialize: owner != 0);
                BrowseOwner = 0;
                runtimeReadiness.Reset();
                rebuildPlanAfterRefresh = false;
                SwitchPersonalScope(session.CanRead ? player.ContentId : 0);
                refreshRequested = false;
                progressRequested = Game.Recipes.Count > 0;
                Trace.Event("session.reset", "goals=0 plan=none");
            }
            UpdateInventoryExport();
            // 即使业务熔断或正在维护，换角/登出仍先清作用域，避免旧角色信息留在UI。
            if (UpdateInventoryCacheReset(client.IsLoggedIn && player.IsLoaded ? player.ContentId : 0) || updatesPaused)
            {
                StopRetainerAutomation();
                Game.SuspendCabinet();
                Game.ResetSaddlebagReadContext();
                UpdateNativeTooltipIngredientPatchIndex(canBuild: false);
                ClearNativeItemTooltipSnapshot();
                InvalidateNotebookActions();
                CancelNotebookIndexWork();
                SetItemNamesActivity(false);
                relatedRecipeLookup?.Tick(false, now);
                return;
            }
            if (!session.CanRead && (Game.Snapshot.Quality == DataQuality.Fresh || couldRead))
            {
                Game.InvalidateInventory("session.notReady");
                Plan = null;
                ResetRecipeProgressState(requestAgain: false);
                RetainerInventory.Suspend();
                SaddlebagInventory.Suspend();
            }
            if (session.CanRead && !couldRead)
            {
                inventoryRefresh.Reset(inventoryRefresh.InitialReadPending);
                progressRequested = Game.Recipes.Count > 0;
            }
            var wasReady = Game.IsRuntimeReady;
            runtimeReadiness.Observe(now, session.CanRead,
                conditions[ConditionFlag.BetweenAreas] || conditions[ConditionFlag.BetweenAreas51], client.TerritoryType, client.Instance);
            Game.IsRuntimeReady = runtimeReadiness.CanRead;
            // 先更新动作门禁；采集/制作抑制库存刷新时仍能明确显示笔记不可打开的原因。
            UpdateNotebooks(ReadNotebookActivity(), now);
            if (wasReady != Game.IsRuntimeReady)
            {
                Trace.Event("runtime.readiness", $"ready={Game.IsRuntimeReady} reason={runtimeReadiness.Reason}");
                if (!Game.IsRuntimeReady)
                {
                    Game.InvalidateInventory("inventory.transition");
                    RetainerInventory.Suspend();
                    SaddlebagInventory.Suspend();
                    Plan = null;
                    ResetRecipeProgressState(requestAgain: false);
                }
                else
                {
                    inventoryRefresh.Reset(inventoryRefresh.InitialReadPending);
                    ResetRecipeProgressState(requestAgain: true);
                }
            }
            var wasDeferred = inventoryRefresh.Deferred;
            var currentInventoryActivity = ReadInventoryRefreshActivity(session.CanRead);
            var previousInventoryActivity = inventoryRefresh.Activity;
            inventoryRefresh.SetActivity(now, currentInventoryActivity);
            if (previousInventoryActivity != currentInventoryActivity)
                Trace.Event("inventory.activity", $"flags={currentInventoryActivity}");
            var staticIndexIdle = Game.IsRuntimeReady && !inventoryRefresh.Deferred && !conditions[ConditionFlag.InCombat]
                && !conditions[ConditionFlag.BoundByDuty] && !conditions[ConditionFlag.BoundByDuty56]
                && !conditions[ConditionFlag.BoundByDuty95];
            SetItemNamesActivity(staticIndexIdle);
            relatedRecipeLookup?.Tick(staticIndexIdle, now);
            if (!wasDeferred && inventoryRefresh.Deferred)
                Trace.Event("inventory.deferred", $"activity={inventoryRefresh.Activity}");
            if (Interlocked.Exchange(ref inventoryInvalidated, 0) != 0)
            {
                inventoryRefresh.Signal(now);
                rebuildPlanAfterRefresh |= Plan is not null;
                Plan = null;
                Game.MarkInventoryPending();
                RetainerInventory.MarkPending(now);
                SaddlebagInventory.MarkPending(now);
            }
            // 初始化及显式刷新都不能越过切区门禁；恢复稳定后再消费一次。
            var initializingInventory = inventoryRefresh.InitialReadPending;
            var refreshedInventory = false;
            if (Game.IsRuntimeReady && inventoryRefresh.Take(now, refreshRequested))
            {
                using var operation = Trace.Start("inventory.refresh", $"initial={initializingInventory};manual={refreshRequested}");
                refreshRequested = false;
                Game.RefreshInventory();
                refreshedInventory = true;
                CharacterInventory.Observe(Game.InventorySample, Game.Snapshot.Quality, now);
                if (Plan is not null || rebuildPlanAfterRefresh)
                {
                    rebuildPlanAfterRefresh = false;
                    BuildPlan();
                }
                operation.Success($"quality={Game.Snapshot.Quality} rows={Game.Locations.Select(x => x.Item).Distinct().Count()} slots={Game.Locations.Count} reason={Game.LastError ?? "none"}");
            }
            // 每帧观察访问身份，重扫描另有250ms节流和变动防抖；生产活动期间仍抑制。
            if (session.CanRead && Game.IsRetainerCompatible && Game.IsRuntimeReady
                && (!inventoryRefresh.Deferred || refreshedInventory))
                RetainerInventory.Refresh(now, force: refreshedInventory);
            else
                RetainerInventory.Suspend();
            if (wasDeferred && !inventoryRefresh.Deferred)
                Trace.Event("inventory.resumed", "reason=activityStopped");
            // 鞍囊窗口有自己的低频采样节奏；主背包刷新事件不能作为唯一触发源。
            // 读取器只允许已见证窗口的短期关包收尾；不可读时保留历史快照。
            if (session.CanRead && Game.IsRuntimeReady && !inventoryRefresh.Deferred)
                SaddlebagInventory.Refresh(now);
            else
            {
                Game.ResetSaddlebagReadContext();
                SaddlebagInventory.Suspend();
            }
            RetainerInventory.Tick(now);
            SaddlebagInventory.Tick(now);
            CharacterInventory.Tick(now);
            UpdateRetainerAutomation(now);
            if (session.CanRead && staticIndexIdle && !conditions[ConditionFlag.LoggingOut])
                Game.ObserveCabinet(session.ConfirmedOwner ?? 0, now);
            else
                Game.SuspendCabinet();
            if (!ReferenceEquals(observedCurrentStorage, Game.Containers) || !ReferenceEquals(observedRetainerStorage, RetainerInventory.Containers)
                || !ReferenceEquals(observedSaddlebagStorage, SaddlebagInventory.Containers))
            {
                observedCurrentStorage = Game.Containers;
                observedRetainerStorage = RetainerInventory.Containers;
                observedSaddlebagStorage = SaddlebagInventory.Containers;
                Storage = Array.AsReadOnly(Game.Containers.Concat(SaddlebagInventory.Containers).Concat(RetainerInventory.Containers).ToArray());
            }
            UpdateStorageCapacity();
            UpdateNativeTooltipIngredientPatchIndex(staticIndexIdle);
            UpdateNativeItemTooltipSnapshot();
            if (integrationRequested || now - lastIntegrationCheck > TimeSpan.FromSeconds(30))
            {
                integrationRequested = false;
                lastIntegrationCheck = now;
                Integrations.Refresh();
            }
            UpdateRecipeProgress();
            if (catalogTask?.IsCompleted == true)
            {
                var task = catalogTask;
                catalogTask = null;
                try
                {
                    Game.SetCatalog(task.GetAwaiter().GetResult());
                    Trace.Event("catalog.accept", $"rows={Game.Recipes.Count}");
                    progressRequested = true;
                }
                catch (Exception ex)
                {
                    RecipeCatalogFailed = true;
                    Trace.Fault("catalog.accept", ex);
                }
            }
            UpdateRecipeBrowser();
            var achievementActivity = ReadNotebookActivity();
            // 切区标志可能先于区域稳定门禁消失，这段等待仍属于可恢复过渡。
            if (!Game.IsRuntimeReady && session.CanRead
                && runtimeReadiness.Reason is "zone.transition" or "zone.settling")
                achievementActivity |= NotebookActivity.Transition;
            UpdateAchievements(now, achievementActivity, conditions[ConditionFlag.LoggingOut]);
            UpdateItemBrowser();
            UpdateItemNames();
            UpdateQuickSearch();
            UpdateOwnedSearch();
            UpdateKnowledge();
            UpdateInventoryOptimization();
            UpdateCraftingSupply();
            OpenRequestedMap();
            PrintRequestedItemLink();
            if (developerApi is not null && now - lastDiagnosticPublish > TimeSpan.FromSeconds(1))
            {
                lastDiagnosticPublish = now;
                PublishDiagnostics();
            }
        }
        catch (Exception ex)
        {
            StopRetainerAutomation();
            updatesPaused = true;
            Plan = null;
            ClearNativeItemTooltipSnapshot();
            SetItemNamesActivity(false);
            relatedRecipeLookup?.Reset();
            Interlocked.Exchange(ref requestedItemLink, null);
            InvalidateNotebookActions();
            CancelNotebookIndexWork();
            ExceptionBoundary.Run("framework.invalidate", () => Game.Clear("framework.failed"), (name, error) => Trace.Fault(name, error));
            RetainerInventory.Suspend();
            SaddlebagInventory.Suspend();
            Storage = [];
            PauseItemBrowser();
            PauseQuickSearch();
            PauseOwnedSearch();
            PauseInventoryOptimization();
            ReleaseSupply();
            PauseRecipeBrowser();
            PauseAchievements();
            Fail("framework.update", ex);
            // 发布不再读取游戏的最小故障快照，避免网络端继续声称上次 Fresh 仍是当前状态。
            developerApi?.PublishSnapshot("{\"updatesPaused\":true,\"inventory\":{\"quality\":\"Unavailable\",\"isComplete\":false},\"errorCode\":\"framework.failed\"}");
        }
    }

    public void LoadPolicy()
    {
        ItemInformation.LoadPolicy(Personal);
        NoticeKey = null;
    }
    public void LoadRecipes()
    {
        if (disposed || updatesPaused || catalogTask is not null)
            return;
        recipeCatalogRequested = true;
        RecipeCatalogFailed = false;
        NoticeKey = null;
        // 静态表解析在后台；原生完成状态只在 Framework 回调读取。
        if (Game.Recipes.Count == 0)
            catalogTask = background.Run(token =>
        {
            using var operation = Trace.Start("catalog.read");
            try
            {
                var result = Game.ReadRecipeCatalog(token);
                operation.Success($"rows={result.Count}");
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
        else
            progressRequested = true;
        Trace.Event("catalog.request", $"background={catalogTask is not null}");
    }
    private static RecipeGoal ToGoal(RecipeFact recipe) => new(recipe.Id, recipe.Definition.Output, recipe.Definition.Yield, recipe.Completion switch
    {
        RecipeCompletion.Complete => GoalProgress.Complete,
        RecipeCompletion.Incomplete => GoalProgress.Incomplete,
        RecipeCompletion.Locked => GoalProgress.Locked,
        _ => GoalProgress.Unknown
    });
    private IEnumerable<RecipeGoal> CurrentRecipeGoals() => Game.Recipes.Select(ToGoal);

    public void BuildPlan()
    {
        using var operation = Trace.Start("plan.build", $"selected={SelectedRecipes.Count} purchaseOverrides={DirectPurchase.Count}");
        try
        {
            var actionable = GoalSelection.Actionable(SelectedRecipes, Game.Recipes.Select(ToGoal)).Select(x => x.RecipeId).ToHashSet();
            var targets = Game.Recipes.Where(x => actionable.Contains(x.Id) && x.IsFirstCraftCandidate).ToArray();
            if (targets.Length == 0)
            {
                NoticeKey = "plan.empty";
                Plan = null;
                operation.Success("actionable=0");
                return;
            }
            var outputs = targets.Select(x => x.Definition.Output).ToHashSet();
            var counts = Game.Locations.Where(x => !outputs.Contains(x.Item)).GroupBy(x => x.Item).ToDictionary(x => x.Key, x => x.Sum(y => y.Quantity));
            var snapshot = new InventorySnapshot("current.plan", "current", Game.Snapshot.Quality, counts, Game.Snapshot.IsComplete, Game.Snapshot.CapturedAt);
            // 同产物多配方必须先选确定来源；目标配方优先，其余按等级/ID固定选择。
            var selectedDefinitions = targets.Concat(Game.Recipes.Where(x => x.IsFirstCraftCandidate)).DistinctBy(x => x.Definition.Output).Select(x => x.Definition);
            Plan = new MaterialPlanner(selectedDefinitions).Expand(targets.Select(x => new MaterialTarget(x.Definition.Output, x.Definition.Yield)), snapshot, DirectPurchase);
            NoticeKey = null;
            operation.Success($"targets={targets.Length} rows={Plan.Requirements.Count} unknownInventory={Plan.HasUnknownInventory}");
        }
        catch (AmbiguousGoalException ex)
        {
            Plan = null;
            NoticeKey = "plan.ambiguous";
            operation.Fail(ex);
        }
        catch (MaterialCycleException ex)
        {
            Plan = null;
            NoticeKey = "plan.cycle";
            operation.Fail(ex);
        }
        catch (Exception ex)
        {
            Plan = null;
            operation.Fail(ex);
            Fail("plan.build", ex);
        }
    }
    public void InvalidatePlan() => Plan = null;
    public string ExportPlan()
    {
        if (Plan is null)
            return "";
        Trace.Event("plan.export", $"rows={Plan.Procurement.Count()}");
        var lines = new List<string> { Text.T("plan.exportTitle"), Text.T("plan.scope") };
        foreach (var requirement in Plan.Procurement)
        {
            var fact = Game.FindItem(requirement.Item.ItemId);
            lines.Add($"{fact?.Name ?? requirement.Item.ToString()} [ItemId={requirement.Item.ItemId},HQ={requirement.Item.IsHQ}] " +
                Text.T("plan.summary", new
                {
                    required = requirement.RequiredQuantity,
                    available = FormatCount(requirement.AvailableQuantity),
                    missing = FormatCount(requirement.MissingQuantity)
                }));
            lines.AddRange(MaterialSourceText.Export(requirement.Item, Knowledge, KnowledgeFailed, Text,
                id => Game.FindItem(id)?.Name ?? "#" + id));
        }
        return string.Join(Environment.NewLine, lines);
    }
    public string FormatCount(long? count) => count?.ToString("N0", Text.Culture) ?? Text.T("common.unknown");
    public string ExportDiagnostics()
    {
        var lines = new List<string>
        {
            Text.T("settings.version"),
            $"TraceSession={Trace.SessionId}",
            $"TraceSequence={Trace.Sequence}",
            $"ApiCompatible={Game.IsCompatible}",
            $"NativeCompatible={Game.IsNativeCompatible}",
            $"InventoryCompatible={Game.IsInventoryCompatible}",
            $"NativeTooltipCompatible={Game.IsNativeTooltipCompatible}",
            $"RetainerInteractionCompatible={Game.CanInteractWithRetainers}",
            $"RetainerWithdrawalCompatible={Game.CanWithdrawFromRetainers}",
            $"InventoryOrderCompatible={Game.IsInventoryOrderCompatible}",
            $"RetainerCompatible={Game.IsRetainerCompatible}",
            $"SaddlebagCompatible={Game.IsSaddlebagCompatible}",
            $"CabinetCompatible={Game.CabinetCompatible}",
            $"GearRegistrationCompatible={Game.GearRegistrationCompatible}",
            $"CraftingNotebookCompatible={Game.IsNativeNotebookCompatible(NotebookKind.Crafting)}",
            $"GatheringNotebookCompatible={Game.IsNativeNotebookCompatible(NotebookKind.Gathering)}",
            $"AchievementListRequestCompatible={Game.IsNativeAchievementListRequestCompatible}",
            $"AchievementProgressCompatible={Game.IsNativeAchievementProgressCompatible}",
            $"RecipeProgressCompatible={Game.IsNativeRecipeProgressCompatible}",
            $"GatheringProgressCompatible={Game.IsNativeGatheringProgressCompatible}",
            $"AchievementCompletionReady={AchievementCompletionReady}",
            $"AchievementCompletionWait={achievementCompletionWaitReason ?? "none"}",
            $"InventoryQuality={Game.Snapshot.Quality}",
            $"InventoryRefreshPending={InventoryPending}",
            $"InventoryRefreshDeferred={InventoryRefreshDeferred}",
            $"InventoryRefreshActivity={InventoryRefreshActivity}",
            $"InventoryRefreshResumeAfter={InventoryRefreshResumeAfter?.ToUniversalTime().ToString("O") ?? "none"}",
            $"RuntimeReady={Game.IsRuntimeReady}",
            $"RuntimeReadiness={RuntimeReadinessReason}",
            $"InventoryReadError={Game.LastError ?? "none"}",
            $"PersonalDataWritable={CanSave}",
            $"ErrorCode={DiagnosticCode ?? "none"}",
            $"InventoryCacheWritable={CharacterInventory.CacheWritable}",
            $"RetainerCacheWritable={RetainerInventory.CacheWritable}",
            $"RetainerRosterOwners={RetainerInventory.Owners.Count}",
            $"RetainerRosterWritable={RetainerInventory.RosterCacheWritable}",
            $"RetainerObserveStatus={Game.RetainerObserveStatus}",
            $"RetainerReadStatus={Game.RetainerReadStatus}",
            $"RetainerFinderStatus={Game.RetainerFinderStatus}",
            $"RetainerPositionStage={RetainerInventory.PositionStage}",
            $"RetainerFinderStage={RetainerInventory.FinderStage}",
            $"RetainerCaptureMilliseconds={RetainerInventory.LastCaptureMilliseconds:F3}",
            $"RetainerCaptureMaximumMilliseconds={RetainerInventory.MaximumCaptureMilliseconds:F3}",
            $"RetainerFinderMilliseconds={RetainerInventory.LastFinderMilliseconds:F3}",
            $"RetainerFinderMaximumMilliseconds={RetainerInventory.MaximumFinderMilliseconds:F3}",
            $"RetainerMarketReadStatus={Game.RetainerMarketStatus}",
            $"RetainerMarketStage={RetainerInventory.MarketStage}",
            $"RetainerMarketOwners={RetainerInventory.MarketCachedOwners}",
            $"RetainerMarketCacheWritable={RetainerInventory.MarketCacheWritable}",
            $"RetainerMarketCacheWritePending={RetainerInventory.MarketCacheWritePending}",
            $"RetainerMarketCacheWriteFailed={RetainerInventory.MarketCacheWriteFailed}",
            $"RetainerMarketCacheLoadFailure={RetainerInventory.MarketCacheLoadFailure?.Code.ToString() ?? "none"}",
            $"RetainerMarketCacheRecovered={RetainerInventory.MarketCacheRecoveredOnLoad}",
            $"RetainerEquipmentReadStatus={Game.RetainerEquipmentStatus}",
            $"RetainerEquipmentStage={RetainerInventory.EquipmentStage}",
            $"RetainerEquipmentOwners={RetainerInventory.EquipmentCachedOwners}",
            $"RetainerEquipmentCacheWritable={RetainerInventory.EquipmentCacheWritable}",
            $"RetainerEquipmentCacheWritePending={RetainerInventory.EquipmentCacheWritePending}",
            $"RetainerEquipmentCacheWriteFailed={RetainerInventory.EquipmentCacheWriteFailed}",
            $"RetainerEquipmentCacheLoadFailure={RetainerInventory.EquipmentCacheLoadFailure?.Code.ToString() ?? "none"}",
            $"RetainerEquipmentCacheRecovered={RetainerInventory.EquipmentCacheRecoveredOnLoad}",
            $"SaddlebagCacheWritable={SaddlebagInventory.CacheWritable}",
            $"SaddlebagNormalState={SaddlebagInventory.State(SaddlebagGroup.Normal)}",
            $"SaddlebagNormalReadReason={Game.SaddlebagReadReason(SaddlebagGroup.Normal)}",
            $"SaddlebagPremiumState={SaddlebagInventory.State(SaddlebagGroup.Premium)}",
            $"SaddlebagPremiumReadReason={Game.SaddlebagReadReason(SaddlebagGroup.Premium)}"
        };
        lines.AddRange(Integrations.Statuses.Select(x => $"{x.Name} {x.Version ?? "unknown"} {x.State} {x.ReadOnlyStatus ?? "unknown"} {x.Detail} checked={Integrations.CheckedAt:O}"));
        return string.Join(Environment.NewLine, lines);
    }
    public void RefreshIntegrations()
    {
        integrationRequested = true;
        Trace.Event("ipc.request");
    }
    private void PublishDiagnostics()
    {
        PublishDeveloperMcpData();
        var sample = Game.FindItem(2);
        developerApi?.PublishSnapshot(JsonSerializer.Serialize(new
        {
            traceSession = Trace.SessionId,
            traceSequence = Trace.Sequence,
            compatible = Game.IsCompatible,
            nativeCompatible = Game.IsNativeCompatible,
            inventoryCompatible = Game.IsInventoryCompatible,
            nativeTooltipCompatible = Game.IsNativeTooltipCompatible,
            retainerInteractionCompatible = Game.CanInteractWithRetainers,
            retainerWithdrawalCompatible = Game.CanWithdrawFromRetainers,
            inventoryOrderCompatible = Game.IsInventoryOrderCompatible,
            retainerCompatible = Game.IsRetainerCompatible,
            saddlebagCompatible = Game.IsSaddlebagCompatible,
            craftingNotebookCompatible = Game.IsNativeNotebookCompatible(NotebookKind.Crafting),
            gatheringNotebookCompatible = Game.IsNativeNotebookCompatible(NotebookKind.Gathering),
            achievementListRequestCompatible = Game.IsNativeAchievementListRequestCompatible,
            achievementProgressCompatible = Game.IsNativeAchievementProgressCompatible,
            recipeProgressCompatible = Game.IsNativeRecipeProgressCompatible,
            gatheringProgressCompatible = Game.IsNativeGatheringProgressCompatible,
            achievementCompletionReady = AchievementCompletionReady,
            achievementCompletionWait = achievementCompletionWaitReason,
            inventory = new
            {
                quality = Game.Snapshot.Quality.ToString(),
                Game.Snapshot.IsComplete,
                Game.Snapshot.CapturedAt,
                rows = Game.Locations.Select(x => x.Item).Distinct().Count(),
                cacheWritable = CharacterInventory.CacheWritable,
                initialReadPending = inventoryRefresh.InitialReadPending,
                refreshPending = InventoryPending,
                refreshRequested,
                refreshDeferred = InventoryRefreshDeferred,
                refreshActivity = InventoryRefreshActivity.ToString(),
                refreshResumeAfter = InventoryRefreshResumeAfter,
                runtimeReady = Game.IsRuntimeReady,
                runtimeReadiness = RuntimeReadinessReason,
                readError = Game.LastError
            },
            retainers = new
            {
                state = RetainerInventory.State.ToString(),
                owners = RetainerInventory.CachedOwners,
                rosterOwners = RetainerInventory.Owners.Count,
                rosterWritable = RetainerInventory.RosterCacheWritable,
                containers = RetainerInventory.Containers.Count,
                RetainerInventory.CapturedAt,
                writable = RetainerInventory.CacheWritable,
                observeStatus = Game.RetainerObserveStatus,
                readStatus = Game.RetainerReadStatus,
                finderStatus = Game.RetainerFinderStatus,
                positionStage = RetainerInventory.PositionStage,
                finderStage = RetainerInventory.FinderStage,
                market = new
                {
                    readStatus = Game.RetainerMarketStatus,
                    stage = RetainerInventory.MarketStage,
                    owners = RetainerInventory.MarketCachedOwners,
                    writable = RetainerInventory.MarketCacheWritable,
                    writePending = RetainerInventory.MarketCacheWritePending,
                    writeFailed = RetainerInventory.MarketCacheWriteFailed,
                    loadFailure = RetainerInventory.MarketCacheLoadFailure?.Code.ToString(),
                    recoveredOnLoad = RetainerInventory.MarketCacheRecoveredOnLoad
                },
                equipment = new
                {
                    readStatus = Game.RetainerEquipmentStatus,
                    stage = RetainerInventory.EquipmentStage,
                    owners = RetainerInventory.EquipmentCachedOwners,
                    writable = RetainerInventory.EquipmentCacheWritable,
                    writePending = RetainerInventory.EquipmentCacheWritePending,
                    writeFailed = RetainerInventory.EquipmentCacheWriteFailed,
                    loadFailure = RetainerInventory.EquipmentCacheLoadFailure?.Code.ToString(),
                    recoveredOnLoad = RetainerInventory.EquipmentCacheRecoveredOnLoad
                }
            },
            saddlebags = Enum.GetValues<SaddlebagGroup>().Select(group => new
            {
                group = group.ToString(),
                state = SaddlebagInventory.State(group).ToString(),
                readReason = Game.SaddlebagReadReason(group),
                capturedAt = SaddlebagInventory.CapturedAt(group)
            }),
            sampleItem = sample is null ? null : new
            {
                sample.Id,
                sample.Name,
                nqCount = Game.Snapshot.GetCount(new(2)).Quantity
            },
            personal = new
            {
                writable = CanSave,
                policies = Personal.Items.Count,
                recovered = Recovered
            },
            goals = new
            {
                catalogRows = Game.Recipes.Count,
                selected = SelectedRecipes.Count,
                planRows = Plan?.Requirements.Count,
                loading = IsLoadingCatalog
            },
            integrations = Integrations.Statuses.Select(x => new { x.Name, x.Version, state = x.State.ToString(), x.ReadOnlyStatus, x.Detail, Integrations.CheckedAt }),
            errorCode = DiagnosticCode,
            updatesPaused
        }));
    }

    private void Fail(string operation, Exception exception)
    {
        var code = exception.GetType().Name;
        Trace.Fault(operation, exception);
        DiagnosticCode = code;
        NoticeKey = "common.failed";
    }
    public void Dispose()
    {
        Cleanup("notebook.release", ReleaseNotebooks);
        if (disposed)
            return;
        Cleanup("ui.tables.save", () => LocalTableStates.Flush());
        Cleanup("items.view.save", FlushItemViewState);
        ReleaseItemViewState();
        Cleanup("views.notebooks.save", FlushNotebookViewState);
        Cleanup("views.notebooks.release", ReleaseNotebookViewState);
        Cleanup("views.optimizationTags.save", FlushOptimizationTags);
        Cleanup("views.optimizationTags.release", ReleaseOptimizationTags);
        Cleanup("inventory.withdrawalList.release", ReleaseRetainerWithdrawalList);
        disposed = true;
        Cleanup("inventory.retainer.run.cancel", () => StopRetainerAutomation(reset: true));
        Game.IsRuntimeReady = false;
        Game.ResetCabinet();
        Cleanup("items.details.release", Game.ReleaseItemDetails);
        ClearNativeItemTooltipSnapshot();
        Interlocked.Exchange(ref requestedItemLink, null);
        // 每个清理步骤独立，单一组件失败不能阻止其余订阅/网络资源释放。
        Cleanup("framework.unsubscribe", () => framework.Update -= OnUpdate);
        Cleanup("inventory.unsubscribe", () => inventory.InventoryChangedRaw -= OnInventoryChanged);
        Cleanup("inventory.retainer.dispose", RetainerInventory.Dispose);
        Cleanup("inventory.saddlebag.dispose", SaddlebagInventory.Dispose);
        Cleanup("inventory.cache.dispose", CharacterInventory.Dispose);
        Cleanup("localization.unsubscribe", () =>
{
    Text.LocaleChanged -= OnLocaleChanged;
    Text.MissingKey -= OnMissingKey;
});
        Cleanup("developerApi.dispose", () => developerApi?.Dispose());
        Cleanup("items.knowledge.dispose", DisposeKnowledge);
        Cleanup("items.names.stop", StopItemNames);
        Cleanup("items.browse.dispose", DisposeItemBrowser);
        Cleanup("items.quick.dispose", DisposeQuickSearchState);
        Cleanup("items.owned.dispose", DisposeOwnedSearchState);
        Cleanup("items.nativeTooltip.index.dispose", ReleaseNativeTooltipIngredientPatchIndex);
        Cleanup("goals.browse.dispose", DisposeRecipeBrowser);
        Cleanup("staticIndex.release", ResetRelatedRecipes);
        Cleanup("achievements.dispose", DisposeAchievements);
        Cleanup("achievements.cache.dispose", achievementCounterWriter.Dispose);
        Cleanup("achievements.progressHook.dispose", Game.StopAchievementProgressHook);
        Cleanup("inventory.export.dispose", DisposeInventoryExport);
        Cleanup("background.stop", () => Trace.Event("background.stopped", $"drained={background.Stop(TimeSpan.FromMilliseconds(250))}"));
        Trace.Event("workspace.disposed", $"catalogPending={catalogTask is { IsCompleted: false }}");
    }
    private void Cleanup(string operation, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Trace.Fault(operation, ex);
        }
    }
}
