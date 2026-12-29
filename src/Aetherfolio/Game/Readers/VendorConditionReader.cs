using Aetherfolio.Core;

using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

/// <summary>仅在一次静态来源读取中使用；共享名称引用，不持有Excel行或角色状态。</summary>
internal sealed class VendorConditionReader
{
    private const int MaximumSharedReferences = 4096;
    private readonly Dictionary<(VendorConditionKind Kind, uint Id, uint Scope), VendorConditionReference> references = [];

    public VendorConditionReference? ReadEntryJobs(RowRef<ClassJobCategory> category, ExcelModule excel)
    {
        if (category.RowId == 0)
            return null;
        List<VendorConditionReference>? result = null;
        Add(ref result, VendorConditionKind.ClassJobCategory, category.RowId,
            () =>
            {
                if (category.ValueNullable is not { } row)
                    return "";
                if (!row.Name.IsEmpty)
                    return row.Name.ToString();
                var definitions = excel.GetSheet<ClassJob>().Select(x =>
                    new EquipmentJobDefinition(x.RowId, x.Abbreviation.ToString(), x.Name.ToString()));
                var flags = typeof(ClassJobCategory).GetProperties()
                    .Where(x => x.PropertyType == typeof(bool) && x.GetIndexParameters().Length == 0)
                    .Select(x => new KeyValuePair<string, bool>(x.Name, (bool)x.GetValue(row)!));
                var jobs = EquipmentJobReader.Resolve(row.RowId, "", flags, definitions);
                return FormatEntryJobs(jobs);
            });
        return result![0];
    }

    public VendorConditionReference? ReadEntryQuest(RowRef<Quest> quest)
    {
        if (quest.RowId == 0)
            return null;
        List<VendorConditionReference>? result = null;
        Add(ref result, VendorConditionKind.EntryQuest, quest.RowId, () => quest.ValueNullable?.Name.ToString() ?? "");
        return result![0];
    }

    public IReadOnlyList<VendorConditionReference> Read(GilShop shop, GilShopItem item, ExcelModule excel)
    {
        List<VendorConditionReference>? result = null;
        if (shop.Quest.RowId != 0)
            Add(ref result, VendorConditionKind.ShopQuest, shop.Quest.RowId, () => shop.Quest.ValueNullable?.Name.ToString() ?? "");
        foreach (var quest in item.QuestRequired)
            if (quest.RowId != 0)
                Add(ref result, VendorConditionKind.ItemQuest, quest.RowId, () => quest.ValueNullable?.Name.ToString() ?? "");
        if (item.AchievementRequired.RowId != 0)
            Add(ref result, VendorConditionKind.Achievement, item.AchievementRequired.RowId,
                () => item.AchievementRequired.ValueNullable?.Name.ToString() ?? "");
        if (item.StateRequired != 0)
            Add(ref result, VendorConditionKind.State, item.StateRequired, static () => "");
        if (shop.FestivalId != 0)
            Add(ref result, VendorConditionKind.Festival, shop.FestivalId,
                () => FestivalName(excel, shop.FestivalId, shop.FestivalPhase));
        return result is null ? [] : result.AsReadOnly();
    }

    public IReadOnlyList<VendorConditionReference> Read(SpecialShop shop, SpecialShop.ItemStruct item)
    {
        List<VendorConditionReference>? result = null;
        if (shop.Quest.RowId != 0)
            Add(ref result, VendorConditionKind.ShopQuest, shop.Quest.RowId, () => shop.Quest.ValueNullable?.Name.ToString() ?? "");
        if (item.Quest.RowId != 0)
            Add(ref result, VendorConditionKind.ItemQuest, item.Quest.RowId, () => item.Quest.ValueNullable?.Name.ToString() ?? "");
        if (item.AchievementUnlock.RowId != 0)
            Add(ref result, VendorConditionKind.Achievement, item.AchievementUnlock.RowId,
                () => item.AchievementUnlock.ValueNullable?.Name.ToString() ?? "");
        // 精确schema明确区分解锁与完成；这里只展示静态引用，不查询角色副本状态。
        if (shop.RequiredContentFinderCondition.RowId != 0)
            Add(ref result, shop.RequiredContentFinderConditionComplete ? VendorConditionKind.DutyCompletion : VendorConditionKind.DutyUnlock,
                shop.RequiredContentFinderCondition.RowId, () => shop.RequiredContentFinderCondition.ValueNullable?.Name.ToString() ?? "");
        if (shop.RequiredFestival.RowId != 0)
            Add(ref result, VendorConditionKind.Festival, shop.RequiredFestival.RowId,
                () => FestivalName(shop.RequiredFestival.ValueNullable?.Name.ToString(), shop.RequiredFestivalPhase));
        return result is null ? [] : result.AsReadOnly();
    }

