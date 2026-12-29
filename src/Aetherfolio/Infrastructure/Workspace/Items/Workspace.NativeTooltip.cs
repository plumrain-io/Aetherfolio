using Aetherfolio.Core;
using Aetherfolio.Game;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private int nativeTooltipBuildFailureReported;
    private NativeItemTooltipSnapshotSource? nativeItemTooltipSource;
    private NativeItemTooltipSnapshotSource? nativeTooltipContentSource;
    private ItemTooltipContentSnapshot? nativeTooltipContent;
    private ItemTooltipHoldingsIndex? nativeTooltipHoldings;
    private InventorySnapshot? nativeTooltipInventory;
    private IReadOnlyList<StorageContainer>? nativeTooltipStorage;
    private IReadOnlyList<RetainerOwner>? nativeTooltipOwners;
    private IngredientPatchIndex? nativeTooltipPatchIndex;
    private string? nativeTooltipLocale;
    private bool nativeTooltipPrivacy;
    private bool nativeTooltipShowLocations;
    private int nativeTooltipLocationLimit;
    private bool nativeTooltipShowIngredientPatch;
    private bool nativeTooltipShowFirstCraft;

    /// <summary>
    /// Hook 只取已发布的输入，不进入 Workspace；源可独立附加受检的当前物品制作记录读取。
    /// </summary>
    internal NativeItemTooltipSnapshotSource? ReadNativeItemTooltipSource()
        => Volatile.Read(ref nativeItemTooltipSource);

    // UI预览只查询已有物品索引；悬停不触发库存全扫或缓存构建。
    internal IReadOnlyList<ItemTooltipHolding> ReadPreviewHoldings(uint itemId)
        => nativeTooltipHoldings?.Read(itemId, Game.Snapshot) ?? [];

    internal ItemTooltipContentSnapshot CaptureItemTooltipContent()
    {
        var inventory = Game.Snapshot;
        if (nativeTooltipContent is not null
            && ReferenceEquals(nativeTooltipInventory, inventory)
            && ReferenceEquals(nativeTooltipStorage, Storage)
            && ReferenceEquals(nativeTooltipOwners, RetainerInventory.Owners)
            && ReferenceEquals(nativeTooltipPatchIndex, TooltipIngredientPatchIndex)
            && string.Equals(nativeTooltipLocale, Text.Locale, StringComparison.OrdinalIgnoreCase)
            && nativeTooltipPrivacy == Privacy.MaskNames
            && nativeTooltipShowLocations == ShowItemLocationTooltip.Value
            && nativeTooltipLocationLimit == ItemLocationTooltipMaxResults.Value
            && nativeTooltipShowIngredientPatch == ShowIngredientPatchTooltip.Value
            && nativeTooltipShowFirstCraft == ShowFirstCraftTooltip.Value)
            return nativeTooltipContent;

        var holdings = nativeTooltipHoldings is not null
            && ReferenceEquals(nativeTooltipStorage, Storage)
            && ReferenceEquals(nativeTooltipOwners, RetainerInventory.Owners)
            ? nativeTooltipHoldings
            : new ItemTooltipHoldingsIndex(Storage, RetainerInventory.Owners.Select(x => x.Alias).ToArray());
        var owners = new Dictionary<(string Source, int Owner), string>
        {
            [("current", 0)] = Text.T("info.tooltipBackpack"),
            [("equipped", 0)] = Text.T("storage.source.equipped"),
            [("armory", 0)] = Text.T("storage.source.armory"),
            [("saddlebag", 0)] = Text.T("storage.source.saddlebags")
        };
        foreach (var owner in RetainerInventory.Owners)
            owners[("retainer", owner.Alias)] = Privacy.Retainer(owner.Name,
                Text.T("storage.retainerName", new
                {
                    number = owner.Alias
                }));
        foreach (var owner in Storage.Where(x => x.Source == "retainer" && x.Owner > 0).Select(x => x.Owner).Distinct())
            owners.TryAdd(("retainer", owner), Text.T("storage.retainerName", new
            {
                number = owner
            }));
        var strings = new TextLocalizer(ItemTooltipContent.TextKeys.Select(key =>
            new KeyValuePair<string, string>(key, Text.Resources[key])));
        var content = new ItemTooltipContentSnapshot(inventory, holdings, TooltipIngredientPatchIndex,
            owners, strings, Text.Culture, ShowItemLocationTooltip.Value,
            ItemLocationTooltipMaxResults.Value, ShowIngredientPatchTooltip.Value);

        nativeTooltipInventory = inventory;
        nativeTooltipStorage = Storage;
        nativeTooltipOwners = RetainerInventory.Owners;
        nativeTooltipHoldings = holdings;
        nativeTooltipPatchIndex = TooltipIngredientPatchIndex;
        nativeTooltipLocale = Text.Locale;
        nativeTooltipPrivacy = Privacy.MaskNames;
        nativeTooltipShowLocations = ShowItemLocationTooltip.Value;
        nativeTooltipLocationLimit = ItemLocationTooltipMaxResults.Value;
        nativeTooltipShowIngredientPatch = ShowIngredientPatchTooltip.Value;
        nativeTooltipShowFirstCraft = ShowFirstCraftTooltip.Value;
        nativeTooltipContent = content;
        Func<ItemKey, string?>? readFirstCraft = null;
        if (ShowFirstCraftTooltip.Value)
        {
            // 只捕获受检游戏读取器与冻结文案，不让原生回调进入Workspace/库存投影。
            var game = Game;
            readFirstCraft = key => ItemFirstCraftTooltip.Format(game.ReadItemFirstCraft(key.ItemId), strings);
        }
        nativeTooltipContentSource = new(content.Build, readFirstCraft);
        return content;
    }

    /// <summary>
    /// 在 Framework 更新线程发布当前库存的公共提示输入，不依赖悬停时机。
    /// 这里可以访问 Workspace；原生回调不能访问。
    /// </summary>
    private void UpdateNativeItemTooltipSnapshot()
    {
        if (disposed || updatesPaused)
        {
            ClearNativeItemTooltipSnapshot();
            return;
        }

        // 制作/采集只会延迟库存采样，不应让已有的原生 Tooltip 扩展随每个动作帧闪烁。
        // 若会话或运行时确实不可读，保留托管快照也不会误加到其他物品：
        // 原生 Hook 仍会逐次核对当前 Hover 的 ItemId + HQ。
        var activity = ReadNotebookActivity();
        var productionActivity = activity & (NotebookActivity.Crafting | NotebookActivity.Gathering);
        var transitioning = (activity & NotebookActivity.Transition) != 0
            || runtimeReadiness.Reason is "zone.transition" or "zone.settling";
        if (!session.CanRead || !Game.IsRuntimeReady)
        {
            if (productionActivity == NotebookActivity.None || transitioning)
                ClearNativeItemTooltipSnapshot();
            return;
        }

        try
        {
            // AF 内部物品悬停也需要持有索引；关闭原生扩展只撤销 Hook 可见的入口。
            CaptureItemTooltipContent();
            var publish = Game.IsNativeTooltipCompatible && (ShowItemLocationTooltip.Value
                || ShowIngredientPatchTooltip.Value || ShowFirstCraftTooltip.Value);
            Volatile.Write(ref nativeItemTooltipSource, publish ? nativeTooltipContentSource : null);
        }
        catch (Exception ex)
        {
            ClearNativeItemTooltipSnapshot();
            if (Interlocked.Exchange(ref nativeTooltipBuildFailureReported, 1) == 0)
                Trace.Fault("items.nativeTooltip.snapshot", ex);
        }
    }

    internal void ClearNativeItemTooltipSnapshot()
    {
        Volatile.Write(ref nativeItemTooltipSource, null);
        nativeTooltipContentSource = null;
        nativeTooltipContent = null;
        nativeTooltipHoldings = null;
        nativeTooltipInventory = null;
        nativeTooltipStorage = null;
        nativeTooltipOwners = null;
        nativeTooltipPatchIndex = null;
        nativeTooltipLocale = null;
    }

}
