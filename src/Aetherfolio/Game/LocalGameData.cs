using System.Collections.Frozen;
using System.Reflection;
using System.Security.Cryptography;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Game.Inventory;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;

using FFXIVClientStructs.FFXIV.Component.GUI;

using Lumina.Excel.Sheets;

using CoreRecipe = Aetherfolio.Core.Recipe;
using GameRecipe = Lumina.Excel.Sheets.Recipe;

namespace Aetherfolio.Game;

public sealed record InventoryLocation(ItemKey Item, long Quantity, GameInventoryType Container, uint Slot);
public enum RecipeProgressChunkStatus
{
    Unavailable, InProgress, Complete
}
public sealed record RecipeFact(uint Id, ItemFact Output, uint CraftType, string CraftName, int Level, uint? ItemLevel,
    CoreRecipe Definition, RecipeKind Kind, bool IsFirstCraftCandidate, RecipeCompletion Completion)
{
    public RecipeNotebookCategory NotebookCategory
    {
        get; init;
    }
    public RecipeSpecialSection? SpecialSection
    {
        get; init;
    }
    public string NotebookName
    {
        get; init;
    } = "";
    public IReadOnlyList<string> IngredientNames { get; init; } = [];
    public ItemTypeFacts? OutputType
    {
        get; init;
    }
}

