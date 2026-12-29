using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Aetherfolio.Core;

public sealed record ItemSearchOptions(int? MinLevel = null, int? MaxLevel = null, int? MinItemLevel = null,
    int? MaxItemLevel = null, bool? Tradable = null, bool? Craftable = null, bool? Dyeable = null,
    bool? Desynthesizable = null, bool? Equippable = null,
    int? MinMateriaSlots = null, int? MaxMateriaSlots = null, bool? AdvancedMelding = null,
    bool IncludeDescription = false, CabinetFilter Cabinet = CabinetFilter.All);
public sealed class ItemQueryException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>独立实现的AND表达式；不执行脚本。正则使用标准 .NET 引擎并设置长度与超时边界。</summary>
public sealed class ItemSearchExpression
{
    private readonly List<Func<ItemBrowseRow, bool>> predicates = [];
    private readonly string[] words;
    private readonly Regex? regex;
    private readonly uint? exactItemId;
    private Stopwatch? queryBudget;
    private readonly string? phoneticQuery;
    private readonly bool includeDescription;
    // 单次 Regex 匹配仍有50ms硬超时；这里的预算只限制整次内存扫描，
    // 不能把构造表达式到真正开始扫描之间的等待时间算进去。
    private static readonly TimeSpan MaximumQueryScanTime = TimeSpan.FromSeconds(5);
    public ItemSearchExpression(string text, bool useRegex = false, ItemSearchOptions? options = null,
        CabinetEvidence? cabinet = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > UserInputLimits.SearchExpression)
            throw new ItemQueryException("search.tooLong");
        options ??= new();
        includeDescription = options.IncludeDescription;
        if (options.Cabinet == CabinetFilter.Eligible)
            predicates.Add(x => x.Item.Cabinet?.RowId != null);
        else if (options.Cabinet == CabinetFilter.Unknown)
            predicates.Add(x => x.Item.Cabinet == null);
        else if (options.Cabinet is CabinetFilter.Missing or CabinetFilter.Unverified or CabinetFilter.Stored)
        {
            bool? wanted = options.Cabinet switch
            {
                CabinetFilter.Missing => false,
                CabinetFilter.Stored => true,
                _ => null
            };
            predicates.Add(x => x.Item.Cabinet?.RowId is { } row && cabinet?.Contains(row) == wanted);
        }
        else if (options.Cabinet != CabinetFilter.All)
            throw new ItemQueryException("search.invalidExpression");
        ValidateRange(options.MinLevel, options.MaxLevel);
        ValidateRange(options.MinItemLevel, options.MaxItemLevel);
        if (options.MinLevel.HasValue)
            predicates.Add(x => x.Item.Facts?.EquipLevel >= options.MinLevel);
        if (options.MaxLevel.HasValue)
            predicates.Add(x => x.Item.Facts?.EquipLevel <= options.MaxLevel);
        if (options.MinItemLevel.HasValue)
            predicates.Add(x => x.Item.Facts?.ItemLevel >= options.MinItemLevel);
        if (options.MaxItemLevel.HasValue)
            predicates.Add(x => x.Item.Facts?.ItemLevel <= options.MaxItemLevel);
        AddBool(options.Tradable, f => f.Tradable);
        AddBool(options.Craftable, f => f.CraftJobs.Length > 0);
        AddBool(options.Dyeable, f => f.DyeCount > 0);
        AddBool(options.Desynthesizable, f => f.Desynthesizable);
        AddBool(options.Equippable, f => f.Equippable);
        ValidateMateriaRange(options.MinMateriaSlots, options.MaxMateriaSlots);
        if (options.MinMateriaSlots is { } minMateria)
            AddEquipment(f => f.MateriaSlots >= minMateria);
        if (options.MaxMateriaSlots is { } maxMateria)
            AddEquipment(f => f.MateriaSlots <= maxMateria);
        if (options.AdvancedMelding is { } advanced)
            AddEquipment(f => f.AllowsAdvancedMelding == advanced);
        if (useRegex)
        {
            // 纯数字沿用精确ID的产品语义，不能误变成名称中数字的正则匹配。
            if (uint.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var itemId))
            {
                exactItemId = itemId;
                words = [];
                return;
            }
            // 物品检索支持标准 .NET 正则（包括分组、回溯、环视和反向引用）。
            // 超时仍然是硬边界；查询正文不写入日志，避免异常输入污染诊断。
            phoneticQuery = ItemNameSearchName.IsPhoneticQuery(text) ? text : null;
            try
            {
                regex = new(text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
            {
                // 前导/连续*是合法拼音通配；其他无效正则仍需明确报错。
                if (phoneticQuery is null || !text.Contains('*', StringComparison.Ordinal))
                    throw new ItemQueryException("search.invalidRegex");
            }
            words = [];
            return;
        }
        var plain = new System.Text.StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == ']')
                throw new ItemQueryException("search.invalidExpression");
            if (text[i] != '[')
            {
                plain.Append(text[i]);
                continue;
            }
            var end = text.IndexOf(']', i + 1);
            if (end < 0)
                throw new ItemQueryException("search.invalidExpression");
            ParseTerm(text[(i + 1)..end]);
            i = end;
            plain.Append(' ');
        }
        words = plain.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
    internal void StartQueryBudget() => queryBudget = Stopwatch.StartNew();

    private static void ValidateRange(int? min, int? max)
    {
        if (min < 0 || max < 0 || min > max)
            throw new ItemQueryException("search.invalidRange");
    }
    private void AddBool(bool? value, Func<ItemSearchFacts, bool> predicate)
    {
        if (value.HasValue)
            predicates.Add(x => x.Item.Facts is { } f && predicate(f) == value);
    }
    private void AddEquipment(Func<ItemEquipmentSearchFacts, bool> predicate)
        => predicates.Add(x => x.Item.Facts?.Equipment is { IsValid: true } equipment && predicate(equipment));
    private static void ValidateMateriaRange(int? min, int? max)
    {
        ValidateRange(min, max);
        if (min > 5 || max > 5)
            throw new ItemQueryException("search.invalidRange");
    }
    private void ParseTerm(string term)
    {
        var split = term.Split(':', 2, StringSplitOptions.TrimEntries);
        var key = split[0].ToLowerInvariant();
        var value = split.Length == 2 ? split[1] : "true";
        if (key == "slot")
        {
            if (!Enum.TryParse<ItemEquipmentSlot>(value, true, out var slot) || !Enum.IsDefined(slot)
                || !string.Equals(Enum.GetName(slot), value, StringComparison.OrdinalIgnoreCase))
                throw new ItemQueryException("search.invalidExpression");
            AddEquipment(f => f.Supports(slot));
            return;
        }
        if (key == "materia")
        {
            var range = value.Split('-', 2);
            if (!int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out var min)
                || !int.TryParse(range[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var max))
                throw new ItemQueryException("search.invalidRange");
            ValidateMateriaRange(min, max);
            AddEquipment(f => f.MateriaSlots >= min && f.MateriaSlots <= max);
            return;
        }
        if (key is "level" or "ilvl" or "rarity" or "dyes")
        {
            var range = value.Split('-', 2);
            if (!int.TryParse(range[0], NumberStyles.None, CultureInfo.InvariantCulture, out var min)
                || !int.TryParse(range[^1], NumberStyles.None, CultureInfo.InvariantCulture, out var max) || min > max)
                throw new ItemQueryException("search.invalidRange");
            predicates.Add(x => x.Item.Facts is { } f && (key switch { "level" => (long)f.EquipLevel, "ilvl" => f.ItemLevel, "rarity" => f.Rarity, _ => f.DyeCount }) is var number && number >= min && number <= max);
            return;
        }
        if (key is "job" or "craft")
        {
            if (value.Length == 0 || value == "true")
                throw new ItemQueryException("search.invalidExpression");
            predicates.Add(x => x.Item.Facts is { } f && (key == "job" ? f.Jobs : f.CraftJobs).Split(',').Contains(value, StringComparer.OrdinalIgnoreCase));
            return;
        }
        if (!bool.TryParse(value, out var expected))
            throw new ItemQueryException("search.invalidExpression");
        switch (key)
        {
            case "hq":
                predicates.Add(x => x.Item.CanHq == expected);
                break;
            case "tradable":
                AddBool(expected, f => f.Tradable);
                break;
            case "unique":
                AddBool(expected, f => f.Unique);
                break;
            case "equippable":
                AddBool(expected, f => f.Equippable);
                break;
            case "craftable":
                AddBool(expected, f => f.CraftJobs.Length > 0);
                break;
            case "dyeable":
                AddBool(expected, f => f.DyeCount > 0);
                break;
            case "desynth":
                AddBool(expected, f => f.Desynthesizable);
                break;
            case "overmeld":
                AddEquipment(f => f.AllowsAdvancedMelding == expected);
                break;
            default:
                throw new ItemQueryException("search.invalidExpression");
        }
    }
    public bool Matches(ItemBrowseRow row, Func<uint, string?>? readDescription = null)
    {
        if (includeDescription && queryBudget?.Elapsed >= MaximumQueryScanTime)
            throw new ItemQueryException("search.queryTimeout");
        if (!predicates.All(x => x(row)))
            return false;
        if (exactItemId is { } exactId)
            return row.Key.ItemId == exactId;
        if (regex is not null || phoneticQuery is not null)
        {
            queryBudget ??= Stopwatch.StartNew();
            if (queryBudget.Elapsed >= MaximumQueryScanTime)
                throw new ItemQueryException("search.queryTimeout");
            try
            {
                if (regex?.IsMatch(row.Item.Name) == true
                    || phoneticQuery is not null && row.Item.SearchName?.Matches(phoneticQuery) == true)
                {
                    return true;
                }
                return includeDescription && regex is not null && readDescription is not null
                    && readDescription(row.Key.ItemId) is { Length: > 0 } description && regex.IsMatch(description);
            }
            catch (RegexMatchTimeoutException)
            {
                throw new ItemQueryException("search.regexTimeout");
            }
        }
        string? itemDescription = null;
        var descriptionLoaded = false;
        foreach (var token in words)
        {
            if (uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                if (row.Key.ItemId != id)
                    return false;
                continue;
            }
            if (row.Item.Name.Contains(token, StringComparison.OrdinalIgnoreCase)
                || row.Tags.Any(tag => tag.Contains(token, StringComparison.OrdinalIgnoreCase))
                || row.Item.SearchName?.Matches(token) == true)
                continue;
            if (!includeDescription || readDescription is null)
                return false;
            if (!descriptionLoaded)
            {
                itemDescription = readDescription(row.Key.ItemId);
                descriptionLoaded = true;
            }
            if (itemDescription?.Contains(token, StringComparison.OrdinalIgnoreCase) != true)
                return false;
        }
        return true;
    }
}