    public IReadOnlyList<VendorConditionReference> Read(GCShop shop, GCScripShopItem item, ExcelModule excel)
    {
        List<VendorConditionReference>? result = null;
        var companyId = shop.GrandCompany.RowId;
        if (companyId != 0)
            Add(ref result, VendorConditionKind.GrandCompany, companyId, () => shop.GrandCompany.ValueNullable?.Name.ToString() ?? "");
        if (item.RequiredGrandCompanyRank.RowId != 0)
            Add(ref result, VendorConditionKind.GrandCompanyRank, item.RequiredGrandCompanyRank.RowId,
                () => ReadRankName(excel, companyId, item.RequiredGrandCompanyRank.RowId), companyId);
        return result is null ? [] : result.AsReadOnly();
    }

    public IReadOnlyList<VendorConditionReference> Read(FccShop.ItemDataStruct item)
    {
        List<VendorConditionReference>? result = null;
        // FCRank没有显示名称；保留引用编号，不把未知新增表行推断成等级数值。
        if (item.FCRankRequired.RowId != 0)
            Add(ref result, VendorConditionKind.FreeCompanyRank, item.FCRankRequired.RowId, () => "");
        return result is null ? [] : result.AsReadOnly();
    }

    private static string ReadRankName(ExcelModule excel, uint companyId, uint rankId)
    {
        // GrandCompany静态行1/2/3对应三国，不采用PlayerState.GCRanks的零起点索引。
        switch (companyId)
        {
            case 1:
                var limsaMale = excel.GetSheet<GCRankLimsaMaleText>().GetRowOrDefault(rankId);
                var limsaFemale = excel.GetSheet<GCRankLimsaFemaleText>().GetRowOrDefault(rankId);
                return RankName(limsaMale?.NameRank.ToString(), limsaMale?.Singular.ToString(),
                    limsaFemale?.NameRank.ToString(), limsaFemale?.Singular.ToString());
            case 2:
                var gridaniaMale = excel.GetSheet<GCRankGridaniaMaleText>().GetRowOrDefault(rankId);
                var gridaniaFemale = excel.GetSheet<GCRankGridaniaFemaleText>().GetRowOrDefault(rankId);
                return RankName(gridaniaMale?.NameRank.ToString(), gridaniaMale?.Singular.ToString(),
                    gridaniaFemale?.NameRank.ToString(), gridaniaFemale?.Singular.ToString());
            case 3:
                var uldahMale = excel.GetSheet<GCRankUldahMaleText>().GetRowOrDefault(rankId);
                var uldahFemale = excel.GetSheet<GCRankUldahFemaleText>().GetRowOrDefault(rankId);
                return RankName(uldahMale?.NameRank.ToString(), uldahMale?.Singular.ToString(),
                    uldahFemale?.NameRank.ToString(), uldahFemale?.Singular.ToString());
            default:
                return "";
        }
    }

    internal static string RankName(string? maleRank, string? maleSingular, string? femaleRank, string? femaleSingular)
    {
        var male = (string.IsNullOrWhiteSpace(maleRank) ? maleSingular : maleRank)?.Trim() ?? "";
        var female = (string.IsNullOrWhiteSpace(femaleRank) ? femaleSingular : femaleRank)?.Trim() ?? "";
        return male.Length == 0 ? female : female.Length == 0 || male == female ? male : male + " / " + female;
    }

    internal static string FormatEntryJobs(ItemJobRestriction jobs)
    {
        if (jobs.Jobs.Count == 0)
            return "";
        var names = string.Join(" / ", jobs.Jobs.Select(x => x.Name));
        // 未命名列仍保留为未知，不能把已确认职业清空成无条件；编号用于区分相同显示文本的类别。
        return jobs.IsComplete ? names : $"{names} (#{jobs.CategoryId})";
    }

    private static string FestivalName(ExcelModule excel, uint id, int phase)
        => FestivalName(excel.GetSheet<Festival>().GetRowOrDefault(id)?.Name.ToString(), phase);

    internal static string FestivalName(string? name, int phase)
    {
        var value = string.IsNullOrWhiteSpace(name) ? "" : name.Trim();
        return phase == 0 ? value : value.Length == 0 ? $"#{phase}" : $"{value} #{phase}";
    }

    private void Add(ref List<VendorConditionReference>? result, VendorConditionKind kind, uint id, Func<string> name, uint scope = 0)
    {
        if (!references.TryGetValue((kind, id, scope), out var reference))
        {
            reference = new(kind, id, name());
            // 共享表只在本次读取期间存在；达到上限仍保留事实，不继续扩大辅助缓存。
            if (references.Count < MaximumSharedReferences)
                references[(kind, id, scope)] = reference;
        }
        result ??= [];
        if (!result.Contains(reference))
            result.Add(reference);
    }
}
