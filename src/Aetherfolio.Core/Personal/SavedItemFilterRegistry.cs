namespace Aetherfolio.Core;

/// <summary>与手动标签分离的检索条件注册表；名称用于管理，匹配条件保存在当前角色个人数据中。</summary>
public static class SavedItemFilterRegistry
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// <summary>只比较可保存的条件与排序，不含名称/ID。不同表达式不推断逻辑等价。</summary>
    public static bool Equivalent(ItemBrowseFilter left, ItemBrowseFilter right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        // 空选项与全默认选项具有相同语义；标签匹配本身不区分大小写。
        // 正则中的空格、大小写等可能影响表达式语义，正文必须原样比较。
        return left with
        {
            Options = left.Options ?? new(),
            Tag = ""
        }
            == right with
            {
                Options = right.Options ?? new(),
                Tag = ""
            }
            && Names.Equals(left.Tag, right.Tag);
    }

    public static SavedItemFilterDefinition Create(PersonalData data, string name, ItemBrowseFilter filter)
    {
        ArgumentNullException.ThrowIfNull(data);
        ValidateFilter(filter);
        ValidateTag(data, filter.Tag);
        name = Normalize(name);
        if (data.SavedFilters.Any(x => Names.Equals(x.Name, name)))
            throw new InvalidDataException("Duplicate saved filter name.");
        var saved = new SavedItemFilterDefinition(Guid.NewGuid(), name, filter);
        data.SavedFilters.Add(saved);
        return saved;
    }

    public static void Rename(PersonalData data, Guid id, string name)
    {
        ArgumentNullException.ThrowIfNull(data);
        name = Normalize(name);
        var saved = data.SavedFilters.Single(x => x.Id == id);
        if (data.SavedFilters.Any(x => x.Id != id && Names.Equals(x.Name, name)))
            throw new InvalidDataException("Duplicate saved filter name.");
        data.SavedFilters[data.SavedFilters.IndexOf(saved)] = saved with
        {
            Name = name
        };
    }

    public static void Delete(PersonalData data, Guid id)
    {
        ArgumentNullException.ThrowIfNull(data);
        data.SavedFilters.Remove(data.SavedFilters.Single(x => x.Id == id));
    }

    public static void Validate(PersonalData data)
    {
        if (data.SavedFilters is null || data.SavedFilters.Any(x => x is null || x.Id == Guid.Empty || x.Name is null || x.Filter is null
            || Normalize(x.Name) != x.Name)
            || data.SavedFilters.Select(x => x.Id).Distinct().Count() != data.SavedFilters.Count
            || data.SavedFilters.Select(x => x.Name).Distinct(Names).Count() != data.SavedFilters.Count)
            throw new InvalidDataException("Invalid saved item filters.");
        foreach (var saved in data.SavedFilters)
        {
            ValidateFilter(saved.Filter);
            ValidateTag(data, saved.Filter.Tag);
        }
    }

    private static void ValidateFilter(ItemBrowseFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.Text is null || filter.Text.Length > UserInputLimits.SearchExpression || filter.Category is null || filter.Tag is null
            || !Enum.IsDefined(filter.Scope) || !Enum.IsDefined(filter.Quality) || !Enum.IsDefined(filter.Policy) || !Enum.IsDefined(filter.Sort)
            || !Enum.IsDefined(filter.Source)
            || filter.MinQuantity < 0 || filter.MaxQuantity < 0 || filter.MinQuantity > filter.MaxQuantity
            || filter.Status.HasValue && !Enum.IsDefined(filter.Status.Value)
            || filter.Options is { MinLevel: < 0 } or { MaxLevel: < 0 } or { MinItemLevel: < 0 } or { MaxItemLevel: < 0 }
            || filter.Options is { MinLevel: not null, MaxLevel: not null } options && options.MinLevel > options.MaxLevel
            || filter.Options is { MinItemLevel: not null, MaxItemLevel: not null } itemLevel && itemLevel.MinItemLevel > itemLevel.MaxItemLevel)
            throw new InvalidDataException("Invalid saved item filter conditions.");
        try
        {
            _ = new ItemSearchExpression(filter.Text, filter.UseRegex, filter.Options);
        }
        catch (ItemQueryException)
        {
            throw new InvalidDataException("Invalid saved item filter expression.");
        }
    }

    private static void ValidateTag(PersonalData data, string tag)
    {
        if (tag.Length > 0 && !data.TagDefinitions.Any(x => Names.Equals(x.Name, tag)))
            throw new InvalidDataException("Saved item filter refers to an unknown tag.");
    }

    private static string Normalize(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        name = name.Trim();
        if (name.Length is < 1 or > UserInputLimits.SavedFilterName || name.Any(char.IsControl))
            throw new InvalidDataException("Invalid saved filter name.");
        return name;
    }
}
