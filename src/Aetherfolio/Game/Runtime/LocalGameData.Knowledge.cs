using Aetherfolio.Core;

using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

public sealed partial class LocalGameData
{
    private static readonly string[] CraftAbbreviations = ["CRP", "BSM", "ARM", "GSM", "LTW", "WVR", "ALC", "CUL"];
    private bool consumableReadFaultReported;
    private bool equipmentJobsReadFaultReported;

    public IngredientPatchIndex ReadIngredientPatchIndex(CancellationToken cancellationToken)
    {
        var patches = ItemPatchCatalog.LoadEmbedded(cancellationToken);
        return new(ReadIngredientPatchEdges(patches, cancellationToken), patches);
    }

    private IEnumerable<(uint IngredientId, uint OutputId, decimal Patch)> ReadIngredientPatchEdges(
        ItemPatchCatalog patches, CancellationToken cancellationToken)
    {
        foreach (var recipe in data.GetExcelSheet<Lumina.Excel.Sheets.Recipe>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (recipe.RowId == 0 || recipe.ItemResult.RowId == 0 || recipe.AmountResult == 0)
                continue;
            var patch = patches.Read(recipe.ItemResult.RowId)?.Number ?? 0;
            for (var slot = 0; slot < recipe.Ingredient.Count; slot++)
            {
                var ingredientId = recipe.Ingredient[slot].RowId;
                if (ingredientId == 0 || recipe.AmountIngredient[slot] == 0)
                    continue;
                yield return (ingredientId, recipe.ItemResult.RowId, patch);
            }
        }
    }

    private ItemFact ToItemFact(Item item)
    {
        ItemConsumableDetails? consumable = null;
        var available = true;
        try
        {
            consumable = ConsumableEffectReader.Read(data.Excel, item);
            available = consumable is not null || item.ItemAction.RowId == 0
                || item.ItemAction.ValueNullable is not { } action || !ConsumableEffectReader.IsSupported(action.Action.RowId);
        }
        catch (Exception ex)
        {
            // 食药附加信息失败不熔断物品检索或丢失既有静态事实；一生命周期只记录一次故障。
            available = false;
            if (!consumableReadFaultReported)
            {
                consumableReadFaultReported = true;
                trace.Fault("items.consumable.read", ex);
            }
        }
        return new(item.RowId, item.Name.ToString(), item.ItemUICategory.Value.Name.ToString(), item.CanBeHq,
            item.Icon, new(item.Description.ToString(), item.PriceMid, item.PriceLow, item.StackSize, SearchFacts(item), NativeCategory(item),
                EquipmentDetails(item), consumable, available,
                item.ItemSeries.ValueNullable is { RowId: not 0 } series ? new(series.RowId, series.Name.ToString()) : null));
    }
    private static GameItemCategory NativeCategory(Item item)
    {
        var ui = item.ItemUICategory.Value;
        var search = item.ItemSearchCategory.Value;
        return new(ui.RowId, ui.Name.ToString(), ui.OrderMajor, ui.OrderMinor, search.RowId, search.Name.ToString());
    }
    private static ItemSearchFacts SearchFacts(Item item, string craftJobs = "") => new(item.LevelEquip,
        item.LevelItem.RowId, item.Rarity, item.DyeCount, !item.IsUntradable, item.IsUnique,
        item.EquipSlotCategory.RowId != 0, item.Desynth > 0,
        item.ClassJobCategory.ValueNullable?.Name.ToString() ?? "", craftJobs, EquipmentSearchReader.Read(item));

