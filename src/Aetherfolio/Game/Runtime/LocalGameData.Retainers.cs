using Aetherfolio.Core;

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace Aetherfolio.Game;

public sealed partial class LocalGameData
{
    private const uint GatheringParameterId = (uint)PlayerAttribute.Gathering;
    private const uint PerceptionParameterId = (uint)PlayerAttribute.Perception;

    private string? retainerEquipmentReason;
    private string? retainerMarketReason;
    public string RetainerEquipmentStatus => retainerEquipmentReason ?? "none";
    public string RetainerMarketStatus => retainerMarketReason ?? "none";
    private RetainerEquipmentSnapshot? EquipmentResult(string reason, RetainerEquipmentSnapshot? sample = null)
    {
        if (retainerEquipmentReason != reason)
        {
            retainerEquipmentReason = reason;
            trace.Event("inventory.retainer.equipment.read", $"reason={reason}");
        }
        return sample;
    }

    public unsafe RetainerEquipmentSnapshot? ReadRetainerEquipment(DateTimeOffset now)
    {
        if (!framework.IsInFrameworkUpdateThread || !IsRetainerCompatible || !IsLoggedIn || !IsRuntimeReady
            || InventoryManager.MemberFunctionPointers.GetInventoryContainer == null)
            return EquipmentResult(!IsRetainerCompatible ? "contractUnavailable" : "runtimeUnavailable");
        var identity = player.ContentId;
        var manager = InventoryManager.Instance();
        var retainers = RetainerManager.Instance();
        var window = gameGui.GetAddonByName("RetainerCharacter").Address;
        if (identity == 0 || manager == null || retainers == null)
            return EquipmentResult("managerUnavailable");
        if (!SaddlebagInventoryReader.Visible(window)
            || SaddlebagInventoryReader.Visible(gameGui.GetAddonByName("RetainerList").Address))
            return EquipmentResult("windowClosed");
        if (!RetainerEquipmentReader.TryRead((nint)retainers, gameGui.GetUIModule().Address,
            type => (nint)manager->GetInventoryContainer((InventoryType)type), now, out var items, out var owner, out var status))
            return EquipmentResult(status.ToString());
        var profession = owner!.Roster.Entries.Single(x => x.Token == owner.ActiveToken).Profession;
        if (profession is null)
            return EquipmentResult("professionUnknown");
        var slots = new List<RetainerEquipmentSlot>(14);
        int? gathering = null, perception = null;
        // 在独立契约和函数页检查通过后，只对本次复制的非符号物品求属性；
        // 不跨帧保存地址，不调用装备虚函数，也不扫描其他角色。
        var statsReady = profession.ClassJobId is 16 or 17 or 18 && RetainerEquipmentReader.StatsVerified
            && NotebookAgentReader.Executable((nint)InventoryItem.MemberFunctionPointers.GetParameterValue)
            && RetainerEquipmentItemsDataAvailable(items);
        if (statsReady)
        {
            gathering = perception = 0;
            foreach (var item in items)
            {
                if (item.ItemId == 0)
                    continue;
                var local = item;
                gathering = checked(gathering + (int)InventoryItem.GetParameterValue(
                    GatheringParameterId, &local, true, true, false, false));
                perception = checked(perception + (int)InventoryItem.GetParameterValue(
                    PerceptionParameterId, &local, true, true, false, false));
            }
        }
        foreach (var item in items)
        {
            var materia = new RetainerMateria[5];
            for (var m = 0; m < 5; m++)
                materia[m] = new(item.Materia[m], item.MateriaGrades[m]);
            slots.Add(new(item.Slot, item.ItemId == 0 ? null : new(item.ItemId,
                (item.Flags & InventoryItem.ItemFlags.HighQuality) != 0), materia));
        }
        // 属性计算后再次核对容器和访问身份，装备变动或切雇员不得发布旧结果。
        if (!IsLoggedIn || player.ContentId != identity || !SaddlebagInventoryReader.Visible(window)
            || gameGui.GetAddonByName("RetainerCharacter").Address != window
            || !RetainerEquipmentReader.TryRead((nint)retainers, gameGui.GetUIModule().Address,
                type => (nint)manager->GetInventoryContainer((InventoryType)type), now, out var verify, out var finalOwner)
            || finalOwner!.ActiveToken != owner.ActiveToken || finalOwner.ObjectId != owner.ObjectId
            || !finalOwner.Roster.SameContents(owner.Roster)
            || !System.Runtime.InteropServices.MemoryMarshal.AsBytes(items.AsSpan())
                .SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(verify.AsSpan())))
            return EquipmentResult("contextChanged");
        return EquipmentResult(statsReady || profession.ClassJobId is not (16 or 17 or 18) ? "Ready" : "ReadyWithoutStats",
            new(owner.ActiveToken, now, profession, slots, ReadRetainerAverageItemLevel(items), gathering, perception));
    }

    private bool RetainerEquipmentItemsDataAvailable(InventoryItem[] items)
    {
        var itemSheet = data.GetExcelSheet<Lumina.Excel.Sheets.Item>();
        foreach (var item in items)
        {
            if (item.ItemId == 0)
                continue;
            if (!itemSheet.TryGetRow(item.ItemId, out var definition) || definition.EquipSlotCategory.RowId == 0)
                return false;
        }
        return true;
    }

    private int? ReadRetainerAverageItemLevel(FFXIVClientStructs.FFXIV.Client.Game.InventoryItem[] items)
    {
        // 装备平均品级按12个有效部位计权；腰带和灵魂水晶不计，双手武器占主副手。
        // 多部位或特殊装备在未核实计权前保持未知，不使用物品分类编号猜测。
        long total = 0;
        foreach (var equipped in items)
        {
            if (equipped.ItemId == 0 || equipped.Slot is 5 or 13)
                continue;
            if (!data.GetExcelSheet<Lumina.Excel.Sheets.Item>().TryGetRow(equipped.ItemId, out var item)
                || item.EquipSlotCategory.ValueNullable is not { } category)
                return null;
            if (category.Head < 0 || category.Body < 0 || category.Gloves < 0 || category.Legs < 0 || category.Feet < 0)
                return null;
            total += item.LevelItem.RowId;
            if (equipped.Slot == 0 && category.OffHand < 0)
            {
                if (items[1].ItemId != 0)
                    return null;
                total += item.LevelItem.RowId;
            }
        }
        return (int)(total / 12);
    }

    public ItemFact? FindMateria(ushort materiaId, byte grade)
    {
        if (materiaId == 0 || !data.GetExcelSheet<Lumina.Excel.Sheets.Materia>().TryGetRow(materiaId, out var row)
            || grade >= row.Item.Count)
            return null;
        return FindItem(row.Item[grade].RowId);
    }

    private string? retainerFinderReason;
    public string RetainerFinderStatus => retainerFinderReason ?? "none";
    public string RetainerReadStatus => retainerReadReason ?? "none";
    public string RetainerObserveStatus => retainerObserveReason ?? "none";
    public IReadOnlyList<RetainerSnapshot> ReadRetainerFinder(DateTimeOffset now, IReadOnlyList<RetainerRosterEntry> owners)
    {
        if (!framework.IsInFrameworkUpdateThread)
        {
            if (retainerFinderReason != "frameworkUnavailable")
            {
                retainerFinderReason = "frameworkUnavailable";
                trace.Event("inventory.retainer.finderRead", $"reason={retainerFinderReason}");
            }
            return [];
        }
        if (!IsRetainerCompatible)
        {
            if (retainerFinderReason != "contractUnavailable")
            {
                retainerFinderReason = "contractUnavailable";
                trace.Event("inventory.retainer.finderRead", $"reason={retainerFinderReason}");
            }
            return [];
        }
        if (!IsLoggedIn)
        {
            if (retainerFinderReason != "sessionUnavailable")
            {
                retainerFinderReason = "sessionUnavailable";
                trace.Event("inventory.retainer.finderRead", $"reason={retainerFinderReason}");
            }
            return [];
        }
        if (!IsRuntimeReady)
        {
            if (retainerFinderReason != "runtimeUnavailable")
            {
                retainerFinderReason = "runtimeUnavailable";
                trace.Event("inventory.retainer.finderRead", $"reason={retainerFinderReason}");
            }
            return [];
        }
        var identity = player.ContentId;
        RetainerSnapshot[] samples = [];
        var readStatus = RetainerFinderReader.ReadStatus.ModuleUnavailable;
        var success = identity != 0 && RetainerFinderReader.TryRead(gameGui.GetUIModule().Address, owners, now,
            out samples, out readStatus);
        if (!IsLoggedIn || player.ContentId != identity)
        {
            success = false;
            readStatus = RetainerFinderReader.ReadStatus.ModuleChanged;
        }
        var reason = success ? $"{readStatus};rows={samples.Length}" : $"Rejected;status={readStatus}";
        if (reason != retainerFinderReason)
        {
            retainerFinderReason = reason;
            trace.Event("inventory.retainer.finderRead", $"reason={reason}");
        }
        return success ? samples! : [];
    }
    public unsafe RetainerMarketSnapshot? ReadRetainerMarket(DateTimeOffset now)
    {
        if (!framework.IsInFrameworkUpdateThread || !IsRetainerCompatible || !IsLoggedIn || !IsRuntimeReady
            || InventoryManager.MemberFunctionPointers.GetInventoryContainer == null)
            return MarketResult(!IsRetainerCompatible ? "contractUnavailable" : "runtimeUnavailable");
        var identity = player.ContentId;
        var manager = InventoryManager.Instance();
        var retainers = RetainerManager.Instance();
        var addon = gameGui.GetAddonByName("RetainerSellList").Address;
        if (identity == 0 || manager == null || retainers == null)
            return MarketResult("managerUnavailable");
        if (!SaddlebagInventoryReader.Visible(addon)
            || SaddlebagInventoryReader.Visible(gameGui.GetAddonByName("RetainerList").Address))
            return MarketResult("windowClosed");
        var success = RetainerMarketReader.TryRead((nint)retainers, gameGui.GetUIModule().Address, addon,
            type => (nint)manager->GetInventoryContainer((InventoryType)type), now, out var sample, out var status);
        if (!IsLoggedIn || player.ContentId != identity || gameGui.GetAddonByName("RetainerSellList").Address != addon
            || !SaddlebagInventoryReader.Visible(addon) || SaddlebagInventoryReader.Visible(gameGui.GetAddonByName("RetainerList").Address))
            return MarketResult("contextChanged");
        return MarketResult(status.ToString(), success ? sample : null);
    }

    private RetainerMarketSnapshot? MarketResult(string reason, RetainerMarketSnapshot? sample = null)
    {
        if (retainerMarketReason != reason)
        {
            retainerMarketReason = reason;
            trace.Event("inventory.retainer.market.read", $"reason={reason}");
        }
        return sample;
    }
    private string? retainerReadReason;
    private string? retainerObserveReason;
    private RetainerObservation? RetainerObserved(string reason, RetainerObservation? sample = null)
    {
        if (retainerObserveReason != reason)
        {
            retainerObserveReason = reason;
            trace.Event("inventory.retainer.observe", $"reason={reason}");
        }
        return sample;
    }
    private void RetainerReadState(string reason)
    {
        if (retainerReadReason == reason)
            return;
        retainerReadReason = reason;
        trace.Event("inventory.retainer.read", $"reason={reason}");
    }
    public unsafe RetainerObservation? ObserveRetainers(DateTimeOffset now)
    {
        if (!framework.IsInFrameworkUpdateThread)
            return RetainerObserved("frameworkUnavailable");
        if (!IsRetainerCompatible)
            return RetainerObserved("contractUnavailable");
        if (!IsLoggedIn)
            return RetainerObserved("sessionUnavailable");
        if (!IsRuntimeReady)
            return RetainerObserved("runtimeUnavailable");
        var identity = player.ContentId;
        var retainers = RetainerManager.Instance();
        if (identity == 0 || retainers == null)
            return RetainerObserved("managerUnavailable");
        var atList = SaddlebagInventoryReader.Visible(gameGui.GetAddonByName("RetainerList").Address);
        var success = RetainerInventoryReader.TryObserve((nint)retainers, gameGui.GetUIModule().Address, atList, now, out var observation);
        if (!IsLoggedIn || player.ContentId != identity
            || atList != SaddlebagInventoryReader.Visible(gameGui.GetAddonByName("RetainerList").Address))
            return RetainerObserved("contextChanged");
        return RetainerObserved(success ? "Ready" : "contextUnavailableOrChanging", success ? observation : null);
    }
    public unsafe RetainerSnapshot? ReadRetainerInventory(DateTimeOffset now)
    {
        if (!framework.IsInFrameworkUpdateThread)
        {
            RetainerReadState("frameworkUnavailable");
            return null;
        }
        if (!IsRetainerCompatible)
        {
            RetainerReadState("contractUnavailable");
            return null;
        }
        if (!IsLoggedIn)
        {
            RetainerReadState("sessionUnavailable");
            return null;
        }
        if (!IsRuntimeReady)
        {
            RetainerReadState("runtimeUnavailable");
            return null;
        }
        if (InventoryManager.MemberFunctionPointers.GetInventoryContainer == null)
        {
            RetainerReadState("containerFunctionUnavailable");
            return null;
        }
        var identity = player.ContentId;
        var manager = InventoryManager.Instance();
        var retainers = RetainerManager.Instance();
        if (manager == null || retainers == null || identity == 0)
        {
            RetainerReadState("managerUnavailable");
            return null;
        }
        var ui = gameGui.GetUIModule().Address;
        var success = RetainerInventoryReader.TryRead((nint)retainers, ui,
            type => (nint)manager->GetInventoryContainer((InventoryType)type), now, out var sample, out var status, out var diagnostic);
        if (!IsLoggedIn || player.ContentId != identity)
        {
            RetainerReadState("characterChanged");
            return null;
        }
        // 只记录容器类型和校验阶段，绝不记录身份、槽位数据或内存地址。
        RetainerReadState(success ? (sample!.Order is null ? "ReadyWithoutDisplayOrder" : "ReadyMapped")
            : status + (diagnostic is { } d ? $";container={d.Container};check={d.Status};verification={d.Verification}" : ""));
        return success ? sample : null;
    }
}