/// <summary>所有游戏运行时读取限制在 Framework 线程；只保存托管快照。</summary>
public sealed partial class LocalGameData(IDataManager data, IPlayerState player, IClientState client, IUnlockState unlocks, IFramework framework, DiagnosticTrace trace, IGameGui gameGui, IGameInteropProvider interop)
{
    public bool ItemNamesAreChinese => data.Language == Dalamud.Game.ClientLanguage.ChineseSimplified;
    private readonly BoundedCache<uint, ItemFact> itemCache = new(512);
    private RecipeFact[] recipeCatalog = [];
    private readonly Dictionary<uint, int> recipeIndexes = [];
    private RecipeCompletion[]? recipeProgressBuffer;
    private int recipeProgressCursor;
    private ulong recipeProgressOwner;
    private readonly bool nativeInventoryLayoutCompatible = NativeInventoryCompatibility.IsSupported(
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryManager),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryContainer),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryItem),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryType),
        typeof(GameInventoryType));
    private readonly bool nativeEquippedCompatible = NativeInventoryCompatibility.SupportsEquipped(
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryType));
    private InventoryContainerReadStatus? equippedStatus;
    private readonly bool nativeArmoryCompatible = NativeInventoryCompatibility.SupportsArmory(
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryType));
    private int armoryPages = -1;
    private int armoryMappedPages = -1;
    private readonly bool nativeArmoryOrderCompatible = NativeItemOrderCompatibility.SupportsArmory(
        typeof(FFXIVClientStructs.FFXIV.Client.UI.UIModule),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModule),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModuleSorter),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModuleSorterItemEntry),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryType));
    private readonly bool nativeInventoryOrderCompatible = NativeItemOrderCompatibility.SupportsBackpack(
        typeof(FFXIVClientStructs.FFXIV.Client.UI.UIModule),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModule),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModuleSorter),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModuleSorterItemEntry),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryType));
    private readonly bool nativeRetainerCompatible = NativeRetainerCompatibility.IsSupported(
        typeof(FFXIVClientStructs.FFXIV.Client.Game.RetainerManager),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.UIModule),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemFinderModule),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemFinderRetainerInventory),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModule),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModuleSorter),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModuleSorterItemEntry),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryManager),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryContainer),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryItem),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryType),
        typeof(GameInventoryType));
    private readonly bool nativeSaddlebagCompatible = NativeSaddlebagCompatibility.IsSupported(
        typeof(FFXIVClientStructs.FFXIV.Client.UI.UIModule),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModule),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModuleSorter),
        typeof(FFXIVClientStructs.FFXIV.Client.UI.Misc.ItemOrderModuleSorterItemEntry),
        typeof(AtkUnitBase),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryManager),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryContainer),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryItem),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.InventoryType),
        typeof(GameInventoryType));
    private readonly bool nativeTooltipLayoutCompatible = NativeItemTooltipCompatibility.IsSupported(
        typeof(AtkArrayData), typeof(NumberArrayData), typeof(StringArrayData));
    private readonly bool nativeAchievementListRequestCompatible = NativeAchievementCompatibility.SupportsListRequest(
        typeof(FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState));
    private readonly bool nativeAchievementProgressCompatible = NativeAchievementCompatibility.SupportsProgressRequest(
        typeof(FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement),
        typeof(FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState));
    private readonly bool nativeRecipeProgressCompatible = NativeNotebookProgressCompatibility.SupportsRecipes(
        typeof(FFXIVClientStructs.FFXIV.Client.Game.QuestManager));
    private readonly bool nativeGatheringProgressCompatible = NativeNotebookProgressCompatibility.SupportsGathering(
        typeof(FFXIVClientStructs.FFXIV.Client.Game.QuestManager));
    private short[]? crafterLevels;
    private IReadOnlyDictionary<uint, string> classJobNames = new Dictionary<uint, string>();
    private const int RecipeProgressBatchSize = 128;
    private const int SupportedDalamudApiLevel = 15;
    public bool IsCompatible
    {
        get;
    } = HasApiLevel(typeof(IDataManager).Assembly, SupportedDalamudApiLevel);
    // 仅供诊断汇总；各功能继续使用自己的结构与函数契约门禁。
    public bool IsNativeCompatible => IsInventoryCompatible
        && IsInventoryOrderCompatible
        && IsRetainerCompatible
        && IsSaddlebagCompatible
        && IsNativeTooltipCompatible
        && IsNativeAchievementListRequestCompatible
        && IsNativeAchievementProgressCompatible
        && IsNativeRecipeProgressCompatible
        && IsNativeGatheringProgressCompatible
        && IsNativeNotebookCompatible(NotebookKind.Crafting)
        && IsNativeNotebookCompatible(NotebookKind.Gathering)
        && CanInteractWithRetainers
        && CanWithdrawFromRetainers;
    public bool IsInventoryCompatible => IsCompatible && nativeInventoryLayoutCompatible;
    public bool IsInventoryOrderCompatible => IsInventoryCompatible && nativeInventoryOrderCompatible;
    public bool IsRetainerCompatible => IsCompatible && nativeRetainerCompatible;
    public bool IsSaddlebagCompatible => IsCompatible && nativeSaddlebagCompatible;
    public bool IsNativeTooltipCompatible => IsCompatible && nativeTooltipLayoutCompatible;
    public bool IsNativeAchievementListRequestCompatible => IsCompatible && nativeAchievementListRequestCompatible;
    public bool IsNativeAchievementProgressCompatible => IsCompatible && nativeAchievementProgressCompatible;
    public bool IsNativeRecipeProgressCompatible => IsCompatible && nativeRecipeProgressCompatible;
    public bool IsNativeGatheringProgressCompatible => IsCompatible && nativeGatheringProgressCompatible;
    private static bool HasApiLevel(Assembly assembly, int expected)
    {
        try
        {
            return assembly.GetName().Version?.Major == expected;
        }
        catch
        {
            return false;
        }
    }
    public InventorySnapshot Snapshot { get; private set; } = new("current.bags", "current", DataQuality.Unknown);
    public IReadOnlyList<InventoryLocation> Locations { get; private set; } = [];
    public IReadOnlyList<StorageContainer> Containers { get; private set; } = [];
    // 成功采样时刻独立于材料计数的内容版本和持久化快照的限频。
    public DateTimeOffset? InventoryReadAt
    {
        get; private set;
    }
    public CharacterInventorySample? InventorySample
    {
        get; private set;
    }
    public bool HasDisplayOrder
    {
        get; private set;
    }
    public string? DisplayOrderIssue
    {
        get; private set;
    }
    public IReadOnlyList<RecipeFact> Recipes { get; private set; } = Array.AsReadOnly(Array.Empty<RecipeFact>());
    public int RecipeCatalogRevision
    {
        get; private set;
    }
    public int RecipeProgressReadCount => recipeProgressCursor;
    public string? LastError
    {
        get; private set;
    }
    public string CharacterName { get; private set; } = "";
    public int Level
    {
        get; private set;
    }
    public string JobName { get; private set; } = "";
    public uint ClassJobId
    {
        get; private set;
    }
    public ulong OwnerToken
    {
        get; private set;
    }
    public bool IsLoggedIn => client.IsLoggedIn && player.IsLoaded && player.ContentId != 0;
    public bool IsRuntimeReady
    {
        get; internal set;
    }
    public string? FindClassJob(uint id)
    {
        if (classJobNames.TryGetValue(id, out var name))
            return name;
        if (data.GetExcelSheet<ClassJob>().TryGetRow(id, out var job) && job.RowId != 0)
            return classJobNames.GetValueOrDefault(id) ?? job.Name.ToString();
        return null;
    }

    public ItemFact? FindItem(uint id) => itemCache.GetOrAdd(id, key =>
    {
        var sheet = data.GetExcelSheet<Item>();
        if (!sheet.TryGetRow(key, out var item) || item.RowId == 0 || item.Name.IsEmpty)
            return null;
        return ToItemFact(item);
    });
    public void ReleaseItemDetails() => itemCache.Clear();

    /// <summary>后台检索临时读取静态说明，不经详情缓存构建完整物品对象。</summary>
    public string? ReadItemDescription(uint id)
        => data.GetExcelSheet<Item>().TryGetRow(id, out var item) && item.RowId != 0 && !item.Description.IsEmpty
            ? item.Description.ToString() : null;

    private sealed record CabinetIndex(IReadOnlyDictionary<uint, CabinetEntry> Items, FrozenSet<uint> Rows, uint[] Order);
    private CabinetIndex? cabinetIndex;
    public CabinetEntry? CabinetFor(uint itemId) => Volatile.Read(ref cabinetIndex)?.Items.GetValueOrDefault(itemId, CabinetEntry.NotApplicable);

    private CabinetIndex? ReadCabinet(CancellationToken token)
    {
        try
        {
            var result = new Dictionary<uint, CabinetEntry>();
            var sheet = data.GetExcelSheet<Lumina.Excel.Sheets.Cabinet>();
            if (sheet.Count != 5048)
                throw new InvalidDataException("Unverified cabinet size.");
            using var mapping = new MemoryStream(sheet.Count * 12);
            using var writer = new BinaryWriter(mapping);
            foreach (var row in sheet)
            {
                token.ThrowIfCancellationRequested();
                writer.Write(row.RowId);
                writer.Write(row.Item.RowId);
                writer.Write(row.Category.RowId);
                if (row.Item.RowId == 0)
                    continue;
                var category = row.Category.Value.Category.Value.Text.ToString();
                if (string.IsNullOrWhiteSpace(category) || row.Item.ValueNullable == null
                    || !result.TryAdd(row.Item.RowId, new(row.RowId, category)))
                    throw new InvalidDataException("Invalid cabinet association.");
            }
            // 已确认的当前表覆盖范围；版本变化先撤销否定结论，重新审计后再放开。
            if (result.Count != 3847 || Convert.ToHexString(SHA256.HashData(mapping.GetBuffer().AsSpan(0, (int)mapping.Length)))
                != "3DEE409FE54008FB447ABB6E8CA97825FB473F38737964762E57B1169A0D83A2")
                throw new InvalidDataException("Unverified cabinet coverage.");
            var rows = result.Values.Select(e => e.RowId!.Value).Order().ToArray();
            return new(result, rows.ToFrozenSet(), rows);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            trace.Fault("inventory.cabinet.index", ex);
            return null;
        }
    }

    public IReadOnlyList<CatalogItem> ReadItemCatalog(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        classJobNames = data.GetExcelSheet<ClassJob>().Where(x => x.RowId != 0)
            .ToDictionary(x => x.RowId, x => x.Name.ToString());
        // 静态中文目录在后台读取一次；不读取原生库存、角色或完成状态。
        var result = new List<CatalogItem>();
        var cabinet = ReadCabinet(cancellationToken);
        var crafts = data.GetExcelSheet<GameRecipe>().Where(x =>
{
    cancellationToken.ThrowIfCancellationRequested();
    return x.ItemResult.RowId != 0 && x.AmountResult > 0 && x.CraftType.RowId < 8;
})
            .GroupBy(x => x.ItemResult.RowId).ToDictionary(x => x.Key, x => string.Join(',', x.Select(y => CraftAbbreviations[y.CraftType.RowId]).Distinct()));
        var jobProperties = typeof(ClassJobCategory).GetProperties().Where(x => x.PropertyType == typeof(bool) && !x.Name.StartsWith("Unknown", StringComparison.Ordinal)).ToArray();
        var jobs = data.GetExcelSheet<ClassJobCategory>().ToDictionary(x => x.RowId,
            x => string.Join(',', jobProperties.Where(p => (bool)p.GetValue(x)!).Select(p => p.Name)));
        foreach (var item in data.GetExcelSheet<Item>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.RowId == 0 || item.Name.IsEmpty)
                continue;
            // 检索只持有名称/分类/标量；不要为全目录烘焙描述和装备属性并灌满详情缓存。
            var category = NativeCategory(item);
            result.Add(new(item.RowId, item.Name.ToString(), category.Name, item.CanBeHq, item.Icon,
                SearchFacts(item, crafts.GetValueOrDefault(item.RowId) ?? "") with
                {
                    Jobs = jobs.GetValueOrDefault(item.ClassJobCategory.RowId) ?? ""
                }, NativeCategory(item), checked((int)item.StackSize), item.PriceMid, item.PriceLow)
            {
                Cabinet = cabinet?.Items.GetValueOrDefault(item.RowId, CabinetEntry.NotApplicable)
            });
        }
        cancellationToken.ThrowIfCancellationRequested();
        Volatile.Write(ref cabinetIndex, cabinet);
        return result.AsReadOnly();
    }

    public EquipmentEvidence? EquipmentMarks
    {
        get; private set;
    }

    public unsafe void RefreshInventory()
    {
        if (!framework.IsInFrameworkUpdateThread)
        {
            InvalidateInventory("inventory.wrongThread");
            return;
        }
        if (!IsInventoryCompatible || !IsLoggedIn)
        {
            InvalidateInventory(!IsInventoryCompatible
                ? IsCompatible ? "runtime.inventoryIncompatible" : "runtime.nativeIncompatible"
                : "session.unavailable");
            return;
        }
        if (!IsRuntimeReady)
        {
            InvalidateInventory("inventory.transition");
            return;
        }
        try
        {
            CharacterName = player.CharacterName;
            Level = player.Level;
            var job = player.ClassJob;
            ClassJobId = job.RowId;
            JobName = job.Value.Name.ToString();
            OwnerToken = player.ContentId;
            if (FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.StaticAddressPointers.pInstance == null
                || FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.MemberFunctionPointers.GetInventoryContainer == null)
            {
                InvalidateInventory("inventory.signatureUnavailable");
                return;
            }
            var manager = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager.Instance();
            if (manager == null)
            {
                InvalidateInventory("inventory.managerUnavailable");
                return;
            }
            // 以穿戴槽为换装校验点。前后两次各自受检，不跨帧保留原生地址。
            var instances = new List<ObservedEquipment>();
            var equipment = ReadEquipped(manager, out var equipmentStatus);
            var counts = new Dictionary<ItemKey, long>();
            var slots = new List<InventoryLocation>();
            var storage = new List<StorageContainer>();
            var containers = new[] { GameInventoryType.Inventory1, GameInventoryType.Inventory2, GameInventoryType.Inventory3, GameInventoryType.Inventory4, GameInventoryType.Crystals };
            foreach (var container in containers)
            {
                var native = manager->GetInventoryContainer((FFXIVClientStructs.FFXIV.Client.Game.InventoryType)container);
                var expected = container == GameInventoryType.Crystals ? 18 : 35;
                // 公共包装属性会调用 InventoryItem 虚函数；切区半初始化数据可能没有有效虚表。
                // 在已审计布局上受检复制容器/记录，只取字段；拒绝半初始化、符号链接和变化中的数据。
                if (!InventoryContainerReader.TryRead((nint)native, (uint)container, expected, out var cells, out _, instances: instances))
                {
                    InvalidateInventory("inventory.containerUnavailable");
                    return;
                }
                foreach (var cell in cells)
                {
                    if (cell.Item is not { } key || cell.Excluded)
                        continue;
                    counts[key] = checked(counts.GetValueOrDefault(key) + cell.Quantity);
                    slots.Add(new(key, cell.Quantity, container, (uint)cell.Index));
                }
                storage.Add(new("current", 0, (uint)container, expected, DataQuality.Fresh, true, SlotPositionKind.Storage, cells));
            }
            var mapped = false;
            var rawStorage = storage.ToArray();
            InventorySlotAddress[]? sampledOrder = null;
            string? orderIssue = IsInventoryOrderCompatible ? "order.notReady" : "order.contractUnavailable";
            try
            {
                if (IsInventoryOrderCompatible && InventoryOrderReader.TryRead(gameGui.GetUIModule().Address, out var order))
                {
                    storage = InventoryDisplayOrder.Map(storage.Take(4).ToArray(), order).Concat(storage.Skip(4)
                        .Select(x => new StorageContainer(x.Source, x.Owner, x.Container, x.Capacity, x.Quality, x.IsComplete, SlotPositionKind.Display, x.Slots))).ToList();
                    mapped = true;
                    orderIssue = null;
                    sampledOrder = order;
                }
            }
            catch (Exception ex)
            {
                // 排序映射失败只降级位置展示，不能清掉已经完整读出的数量；同类失败仅在状态变化时记录。
                orderIssue = ex.GetType().Name;
                if (orderIssue != DisplayOrderIssue)
                    trace.Fault("inventory.displayOrder", ex);
            }
            var capturedAt = DateTimeOffset.UtcNow;
            // 只加入检索/持有投影；主包持久化、提取对账与材料可用量继续使用上面的五个容器。
            if (nativeArmoryCompatible)
            {
                var start = storage.Count;
                foreach (var id in ArmoryInventory.Containers)
                {
                    var capacity = ArmoryInventory.Capacity(id);
                    var address = manager->GetInventoryContainer((FFXIVClientStructs.FFXIV.Client.Game.InventoryType)id);
                    if (!InventoryContainerReader.TryRead((nint)address, id, capacity, out var cells, out _, instances: instances))
                        continue; // 未加载页既不能证明数量为零，也不能连带丢掉其他页。
                    storage.Add(new("armory", 0, id, capacity, DataQuality.Fresh, true, SlotPositionKind.Storage, cells));
                }
                var pages = storage.Count - start;
                var mappedPages = 0;
                if (nativeArmoryOrderCompatible && pages > 0)
                {
                    try
                    {
                        var orders = InventoryOrderReader.ReadArmory(gameGui.GetUIModule().Address,
                            storage.Skip(start).Select(page => page.Container));
                        for (var i = start; i < storage.Count; i++)
                        {
                            var page = storage[i];
                            storage[i] = ArmoryInventory.Present(page, orders.GetValueOrDefault(page.Container));
                            if (storage[i].PositionKind == SlotPositionKind.Display)
                                mappedPages++;
                        }
                    }
                    catch (Exception ex)
                    {
                        // 排序为可选投影，失败也保留已验证的部位、数量和原始格位。
                        if (armoryMappedPages != mappedPages)
                            trace.Fault("inventory.armoryOrder", ex);
                    }
                }
                if (pages != armoryPages || mappedPages != armoryMappedPages)
                {
                    armoryPages = pages;
                    armoryMappedPages = mappedPages;
                    trace.Event("inventory.armory", $"pages={pages} mapped={mappedPages} compatible={nativeArmoryOrderCompatible}");
                }
            }
            var verified = equipment is null ? null : ReadEquipped(manager, out equipmentStatus, instances);
            if (!IsLoggedIn || OwnerToken == 0 || player.ContentId != OwnerToken)
            {
                Clear("session.unavailable");
                return;
            }
            var changedDuringRead = equipment is not null && verified is not null && !verified.SequenceEqual(equipment);
            if (changedDuringRead)
                equipmentStatus = InventoryContainerReadStatus.ContentsChanged;
            if (equippedStatus != equipmentStatus)
            {
                equippedStatus = equipmentStatus;
                trace.Event("inventory.equipped", $"status={equipmentStatus}");
            }
            if (changedDuringRead)
            {
                // 换装横跨本次采样：保留整批旧位置，等下一次刷新，不合并两个时刻的持有量。
                MarkInventoryPending();
                return;
            }
            if (mapped != HasDisplayOrder || orderIssue != DisplayOrderIssue)
                trace.Event("inventory.displayOrder", $"available={mapped} reason={orderIssue ?? "none"}");
            HasDisplayOrder = mapped;
            DisplayOrderIssue = orderIssue;
            if (verified is not null)
                storage.Insert(rawStorage.Length, new("equipped", 0, EquippedInventory.ContainerId, EquippedInventory.Capacity,
                    DataQuality.Fresh, true, SlotPositionKind.Display, verified));
            EquipmentMarks = new(instances, sampledOrder, capturedAt, ReadGearRegistrations());
            // 完整成功读取才更新可持久化原始快照；数量不变也至多每分钟推进真实采样时间。
            var sample = new CharacterInventorySample(capturedAt, rawStorage, sampledOrder);
            if (InventorySample is null || !InventorySample.SameContents(sample)
                || capturedAt - InventorySample.CapturedAt >= TimeSpan.FromMinutes(1))
                InventorySample = sample;
            InventoryReadAt = capturedAt;
            // 相同内容不反复使后台索引失效；只换位也会因映射后的槽位不同重建。
            if (Containers.Count == storage.Count && Containers.Zip(storage).All(x => x.First.Container == x.Second.Container && x.First.PositionKind == x.Second.PositionKind && x.First.Slots.SequenceEqual(x.Second.Slots))
                && Snapshot.Quality == DataQuality.Fresh)
            {
                LastError = null;
                return;
            }
            // 材料只依赖可信同品质计数；同量换格更新位置，不让旧材料试算无故过期。
            if (!Snapshot.HasSameFreshCounts(counts))
                Snapshot = new("current.bags+crystals", "current", DataQuality.Fresh, counts, true, capturedAt);
            Locations = slots;
            Containers = storage.AsReadOnly();
            LastError = null;
        }
        catch (Exception ex)
        {
            var repeated = LastError == ex.GetType().Name;
            InvalidateInventory(ex.GetType().Name);
            if (!repeated)
                trace.Fault("inventory.read", ex);
        }
    }

    private unsafe StorageSlot[]? ReadEquipped(FFXIVClientStructs.FFXIV.Client.Game.InventoryManager* manager,
        out InventoryContainerReadStatus status, List<ObservedEquipment>? instances = null)
    {
        status = InventoryContainerReadStatus.UnsupportedLayout;
        if (!nativeEquippedCompatible)
            return null;
        var address = manager->GetInventoryContainer(FFXIVClientStructs.FFXIV.Client.Game.InventoryType.EquippedItems);
        return InventoryContainerReader.TryRead((nint)address, EquippedInventory.ContainerId, EquippedInventory.Capacity,
            out var cells, out status, instances: instances) ? cells : null;
    }

    public void Clear(string reason = "manual")
    {
        EquipmentMarks = null;
        ResetCabinet();
        ResetSaddlebagReadContext();
        if (Snapshot.Quality != DataQuality.Unavailable || LastError != reason)
            trace.Event("inventory.unavailable", $"reason={reason}");
        // 相同不可用状态复用快照，避免每两秒重建索引并重复输出 snapshot.created。
        if (Snapshot.Quality != DataQuality.Unavailable)
            Snapshot = new("current.bags+crystals", "current", DataQuality.Unavailable);
        Locations = [];
        Containers = [];
        InventorySample = null;
        InventoryReadAt = null;
        armoryPages = armoryMappedPages = -1;
        equippedStatus = null;
        HasDisplayOrder = false;
        DisplayOrderIssue = null;
        ResetRecipeProgress();
        CharacterName = "";
        JobName = "";
        ClassJobId = 0;
        Level = 0;
        OwnerToken = 0;
        LastError = reason;
    }

    public void RestoreInventory(CharacterInventorySample sample)
    {
        EquipmentMarks = null;
        InventorySample = sample;
        InventoryReadAt = sample.CapturedAt;
        Snapshot = sample.HistoricalCounts();
        Containers = sample.Present();
        Locations = Array.AsReadOnly(sample.Containers.SelectMany(x => x.Locations)
            .Select(x => new InventoryLocation(x.Item, x.Quantity, (GameInventoryType)x.Container, (uint)x.Slot)).ToArray());
        HasDisplayOrder = sample.Order is not null;
        DisplayOrderIssue = HasDisplayOrder ? null : "order.notReady";
        LastError = null;
    }

    public void InvalidateInventory(string reason)
    {
        if (Snapshot.Quality is DataQuality.Fresh or DataQuality.Stale)
        {
            MarkInventoryPending();
            if (LastError != reason)
                trace.Event("inventory.stale", $"reason={reason}");
            LastError = reason;
        }
        else
            Clear(reason);
    }

    public void MarkInventoryPending()
    {
        EquipmentMarks = null;
        if (Snapshot.Quality != DataQuality.Fresh)
            return;
        var counts = Locations.GroupBy(x => x.Item).ToDictionary(x => x.Key, x => x.Sum(y => y.Quantity));
        Snapshot = new(Snapshot.SourceId, Snapshot.OwnerLabel, DataQuality.Stale, counts, Snapshot.IsComplete, InventoryReadAt);
        Containers = Array.AsReadOnly(Containers.Select(x => new StorageContainer(x.Source, x.Owner, x.Container, x.Capacity,
            DataQuality.Stale, x.IsComplete, x.PositionKind, x.Slots)).ToArray());
    }

    /// <summary>公共反向索引仅枚举静态ID，不分配材料树、名称、图标或完整配方事实。</summary>
    public IEnumerable<uint> ReadRecipeOutputIds(CancellationToken cancellationToken)
    {
        foreach (var recipe in data.GetExcelSheet<GameRecipe>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (recipe.RowId != 0 && recipe.CraftType.RowId < 8 && recipe.AmountResult > 0 && recipe.ItemResult.RowId != 0)
                yield return recipe.ItemResult.RowId;
        }
    }

    public IReadOnlyList<RecipeFact> ReadRecipeCatalog(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var outputs = new Dictionary<uint, RecipeOutputSummary>();
        var types = new Dictionary<(uint Category, bool Equippable), ItemTypeFacts>();
        var ingredientNames = new Dictionary<uint, string>();
        var secretRecipeBookNames = new Dictionary<uint, string>();
        // 二级分类是可选的静态信息，缺表时仍可浏览整个特殊配方分类。
        var special = new RecipeSpecialIndex();
        ExceptionBoundary.Run("recipes.notebook.divisions",
            () => special.ReadDivisions(data.GetExcelSheet<NotebookDivision>()), (key, ex) => trace.Fault(key, ex));
        ExceptionBoundary.Run("recipes.notebook.cosmic",
            () => special.ReadCosmicRecipes(data.GetExcelSheet<WKSMissionRecipe>()), (key, ex) => trace.Fault(key, ex));
        var items = data.GetExcelSheet<Item>();
        return data.GetExcelSheet<GameRecipe>()
            .Select(x =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return x;
            })
            .Where(x => x.RowId != 0 && x.CraftType.RowId < 8 && x.AmountResult > 0 && x.ItemResult.RowId != 0)
            .Select(x =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!outputs.TryGetValue(x.ItemResult.RowId, out var summary))
                {
                    // 配方目录长期只持产物身份；详情由可见交互按需FindItem，不能钉住整套装备/食药说明。
                    summary = RecipeOutputSummary.Read(data.Excel, x.ItemResult.RowId, types);
                    if (summary is null)
                        return null;
                    outputs.Add(x.ItemResult.RowId, summary);
                }
                var output = summary.Item;
                var kind = RecipeKindFor(x);
                var candidate = IsFirstCraftCandidate(x);
                var secretRecipeBookId = x.SecretRecipeBook.RowId;
                var notebook = RecipeNotebookCategoryReader.Read(
                    x.RecipeNotebookList.RowId, secretRecipeBookId, x.RecipeNotebookList.IsValid);
                var secretRecipeBookName = "";
                if (secretRecipeBookId != 0 && x.SecretRecipeBook.IsValid)
                {
                    if (secretRecipeBookNames.TryGetValue(secretRecipeBookId, out var cachedName))
                        secretRecipeBookName = cachedName;
                    else
                    {
                        secretRecipeBookName = x.SecretRecipeBook.Value.Name.ToString();
                        secretRecipeBookNames.Add(secretRecipeBookId, secretRecipeBookName);
                    }
                }
                var ingredients = Enumerable.Range(0, x.Ingredient.Count)
                    .Where(i => x.Ingredient[i].RowId != 0 && x.AmountIngredient[i] != 0)
                    .Select(i => new RecipeIngredient(new(x.Ingredient[i].RowId), x.AmountIngredient[i])).ToArray();
                return new RecipeFact(x.RowId, output, x.CraftType.RowId, x.CraftType.Value.Name.ToString(),
                    x.RecipeLevelTable.Value.ClassJobLevel,
                    summary.ItemLevel,
                    new CoreRecipe(x.RowId, new(x.ItemResult.RowId), x.AmountResult, ingredients),
                    kind, candidate, RecipeCompletion.Unknown)
                {
                    OutputType = summary.Type,
                    IngredientNames = Array.AsReadOnly(ingredients.Select(ingredient =>
                    {
                        var id = ingredient.Item.ItemId;
                        if (!ingredientNames.TryGetValue(id, out var name))
                        {
                            name = items.TryGetRow(id, out var item) ? item.Name.ToString() : "";
                            ingredientNames[id] = name;
                        }
                        return name;
                    }).Where(name => name.Length > 0).Distinct(StringComparer.Ordinal).ToArray()),
                    NotebookCategory = notebook,
                    SpecialSection = notebook == RecipeNotebookCategory.Special
                        ? special.Find(x.RowId, x.RecipeNotebookList.RowId, x.CraftType.RowId) : null,
                    NotebookName = secretRecipeBookName
                };
            })
            .Where(x => x is not null).Select(x => x!).OrderBy(x => x.Level).ThenBy(x => x.Output.Name, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id).ToArray();
    }

    public RecipeFact? FindRecipe(uint id) => recipeIndexes.TryGetValue(id, out var index) && (uint)index < (uint)Recipes.Count
        ? Recipes[index] : null;

    public void SetCatalog(IReadOnlyList<RecipeFact> catalog)
    {
        RecipeCatalogRevision++;
        recipeCatalog = catalog.ToArray();
        recipeIndexes.Clear();
        for (var i = 0; i < recipeCatalog.Length; i++)
            recipeIndexes[recipeCatalog[i].Id] = i;
        Recipes = Array.AsReadOnly(recipeCatalog);
        recipeProgressCursor = 0;
        crafterLevels = null;
        recipeProgressBuffer = null;
    }

    private static RecipeKind RecipeKindFor(GameRecipe recipe)
    {
        if (recipe.CollectableMetadataKey != 0)
            return RecipeKind.Collectable;
        if (recipe.SecretRecipeBook.RowId != 0)
            return RecipeKind.Master;
        if (recipe.IsExpert)
            return RecipeKind.Expert;
        if (recipe.IsSecondary)
            return RecipeKind.Secondary;
        if (recipe.Quest.RowId != 0)
            return RecipeKind.Quest;
        return IsFirstCraftCandidate(recipe) ? RecipeKind.Standard : RecipeKind.Other;
    }

    private static bool IsFirstCraftCandidate(GameRecipe recipe)
        => recipe.CraftType.RowId < 8 && recipe.Number > 0 && !recipe.IsSecondary && !recipe.IsExpert
            && recipe.ExpRewarded && recipe.SecretRecipeBook.RowId == 0 && recipe.RecipeNotebookList.RowId < 1000
            && recipe.Quest.RowId == 0 && recipe.CollectableMetadataKey == 0;

    public void InvalidateRecipeProgress() => ResetRecipeProgress();

    public unsafe RecipeProgressChunkStatus RefreshRecipeProgress()
    {
        if (!framework.IsInFrameworkUpdateThread)
        {
            ResetRecipeProgress();
            trace.Event("goals.unavailable", "goals.wrongThread");
            return RecipeProgressChunkStatus.Unavailable;
        }
        if (!IsNativeRecipeProgressCompatible || !IsLoggedIn || !IsRuntimeReady)
        {
            ResetRecipeProgress();
            trace.Event("goals.unavailable", !IsNativeRecipeProgressCompatible ? "runtime.nativeIncompatible" : "session.unavailable");
            return RecipeProgressChunkStatus.Unavailable;
        }
        var function = (nint)FFXIVClientStructs.FFXIV.Client.Game.QuestManager.MemberFunctionPointers.IsRecipeComplete;
        if (!NotebookAgentReader.Executable(function))
        {
            ResetRecipeProgress();
            LastError = "goals.signatureUnavailable";
            trace.Event("goals.unavailable", LastError);
            return RecipeProgressChunkStatus.Unavailable;
        }
        try
        {
            var owner = player.ContentId;
            if (recipeProgressOwner != 0 && recipeProgressOwner != owner)
                ResetRecipeProgress();
            recipeProgressOwner = owner;
            var sheet = data.GetExcelSheet<GameRecipe>();
            if (crafterLevels is null)
                crafterLevels = Enumerable.Range(8, 8).Select(id => player.GetClassJobLevel(data.GetExcelSheet<ClassJob>().GetRow((uint)id))).ToArray();
            recipeProgressBuffer ??= new RecipeCompletion[recipeCatalog.Length];
            var end = Math.Min(recipeCatalog.Length, recipeProgressCursor + RecipeProgressBatchSize);
            Func<uint, bool> readComplete = FFXIVClientStructs.FFXIV.Client.Game.QuestManager.IsRecipeComplete;
            Func<uint, bool?> readUnlocked = id => IsLoggedIn && IsRuntimeReady ? unlocks.IsRecipeUnlocked(sheet.GetRow(id)) : null;
            for (var i = recipeProgressCursor; i < end; i++)
            {
                var current = recipeCatalog[i];
                var facts = RecipeProgressReader.Facts(sheet.GetRow(current.Id));
                recipeProgressBuffer[i] = RecipeProgressReader.Read(facts,
                    facts.CraftType < crafterLevels.Length ? crafterLevels[facts.CraftType] : -1, readComplete, readUnlocked);
            }
            if (!IsLoggedIn || !IsRuntimeReady || player.ContentId != owner
                || (nint)FFXIVClientStructs.FFXIV.Client.Game.QuestManager.MemberFunctionPointers.IsRecipeComplete != function)
            {
                ResetRecipeProgress();
                return RecipeProgressChunkStatus.Unavailable;
            }
            recipeProgressCursor = end;
            if (recipeProgressCursor < recipeCatalog.Length)
                return RecipeProgressChunkStatus.InProgress;
            recipeCatalog = recipeCatalog.Select((recipe, index) => recipe with { Completion = recipeProgressBuffer[index] }).ToArray();
            Recipes = Array.AsReadOnly(recipeCatalog);
            recipeProgressCursor = 0;
            recipeProgressBuffer = null;
            recipeProgressOwner = 0;
            crafterLevels = null;
            LastError = null;
            return RecipeProgressChunkStatus.Complete;
        }
        catch (Exception ex)
        {
            ResetRecipeProgress();
            LastError = ex.GetType().Name;
            trace.Fault("goals.readback", ex);
            return RecipeProgressChunkStatus.Unavailable;
        }
    }

    private void ResetRecipeProgress()
    {
        recipeProgressCursor = 0;
        recipeProgressOwner = 0;
        crafterLevels = null;
        recipeProgressBuffer = null;
        if (Recipes.All(x => x.Completion == RecipeCompletion.Unknown))
            return;
        recipeCatalog = Recipes.Select(x => x with { Completion = RecipeCompletion.Unknown }).ToArray();
        Recipes = Array.AsReadOnly(recipeCatalog);
    }

}