    private ItemEquipmentDetails? EquipmentDetails(Item item)
    {
        if (EquipmentSearchReader.Read(item) is not { } search)
            return null;
        var slots = Array.AsReadOnly(Enum.GetValues<ItemEquipmentSlot>().Where(search.Supports).ToArray());
        ItemJobRestriction jobs;
        try
        {
            jobs = EquipmentJobReader.Read(data.Excel, item);
        }
        catch (Exception ex)
        {
            // 职业附加事实失败只降级本分区，不能使物品详情/查询或其它装备事实失效。
            jobs = ItemJobRestriction.Unknown;
            if (!equipmentJobsReadFaultReported)
            {
                equipmentJobsReadFaultReported = true;
                trace.Fault("items.equipment.jobs.read", ex);
            }
        }
        var races = new List<ItemRace>();
        var genders = new List<ItemGender>();
        if (item.EquipRestriction.ValueNullable is { } restriction)
        {
            AddRace(restriction.Hyur, ItemRace.Hyur);
            AddRace(restriction.Elezen, ItemRace.Elezen);
            AddRace(restriction.Lalafell, ItemRace.Lalafell);
            AddRace(restriction.Miqote, ItemRace.Miqote);
            AddRace(restriction.Roegadyn, ItemRace.Roegadyn);
            AddRace(restriction.AuRa, ItemRace.AuRa);
            AddRace(restriction.Hrothgar, ItemRace.Hrothgar);
            AddRace(restriction.Viera, ItemRace.Viera);
            if (restriction.Male)
                genders.Add(ItemGender.Male);
            if (restriction.Female)
                genders.Add(ItemGender.Female);
        }
        if (races.Count == Enum.GetValues<ItemRace>().Length)
            races.Clear();
        if (genders.Count == Enum.GetValues<ItemGender>().Length)
            genders.Clear();
        var repairJob = item.ClassJobRepair.ValueNullable?.Name.ToString() ?? "";
        var repairMaterial = "";
        if (item.ItemRepair.ValueNullable is { } repair && repair.Item.ValueNullable is { } material)
            repairMaterial = material.Name.ToString();
        var attributes = new Dictionary<uint, (string Name, int Normal, int HighQuality)>();
        for (var i = 0; i < item.BaseParam.Count && i < item.BaseParamValue.Count; i++)
        {
            var parameter = item.BaseParam[i];
            if (parameter.RowId == 0)
                continue;
            attributes[parameter.RowId] = (parameter.Value.Name.ToString(), item.BaseParamValue[i], item.BaseParamValue[i]);
        }
        for (var i = 0; item.CanBeHq && i < item.BaseParamSpecial.Count && i < item.BaseParamValueSpecial.Count; i++)
        {
            var parameter = item.BaseParamSpecial[i];
            if (parameter.RowId == 0 || item.BaseParamValueSpecial[i] == 0)
                continue;
            var normal = attributes.TryGetValue(parameter.RowId, out var value) ? value.Normal : 0;
            attributes[parameter.RowId] = (parameter.Value.Name.ToString(), normal,
                item.CanBeHq ? checked(normal + item.BaseParamValueSpecial[i]) : normal);
        }
        return new(slots, jobs, races.AsReadOnly(), genders.AsReadOnly(), repairMaterial, repairJob, search.MateriaSlots, search.AllowsAdvancedMelding,
            item.DamagePhys, item.DamageMag, item.Delayms, item.DefensePhys, item.DefenseMag, item.BlockRate, item.Block,
            Array.AsReadOnly(attributes.OrderBy(x => x.Key).Select(x => new ItemAttributeValue(x.Key, x.Value.Name, x.Value.Normal, x.Value.HighQuality)).ToArray()));

        void AddRace(bool allowed, ItemRace race)
        {
            if (allowed)
                races.Add(race);
        }
    }

