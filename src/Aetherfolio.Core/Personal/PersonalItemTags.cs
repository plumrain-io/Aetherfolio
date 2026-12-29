namespace Aetherfolio.Core;

/// <summary>对单个物品品质维护角色标签；调用方负责通过个人数据事务持久化。</summary>
public static class PersonalItemTags
{
    public static void Set(PersonalData data, ItemKey item, Guid tagId, bool assigned)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (item.ItemId == 0)
            throw new InvalidDataException("Invalid item identity.");
        var tag = data.TagDefinitions.Single(x => x.Id == tagId);
        var profile = data.Items.SingleOrDefault(x => x.Item == item);
        if (assigned)
        {
            profile ??= data.GetOrCreate(item);
            if (!profile.Tags.Contains(tag.Name, StringComparer.OrdinalIgnoreCase))
                profile.Tags.Add(tag.Name);
            return;
        }

        if (profile is null)
            return;
        profile.Tags.RemoveAll(x => string.Equals(x, tag.Name, StringComparison.OrdinalIgnoreCase));
        // 移除最后一个标签后，不留下会让“全部标记”出现空行的个人资料。
        if (profile.Tags.Count == 0 && profile.Note.Length == 0 && !profile.IsProtected && profile.RetainQuantity == 0)
            data.Items.Remove(profile);
    }

    /// <summary>创建新公共标签或复用同名标签，并只赋给指定品质。</summary>
    public static TagDefinition CreateAndAssign(PersonalData data, ItemKey item, string name)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (item.ItemId == 0)
            throw new InvalidDataException("Invalid item identity.");
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException("Invalid tag name.");
        var normalized = name.Trim();
        var tag = data.TagDefinitions.FirstOrDefault(x => string.Equals(x.Name, normalized, StringComparison.OrdinalIgnoreCase))
            ?? TagRegistry.Create(data, normalized);
        var profile = data.GetOrCreate(item);
        if (!profile.Tags.Contains(tag.Name, StringComparer.OrdinalIgnoreCase))
            profile.Tags.Add(tag.Name);
        return tag;
    }
}
