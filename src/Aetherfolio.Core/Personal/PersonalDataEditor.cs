namespace Aetherfolio.Core;

public static class PersonalDataEditor
{
    public static List<string> ParseTags(string tags) => tags.Split([',', '，'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static bool Matches(PersonalData data, ItemKey item, string tags, string note, bool protect, long retain)
    {
        var saved = data.Items.FirstOrDefault(x => x.Item == item);
        return new HashSet<string>(saved?.Tags ?? [], StringComparer.OrdinalIgnoreCase).SetEquals(ParseTags(tags))
            && (saved?.Note ?? "") == note && (saved?.IsProtected ?? false) == protect && (saved?.RetainQuantity ?? 0) == retain;
    }

    /// <summary>先在副本编辑并持久化，成功后调用者才接收新状态；失败保留原内存策略。</summary>
    public static PersonalData SaveChanges(PersonalData current, Action<PersonalData> edit, Action<PersonalData> persist)
    {
        var candidate = new PersonalData
        {
            SchemaVersion = current.SchemaVersion,
            Locale = current.Locale,
            TagDefinitions = [.. current.TagDefinitions],
            SavedFilters = [.. current.SavedFilters],
            RecipeTargets = [.. current.RecipeTargets],
            DirectPurchaseItems = [.. current.DirectPurchaseItems],
            CraftingLists = current.CraftingLists.Select(list => new CraftingListDefinition(
                list.Id,
                list.Name,
                list.Entries)).ToList(),
            ActiveCraftingListId = current.ActiveCraftingListId,
            Items = current.Items.Select(x => new PersonalItemProfile
            {
                Item = x.Item,
                Tags = [.. x.Tags],
                Note = x.Note,
                IsProtected = x.IsProtected,
                RetainQuantity = x.RetainQuantity
            }).ToList()
        };
        edit(candidate);
        persist(candidate);
        return candidate;
    }
}