    public ItemKnowledgeIndex ReadItemKnowledge(CancellationToken cancellationToken)
    {
        var patches = ItemPatchCatalog.LoadEmbedded(cancellationToken);
        var recipes = new List<ItemRecipeInfo>();
        foreach (var row in data.GetExcelSheet<Lumina.Excel.Sheets.Recipe>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.RowId == 0 || row.ItemResult.RowId == 0 || row.AmountResult == 0)
                continue;
            var patch = patches.Read(row.ItemResult.RowId)?.Number ?? 0;
            recipes.Add(new(row.RowId, row.ItemResult.RowId, row.AmountResult, row.CraftType.Value.Name.ToString(),
                row.RecipeLevelTable.Value.ClassJobLevel, Array.AsReadOnly(row.Ingredient.Select((x, i) => new ItemIngredient(x.RowId, row.AmountIngredient[i]))
                    .Where(x => x.ItemId > 0 && x.Quantity > 0).ToArray()), row.CanHq, patch));
        }
        IReadOnlyList<ItemVendorOffer> offers;
        IReadOnlyDictionary<uint, IReadOnlyList<ItemCollectableVendor>> collectableVendors;
        var vendorsAvailable = true;
        try
        {
            offers = ReadVendors(cancellationToken, out collectableVendors);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            trace.Fault("items.vendors.read", ex);
            offers = [];
            collectableVendors = new Dictionary<uint, IReadOnlyList<ItemCollectableVendor>>();
            vendorsAvailable = false;
        }
        IReadOnlyList<ItemGatheringSource> gathering;
        var gatheringAvailable = true;
        try
        {
            gathering = ReadGatheringSources(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            trace.Fault("items.gathering.read", ex);
            gathering = [];
            gatheringAvailable = false;
        }
        IReadOnlyList<ItemFishingAcquisition>? fishAcquisitions = null;
        try
        {
            fishAcquisitions = FishAcquisitionReader.Read(data.Excel, cancellationToken);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { trace.Fault("items.fishMethods.read", ex); }
        IReadOnlyList<ItemFishingSource> fishing;
        var fishingAvailable = true;
        try
        {
            fishing = ReadFishingSources(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            trace.Fault("items.fishing.read", ex);
            fishing = [];
            fishingAvailable = false;
        }
        IReadOnlyList<ItemCollectableUse> collectables;
        var collectablesAvailable = true;
        try
        {
            collectables = ReadCollectableUses(cancellationToken, collectableVendors, out collectablesAvailable);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            trace.Fault("items.collectables.read", ex);
            collectables = [];
            collectablesAvailable = false;
        }
        IReadOnlyList<ItemVentureSource> ventures;
        var venturesAvailable = true;
        try
        {
            ventures = ReadVentureSources(cancellationToken, out venturesAvailable);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            trace.Fault("items.ventures.read", ex);
            ventures = [];
            venturesAvailable = false;
        }
        List<AchievementItemReward>? achievementRewards = null;
        try
        {
            achievementRewards = [];
            foreach (var row in data.GetExcelSheet<Lumina.Excel.Sheets.Achievement>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (row.RowId != 0 && !row.Name.IsEmpty && row.Item.RowId != 0)
                    achievementRewards.Add(new(row.RowId, row.Item.RowId));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 不让奖励关系的读取失败清空其它已确认的来源。
            achievementRewards = null;
            trace.Fault("items.achievementRewards.read", ex);
        }
        ItemModelIndex? models = null;
        try
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            models = new(ReadModels(), cancellationToken);
            trace.Event("items.models.index", $"items={models.ItemCount};groups={models.GroupCount};elapsedMs={timer.Elapsed.TotalMilliseconds:F2}");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            trace.Fault("items.models.read", ex);
        }
        return new(recipes, offers, vendorsAvailable, gathering, gatheringAvailable,
            fishing, fishingAvailable, collectables, collectablesAvailable, ventures, venturesAvailable, patches, achievementRewards, models, fishAcquisitions);

        IEnumerable<ItemModelEntry> ReadModels()
        {
            foreach (var row in data.GetExcelSheet<Item>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (row.RowId != 0 && row.EquipSlotCategory.RowId != 0 && row.ModelMain != 0 && !row.Name.IsEmpty)
                    yield return new(row.RowId, new(row.ModelMain, row.ModelSub, row.EquipSlotCategory.RowId));
            }
        }
    }

    private IReadOnlyList<ItemVendorOffer> ReadVendors(CancellationToken cancellationToken,
        out IReadOnlyDictionary<uint, IReadOnlyList<ItemCollectableVendor>> collectableVendors)
    {
        var locations = ReadNpcLocations(cancellationToken);
        var gil = data.GetExcelSheet<GilShop>();
        var gilItems = data.GetSubrowExcelSheet<GilShopItem>();
        var special = data.GetExcelSheet<SpecialShop>();
        var fate = data.GetExcelSheet<FateShop>();
        var disposal = data.GetExcelSheet<DisposalShop>();
        var disposalItems = data.GetSubrowExcelSheet<DisposalShopItem>();
        var pre = data.GetExcelSheet<PreHandler>();
        var topics = data.GetExcelSheet<TopicSelect>();
        var inclusion = data.GetExcelSheet<InclusionShop>();
        var inclusionCategories = data.GetExcelSheet<InclusionShopCategory>();
        var series = data.GetSubrowExcelSheet<InclusionShopSeries>();
        var custom = data.GetExcelSheet<CustomTalk>();
        var arrays = data.GetExcelSheet<ArrayEventHandler>();
        var nested = data.GetSubrowExcelSheet<CustomTalkNestHandlers>();
        var gc = data.GetExcelSheet<GCShop>();
        var gcCategories = data.GetExcelSheet<GCScripShopCategory>();
        var gcItems = data.GetSubrowExcelSheet<GCScripShopItem>();
        var fcc = data.GetExcelSheet<FccShop>();
        var names = data.GetExcelSheet<ENpcResident>();
        var items = data.GetExcelSheet<Item>();
        var conditionReader = new VendorConditionReader();
        Dictionary<uint, uint?>? tomestoneItems = null;
        var costReader = new SpecialShopCostReader(CostItem, TomestoneItem);
        var result = new List<ItemVendorOffer>();
        var collectableNpcs = new Dictionary<uint, List<ItemCollectableVendor>>();
        var truncatedNpcs = 0;
        var unresolvedHandlers = 0;
        var scriptLinks = 0;
        var unclassifiedScriptArguments = 0;
        foreach (var npc in data.GetExcelSheet<ENpcBase>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (npc.RowId == 0 || !names.TryGetRow(npc.RowId, out var resident))
                continue;
            var graph = new VendorEntryGraph<VendorHandler>();
            var direct = new HashSet<VendorHandler>();
            var queue = new Queue<VendorHandler>();
            VendorHandler? source = null;
            var offerEntries = new List<(int Index, VendorHandler Handler)>();
            var collectableEntries = new List<(List<ItemCollectableVendor> Vendors, int Index, VendorHandler Handler)>();
            foreach (var reference in npc.ENpcData)
                EnqueueReference(reference, true);
            // Fate rewards are linked through the separate FateShop sheet, keyed by ENpcBase.RowId.
            // Keep them in the same bounded traversal so duplicate ordinary/script links are deduplicated.
            if (fate.TryGetRow(npc.RowId, out var fateShop))
                foreach (var linkedShop in fateShop.SpecialShop)
                    Enqueue(VendorHandlerKind.SpecialShop, linkedShop.RowId, false);
            while (queue.TryDequeue(out var handler))
            {
                cancellationToken.ThrowIfCancellationRequested();
                source = handler;
                if (handler.Kind == VendorHandlerKind.GilShop && gil.TryGetRow(handler.RowId, out var shop))
                {
                    if (!gilItems.TryGetSubrowCount(handler.RowId, out var count))
                        continue;
                    for (ushort i = 0; i < count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = gilItems.GetSubrow(handler.RowId, i);
                        if (entry.Item.RowId == 0 || !entry.Item.IsValid)
                            continue;
                        Add(handler.RowId, shop.Name.ToString(), VendorKind.Gil, [new(new(entry.Item.RowId, entry.IsHQ), 1)],
                            [new(1, entry.Item.Value.PriceMid, ItemName(1))], entry.QuestRequired.Any(x => x.RowId != 0)
                            || entry.AchievementRequired.RowId != 0 || entry.StateRequired != 0 || shop.Quest.RowId != 0 || shop.FestivalId != 0,
                            conditionReader.Read(shop, entry, data.Excel));
                    }
                }
                else if (handler.Kind == VendorHandlerKind.SpecialShop && special.TryGetRow(handler.RowId, out var exchange))
                {
                    foreach (var entry in exchange.Item)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var receive = entry.ReceiveItems.Where(x => x.Item.RowId != 0 && x.ReceiveCount > 0)
                            .Select(x => new VendorReceive(new(x.Item.RowId, x.ReceiveHq), x.ReceiveCount)).ToArray();
                        if (receive.Length == 0)
                            continue;
                        var costs = entry.ItemCosts.Where(x => x.CurrencyCost > 0)
                            .Select(x => costReader.Read(x.ItemCost.RowId, x.CurrencyCost, x.CostType,
                                x.CollectabilityCost)).ToArray();
                        // 特殊商店条件众多，静态定义不证明角色当前可兑换。
                        Add(handler.RowId, exchange.Name.ToString(), VendorKind.Exchange, receive, costs, true,
                            conditionReader.Read(exchange, entry));
                    }
                }
                else if (handler.Kind == VendorHandlerKind.DisposalShop && disposal.TryGetRow(handler.RowId, out var disposalShop))
                {
                    if (!disposalItems.TryGetSubrowCount(handler.RowId, out var count))
                        continue;
                    for (ushort i = 0; i < count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = disposalItems.GetSubrow(handler.RowId, i);
                        if (entry.ItemDisposed.RowId == 0 || entry.ItemReceived.RowId == 0 || entry.QuantityReceived == 0
                            || !entry.ItemDisposed.IsValid || !entry.ItemReceived.IsValid)
                            continue;
                        // DisposalShop明确给出每件交出物换得的道具与数量，但不包含资格/任务条件字段。
                        if (ItemVendorOfferFactory.FromDisposalShopEntry(npc.RowId, resident.Singular.ToString(),
                            handler.RowId, disposalShop.ShopName.ToString(), entry.ItemDisposed.RowId, entry.ItemReceived.RowId,
                            entry.QuantityReceived, ItemName(entry.ItemDisposed.RowId), locations.GetValueOrDefault(npc.RowId) ?? [])
                            is { } disposalOffer)
                        {
                            offerEntries.Add((result.Count, handler));
                            result.Add(disposalOffer);
                        }
                    }
                }
                else if (handler.Kind == VendorHandlerKind.PreHandler && pre.TryGetRow(handler.RowId, out var p))
                {
                    graph.SetQuest(handler, conditionReader.ReadEntryQuest(p.UnlockQuest));
                    EnqueueReference(p.Target, false);
                }
                else if (handler.Kind == VendorHandlerKind.TopicSelect && topics.TryGetRow(handler.RowId, out var topic))
                {
                    foreach (var target in topic.Shop)
                        EnqueueReference(target, false);
                }
                else if (handler.Kind == VendorHandlerKind.InclusionShop && inclusion.TryGetRow(handler.RowId, out var inc))
                {
                    graph.SetQuest(handler, conditionReader.ReadEntryQuest(inc.UnlockQuest));
                    foreach (var category in inc.Category.Where(x => x.IsValid && x.RowId != 0))
                        Enqueue(VendorHandlerKind.InclusionCategory, category.RowId, false);
                }
                else if (handler.Kind == VendorHandlerKind.InclusionCategory
                    && inclusionCategories.TryGetRow(handler.RowId, out var entryCategory))
                {
                    // 类别的职业限制只属于经过此类别的路径，不能散到同NPC其他商品或另一条直达入口。
                    graph.SetRequirement(handler, conditionReader.ReadEntryJobs(entryCategory.ClassJobCategory, data.Excel));
                    var seriesId = entryCategory.InclusionShopSeries.RowId;
                    if (!series.TryGetSubrowCount(seriesId, out var count))
                        continue;
                    for (ushort i = 0; i < count; i++)
                        Enqueue(VendorHandlerKind.SpecialShop, series.GetSubrow(seriesId, i).SpecialShop.RowId, false);
                }
                else if (handler.Kind == VendorHandlerKind.CustomTalk && custom.TryGetRow(handler.RowId, out var talk))
                {
                    foreach (var script in talk.Script)
                    {
                        if (VendorScriptLinkReader.TryResolve(script.ScriptInstruction.ToString(), script.ScriptArg,
                            ScriptTargetExists, out var linked))
                        {
                            scriptLinks++;
                            Enqueue(linked.Kind, linked.RowId, false);
                        }
                        else if ((script.ScriptArg >> 16) is >= 0x0004 and <= 0x003B)
                            unclassifiedScriptArguments++;
                    }
                    EnqueueReference(talk.SpecialLinks, false);
                }
                else if (handler.Kind == VendorHandlerKind.Array && arrays.TryGetRow(handler.RowId, out var array))
                {
                    foreach (var arrayTarget in array.Data)
                        EnqueueReference(arrayTarget, false);
                }
                else if (handler.Kind == VendorHandlerKind.CustomTalkNestHandlers && nested.TryGetSubrowCount(handler.RowId, out var nestedCount))
                {
                    for (ushort i = 0; i < nestedCount; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        EnqueueReference(nested.GetSubrow(handler.RowId, i).NestHandler, false);
                    }
                }
                else if (handler.Kind == VendorHandlerKind.GrandCompanyShop && gc.TryGetRow(handler.RowId, out var company))
                {
                    var currency = company.GrandCompany.Value.Name.ToString();
                    foreach (var category in gcCategories.Where(x => x.GrandCompany.RowId == company.GrandCompany.RowId && company.GrandCompany.RowId != 0))
                    {
                        if (!gcItems.TryGetSubrowCount(category.RowId, out var count))
                            continue;
                        for (ushort i = 0; i < count; i++)
                        {
                            var entry = gcItems.GetSubrow(category.RowId, i);
                            if (entry.Item.RowId == 0 || entry.SortKey == 0)
                                continue;
                            Add(handler.RowId, currency, VendorKind.CompanySeals, [new(new(entry.Item.RowId), 1)],
                                [new(null, entry.CostGCSeals, currency)], true, conditionReader.Read(company, entry, data.Excel));
                        }
                    }
                }
                else if (handler.Kind == VendorHandlerKind.FreeCompanyCreditShop && fcc.TryGetRow(handler.RowId, out var credit))
                {
                    foreach (var entry in credit.ItemData.Where(x => x.Item.RowId != 0))
                        Add(handler.RowId, credit.Name.ToString(), VendorKind.CompanyCredits, [new(new(entry.Item.RowId), 1)],
                            [new(null, entry.Cost, "")], true, conditionReader.Read(entry));
                }
                else if (handler.Kind == VendorHandlerKind.CollectablesShop && data.GetExcelSheet<CollectablesShop>().TryGetRow(handler.RowId, out _))
                {
                    if (!string.IsNullOrWhiteSpace(resident.Singular.ToString()))
                    {
                        if (!collectableNpcs.TryGetValue(handler.RowId, out var list))
                            collectableNpcs[handler.RowId] = list = [];
                        collectableEntries.Add((list, list.Count, handler));
                        list.Add(new(npc.RowId, resident.Singular.ToString(), locations.GetValueOrDefault(npc.RowId) ?? []));
                    }
                }
                else
                    unresolvedHandlers++;
            }
            // 先收齐所有边再解析；直达、不同入口和后来发现的路径都不能由首次出队决定。
            var routes = graph.Resolve(cancellationToken);
            if (routes.Values.Any(x => x.Incomplete))
                truncatedNpcs++;
            foreach (var entry in offerEntries)
                result[entry.Index] = result[entry.Index] with
                {
                    EntryRoutes = routes[entry.Handler]
                };
            foreach (var entry in collectableEntries)
                entry.Vendors[entry.Index] = entry.Vendors[entry.Index] with
                {
                    EntryRoutes = routes[entry.Handler]
                };
            void Add(uint id, string label, VendorKind kind, IReadOnlyList<VendorReceive> receive, IReadOnlyList<VendorCost> costs,
                bool conditional, IReadOnlyList<VendorConditionReference>? conditions = null)
            {
                offerEntries.Add((result.Count, source!.Value));
                result.Add(new(npc.RowId, resident.Singular.ToString(), id, label, kind,
                    receive, costs, locations.GetValueOrDefault(npc.RowId) ?? [], conditional || !direct.Contains(new(kind switch
                    {
                        VendorKind.Gil => VendorHandlerKind.GilShop,
                        VendorKind.Exchange => VendorHandlerKind.SpecialShop,
                        VendorKind.CompanySeals => VendorHandlerKind.GrandCompanyShop,
                        VendorKind.CompanyCredits => VendorHandlerKind.FreeCompanyCreditShop,
                        _ => throw new ArgumentOutOfRangeException(nameof(kind))
                    }, id)))
                {
                    Conditions = conditions ?? []
                });
            }

            void EnqueueReference(RowRef reference, bool isDirect)
            {
                if (reference.TryGetValue<GilShop>(out var gilRow))
                    Enqueue(VendorHandlerKind.GilShop, gilRow.RowId, isDirect);
                else if (reference.TryGetValue<SpecialShop>(out var specialRow))
                    Enqueue(VendorHandlerKind.SpecialShop, specialRow.RowId, isDirect);
                else if (reference.TryGetValue<DisposalShop>(out var disposalRow))
                    Enqueue(VendorHandlerKind.DisposalShop, disposalRow.RowId, isDirect);
                else if (reference.TryGetValue<GCShop>(out var gcRow))
                    Enqueue(VendorHandlerKind.GrandCompanyShop, gcRow.RowId, isDirect);
                else if (reference.TryGetValue<FccShop>(out var fccRow))
                    Enqueue(VendorHandlerKind.FreeCompanyCreditShop, fccRow.RowId, isDirect);
                else if (reference.TryGetValue<CollectablesShop>(out var collectableRow))
                    Enqueue(VendorHandlerKind.CollectablesShop, collectableRow.RowId, isDirect);
                else if (reference.TryGetValue<PreHandler>(out var preRow))
                    Enqueue(VendorHandlerKind.PreHandler, preRow.RowId, isDirect);
                else if (reference.TryGetValue<TopicSelect>(out var topicRow))
                    Enqueue(VendorHandlerKind.TopicSelect, topicRow.RowId, isDirect);
                else if (reference.TryGetValue<InclusionShop>(out var inclusionRow))
                    Enqueue(VendorHandlerKind.InclusionShop, inclusionRow.RowId, isDirect);
                else if (reference.TryGetValue<CustomTalk>(out var customRow))
                    Enqueue(VendorHandlerKind.CustomTalk, customRow.RowId, isDirect);
                else if (reference.TryGetValue<ArrayEventHandler>(out var arrayRow))
                    Enqueue(VendorHandlerKind.Array, arrayRow.RowId, isDirect);
                else if (reference.IsSubrow<CustomTalkNestHandlers>())
                    Enqueue(VendorHandlerKind.CustomTalkNestHandlers, reference.RowId, isDirect);
            }

            void Enqueue(VendorHandlerKind kind, uint rowId, bool isDirect)
            {
                if (rowId == 0)
                    return;
                var entry = new VendorHandler(kind, rowId);
                if (isDirect)
                    direct.Add(entry);
                if (source is { } parent ? graph.AddLink(parent, entry) : graph.AddRoot(entry))
                    queue.Enqueue(entry);
            }

        }
        collectableVendors = collectableNpcs.ToDictionary(x => x.Key,
            x => (IReadOnlyList<ItemCollectableVendor>)Array.AsReadOnly(x.Value.DistinctBy(v => v.NpcId).ToArray()));
        trace.Event("items.vendors.read", $"offers={result.Count};locations={locations.Count};withoutLocation={result.Count(x => x.Locations.Count == 0)};collectableShops={collectableVendors.Count};collectableNpcLinks={collectableVendors.Values.Sum(x => x.Count)};unresolvedCosts={result.Count(x => x.Costs.Any(c => !c.Resolved))};truncatedNpcs={truncatedNpcs};unclassifiedHandlers={unresolvedHandlers};scriptLinks={scriptLinks};unclassifiedScriptArguments={unclassifiedScriptArguments}");
        return result.AsReadOnly();
        bool ScriptTargetExists(VendorHandler target) => target.Kind switch
        {
            VendorHandlerKind.GilShop => gil.TryGetRow(target.RowId, out _),
            VendorHandlerKind.SpecialShop => special.TryGetRow(target.RowId, out _),
            VendorHandlerKind.FreeCompanyCreditShop => fcc.TryGetRow(target.RowId, out _),
            VendorHandlerKind.DisposalShop => disposal.TryGetRow(target.RowId, out _),
            _ => false,
        };
        string ItemName(uint id) => items.TryGetRow(id, out var item) ? item.Name.ToString() : "#" + id;
        (bool HasName, bool CanBeHq)? CostItem(uint id)
            => items.TryGetRow(id, out var item) ? (!item.Name.IsEmpty, item.CanBeHq) : null;
        uint? TomestoneItem(uint id)
        {
            // 本次来源任务内只建立一次小型编号索引；不逐条扫描，也不硬编码当期神典石。
            if (tomestoneItems is null)
            {
                tomestoneItems = [];
                try
                {
                    tomestoneItems = SpecialShopCostReader.IndexTomestones(data.GetExcelSheet<TomestonesItem>()
                        .Select(row => (row.Tomestones.RowId, row.Item.RowId)), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    // 辅助表失败只使相应货币未知，不能使普通物品和其他商店来源一起丢失。
                    trace.Fault("items.vendors.tomestones", ex);
                }
            }
            return tomestoneItems.GetValueOrDefault(id);
        }
    }

    private Dictionary<uint, IReadOnlyList<GameMapLocation>> ReadNpcLocations(CancellationToken cancellationToken)
    {
        var found = new Dictionary<uint, List<GameMapLocation>>();
        var maps = data.GetExcelSheet<Map>();
        var residents = data.GetExcelSheet<ENpcResident>();
        var territoryMaps = maps.Where(x => x.RowId != 0 && x.TerritoryType.RowId != 0)
            .GroupBy(x => x.TerritoryType.RowId)
            .ToDictionary(x => x.Key, x => x.Select(m => (m.RowId, m.TerritoryType.RowId)).ToArray());
        foreach (var row in data.GetExcelSheet<Level>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.Type != 8 || row.Object.RowId == 0 || !row.Territory.IsValid || row.Territory.RowId == 0)
                continue;
            var map = row.Map.ValueNullable;
            if (map is null || map.Value.RowId == 0 || map.Value.TerritoryType.RowId != row.Territory.RowId)
                continue;
            Add(row.Object.RowId, new(row.Territory.RowId, map.Value.RowId, row.X, row.Y, row.Z, map.Value.PlaceName.Value.Name.ToString()));
        }
        var skipped = 0;
        foreach (var territory in data.GetExcelSheet<TerritoryType>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bg = territory.Bg.ToString();
            var level = bg.IndexOf("/level/", StringComparison.Ordinal);
            if (territory.RowId == 0 || level < 0)
                continue;
            try
            {
                var file = data.GetFile<LgbFile>("bg/" + bg[..(level + 1)] + "level/planevent.lgb");
                if (file is null)
                    continue;
                foreach (var layer in file.Layers)
                    foreach (var instance in layer.InstanceObjects)
                    {
                        if (instance.AssetType != LayerEntryType.EventNPC || instance.Object is not LayerCommon.ENPCInstanceObject enpc)
                            continue;
                        var id = enpc.ParentData.ParentData.BaseId;
                        if (id == 0 || !residents.TryGetRow(id, out _))
                            continue;
                        // Resident.Map在当前表中不能证明地图层；只在地区唯一地图时归属。
                        // 多层地区已有Level明确坐标仍保留，不猜默认楼层。
                        var mapId = VendorNpcLocationReferences.ResolveSingleMap(territory.RowId,
                            territoryMaps.GetValueOrDefault(territory.RowId) ?? []);
                        if (mapId is not { } knownMap)
                            continue;
                        var pos = instance.Transform.Translation;
                        var map = maps.GetRow(knownMap);
                        Add(id, new(territory.RowId, map.RowId, pos.X, pos.Y, pos.Z, map.PlaceName.Value.Name.ToString()));
                    }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (skipped++ < 8)
                    trace.Fault("items.locations.layer", ex);
            }
        }
        IReadOnlyList<VendorNpcLocationReference> communityReferences = [];
        try
        {
            communityReferences = VendorNpcLocationReferences.ReadEmbedded(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            trace.Fault("items.locations.references", ex);
        }
        var referenceCount = 0;
        foreach (var reference in communityReferences.Concat(VendorNpcLocationReferences.All))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (found.ContainsKey(reference.NpcId)
                || !residents.TryGetRow(reference.NpcId, out _)
                || !maps.TryGetRow(reference.MapId, out var map)
                || map.RowId == 0
                || map.TerritoryType.RowId == 0 || map.SizeFactor <= 0
                || !VendorNpcLocationReferences.TryToWorldCoordinates(reference.MapX, reference.MapY,
                    map.SizeFactor, map.OffsetX, map.OffsetY, out var worldX, out var worldZ))
                continue;
            Add(reference.NpcId, new(map.TerritoryType.RowId, map.RowId,
                worldX, 0, worldZ, map.PlaceName.Value.Name.ToString(), IsReference: true));
            referenceCount++;
        }
        trace.Event("items.locations.read", $"npcs={found.Count};references={referenceCount};skipped={skipped}");
        return found.ToDictionary(x => x.Key, x => (IReadOnlyList<GameMapLocation>)Array.AsReadOnly(x.Value.Distinct().ToArray()));
        void Add(uint id, GameMapLocation location)
        {
            if (!float.IsFinite(location.X) || !float.IsFinite(location.Y) || !float.IsFinite(location.Z) || Math.Abs(location.X) > 100000 || Math.Abs(location.Z) > 100000)
                return;
            if (!found.TryGetValue(id, out var list))
                found[id] = list = [];
            list.Add(location);
        }
    }

    private IReadOnlyList<ItemGatheringSource> ReadGatheringSources(CancellationToken cancellationToken)
    {
        var result = GatheringSourceReader.Read(data.Excel, cancellationToken, (operation, ex) => trace.Fault(operation, ex));
        trace.Event("items.gathering.read", $"points={result.Points};itemSources={result.Sources.Count};nodeGroups={result.NodeGroups};communityNodeGroups={result.CommunityNodeGroups};areaGroups={result.AreaGroups};unknownLocationGroups={result.UnknownLocationGroups};timedGroups={result.TimedGroups};ephemeralGroups={result.EphemeralGroups};unknownScheduleGroups={result.UnknownScheduleGroups};scheduleFaults={result.ScheduleFaults};locationFaults={result.LocationFaults};referenceFaults={result.ReferenceFaults}");
        return result.Sources;
    }
}
