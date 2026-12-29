namespace Aetherfolio.Core;

public sealed record TagUsage(int ReferencedItems, int SavedFilters, int? HeldItems);

/// <summary>插件内公共标签；改名/删除和所有引用在同一份持久化事务中完成。</summary>
public static class TagRegistry
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    public static bool IsValidName(string? value)
    {
        var name = value?.Trim();
        return name is { Length: > 0 and <= UserInputLimits.TagName }
            && !name.Any(char.IsControl) && name.IndexOfAny([',', '，']) < 0;
    }
    public static TagDefinition Create(PersonalData data, string name)
    {
        name = Normalize(name);
        ValidateNewName(name);
        if (data.TagDefinitions.Any(x => Names.Equals(x.Name, name)))
            throw new InvalidDataException("Duplicate tag name.");
        var tag = new TagDefinition(Guid.NewGuid(), name);
        data.TagDefinitions.Add(tag);
        return tag;
    }
    public static void Rename(PersonalData data, Guid id, string name)
    {
        name = Normalize(name);
        ValidateNewName(name);
        var tag = data.TagDefinitions.Single(x => x.Id == id);
        if (data.TagDefinitions.Any(x => x.Id != id && Names.Equals(x.Name, name)))
            throw new InvalidDataException("Duplicate tag name.");
        data.TagDefinitions[data.TagDefinitions.IndexOf(tag)] = tag with
        {
            Name = name
        };
        foreach (var item in data.Items)
            item.Tags = item.Tags.Select(x => Names.Equals(x, tag.Name) ? name : x).ToList();
        foreach (var saved in data.SavedFilters.Where(x => Names.Equals(x.Filter.Tag, tag.Name)).ToArray())
            data.SavedFilters[data.SavedFilters.IndexOf(saved)] = saved with
            {
                Filter = saved.Filter with
                {
                    Tag = name
                }
            };
    }
    public static int ReferenceCount(PersonalData data, Guid id)
    {
        var name = data.TagDefinitions.Single(x => x.Id == id).Name;
        return data.Items.Count(x => x.Tags.Contains(name, Names));
    }
    public static void Delete(PersonalData data, Guid id)
    {
        var tag = data.TagDefinitions.Single(x => x.Id == id);
        foreach (var item in data.Items)
            item.Tags.RemoveAll(x => Names.Equals(x, tag.Name));
        // 标签条件在同一事务中清空，保留筛选的其余条件，并阻止同名新标签意外重启旧条件。
        foreach (var saved in data.SavedFilters.Where(x => Names.Equals(x.Filter.Tag, tag.Name)).ToArray())
            data.SavedFilters[data.SavedFilters.IndexOf(saved)] = saved with
            {
                Filter = saved.Filter with
                {
                    Tag = ""
                }
            };
        data.TagDefinitions.Remove(tag);
    }
    public static int SavedFilterReferenceCount(PersonalData data, Guid id)
    {
        var name = data.TagDefinitions.Single(x => x.Id == id).Name;
        return data.SavedFilters.Count(x => Names.Equals(x.Filter.Tag, name));
    }
    /// <summary>一次遍历构造标签管理表所需的数据；UI 可按不可变数据版本缓存此结果。</summary>
    public static IReadOnlyDictionary<Guid, TagUsage> Usage(PersonalData data, InventorySnapshot snapshot)
    {
        var ids = data.TagDefinitions.ToDictionary(x => x.Name, x => x.Id, Names);
        var referenced = data.TagDefinitions.ToDictionary(x => x.Id, _ => new HashSet<ItemKey>());
        var held = data.TagDefinitions.ToDictionary(x => x.Id, _ => new HashSet<ItemKey>());
        var filterCounts = data.TagDefinitions.ToDictionary(x => x.Id, _ => 0);
        var canCountHeld = snapshot.Quality == DataQuality.Fresh && snapshot.IsComplete;
        foreach (var item in data.Items)
        {
            foreach (var name in item.Tags.Distinct(Names))
            {
                if (!ids.TryGetValue(name, out var id))
                    continue;
                referenced[id].Add(item.Item);
                if (canCountHeld && snapshot.GetCount(item.Item).Quantity is > 0)
                    held[id].Add(item.Item);
            }
        }
        foreach (var filter in data.SavedFilters)
            if (ids.TryGetValue(filter.Filter.Tag, out var id))
                filterCounts[id]++;
        return data.TagDefinitions.ToDictionary(tag => tag.Id, tag => new TagUsage(
            referenced[tag.Id].Count, filterCounts[tag.Id], canCountHeld ? held[tag.Id].Count : null));
    }
    public static void Assign(PersonalData data, ItemKey item, IEnumerable<Guid> ids)
        => data.GetOrCreate(item).Tags = ids.Distinct().Select(id => data.TagDefinitions.Single(x => x.Id == id).Name).ToList();

    public static void ImportLegacy(PersonalData data)
    {
        if (data.Items is null || data.Items.Any(x => x is null || x.Tags is null || x.Tags.Any(t => t is null)))
            throw new InvalidDataException("Invalid legacy tags.");
        data.TagDefinitions = [];
        foreach (var item in data.Items)
        {
            var tags = new List<string>();
            foreach (var original in item.Tags.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                var name = Normalize(original);
                // 旧数据的较长名称继续可读；新建与显式改名执行当前业务上限。
                var tag = data.TagDefinitions.FirstOrDefault(x => Names.Equals(x.Name, name));
                if (tag is null)
                {
                    tag = new(Guid.NewGuid(), name);
                    data.TagDefinitions.Add(tag);
                }
                if (!tags.Contains(tag.Name, Names))
                    tags.Add(tag.Name);
            }
            item.Tags = tags;
        }
    }
    public static void Validate(PersonalData data)
    {
        if (data.TagDefinitions is null || data.TagDefinitions.Any(x => x is null || x.Id == Guid.Empty || x.Name is null || Normalize(x.Name) != x.Name)
            || data.TagDefinitions.Select(x => x.Id).Distinct().Count() != data.TagDefinitions.Count
            || data.TagDefinitions.Select(x => x.Name).Distinct(Names).Count() != data.TagDefinitions.Count)
            throw new InvalidDataException("Invalid tag registry.");
        var registered = data.TagDefinitions.Select(x => x.Name).ToHashSet(Names);
        if (data.Items.Any(x => x.Tags.Any(t => t is null || !registered.Contains(t)) || x.Tags.Distinct(Names).Count() != x.Tags.Count))
            throw new InvalidDataException("Invalid tag references.");
    }
    private static string Normalize(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        name = name.Trim();
        if (name.Length == 0 || name.Any(char.IsControl) || name.IndexOfAny([',', '，']) >= 0)
            throw new InvalidDataException("Invalid tag name.");
        return name;
    }

    private static void ValidateNewName(string name)
    {
        if (!IsValidName(name))
            throw new InvalidDataException("Invalid tag name.");
    }
}
