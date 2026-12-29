using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    public HashSet<uint> SelectedCraftingRecipes => RecipePage.Checked;
    public long CraftingListRevision
    {
        get; private set;
    }
    public IReadOnlyList<CraftingListDefinition> CraftingLists => Personal.CraftingLists;
    public Guid ActiveCraftingListId => Personal.ActiveCraftingListId;
    public CraftingListDefinition? ActiveCraftingList
        => Personal.CraftingLists.FirstOrDefault(x => x.Id == Personal.ActiveCraftingListId);

    public void SetCraftingRecipeSelection(IEnumerable<uint> recipeIds, bool selected)
    {
        if (disposed)
            return;
        var ids = recipeIds.Where(id => id > 0).ToHashSet();
        if (selected)
            SelectedCraftingRecipes.UnionWith(ids);
        else
            SelectedCraftingRecipes.ExceptWith(ids);
    }

    public void ClearCraftingRecipeSelection() => SelectedCraftingRecipes.Clear();

    public bool AddCraftingRecipes(IEnumerable<uint> recipeIds)
        => AddCraftingRecipes(recipeIds, Personal.ActiveCraftingListId);

    public bool AddCraftingRecipes(IEnumerable<uint> recipeIds, Guid listId)
    {
        if (disposed || !CanSave || store is null || !session.CanRead || PolicyDirty)
            return false;
        var list = Personal.CraftingLists.FirstOrDefault(x => x.Id == listId);
        if (list is null)
            return false;
        var selected = recipeIds.ToHashSet();
        var additions = Game.Recipes.Where(x => selected.Contains(x.Id)).Select(x => x.Id).Distinct().ToArray();
        if (additions.Length == 0)
            return false;
        var merged = list.Entries.ToDictionary(x => x.RecipeId, x => x.Crafts);
        foreach (var id in additions)
            merged.TryAdd(id, 1);
        return SaveCraftingListEntries(listId, merged.Select(x => new CraftingListEntry(x.Key, x.Value)));
    }

    public bool SaveCraftingListEntries(Guid listId, IEnumerable<CraftingListEntry> entries)
    {
        if (disposed || !CanSave || store is null || !session.CanRead || PolicyDirty)
            return false;
        var current = Personal.CraftingLists.FirstOrDefault(x => x.Id == listId);
        if (current is null)
            return false;
        var validated = entries.GroupBy(x => x.RecipeId).Select(x => x.Last()).OrderBy(x => x.RecipeId).ToList();
        var validIds = Game.Recipes.Count == 0 ? null : Game.Recipes.Select(x => x.Id).ToHashSet();
        validIds?.UnionWith(current.Entries.Select(x => x.RecipeId));
        var otherEntries = Personal.CraftingLists.Where(x => x.Id != listId).Sum(x => x.Entries.Count);
        if (validated.Count > 20000
            || otherEntries + validated.Count > 20000)
        {
            NoticeKey = "craftingList.entryLimit";
            Trace.Event("craftingList.rejected",
                $"reason=entryBudget;otherEntries={otherEntries};targetEntries={validated.Count};limit=20000");
            return false;
        }
        if (validated.Any(x => x.RecipeId == 0 || x.Crafts is < 1 or > UserInputLimits.MaximumCrafts
            || validIds is not null && !validIds.Contains(x.RecipeId)))
        {
            NoticeKey = "craftingList.invalid";
            return false;
        }
        try
        {
            Personal = PersonalDataEditor.SaveChanges(Personal, data =>
            {
                var target = data.CraftingLists.Single(x => x.Id == listId);
                target.Entries = validated;
            }, store.Save);
            CraftingListRevision++;
            Recovered = false;
            NoticeKey = null;
            Trace.Event("craftingList.saved", $"list={listId};recipes={validated.Count}");
            return true;
        }
        catch (Exception ex)
        {
            Fail("craftingList.save", ex);
            return false;
        }
    }

    public bool RenameCraftingList(Guid listId, string name)
    {
        if (disposed || !CanSave || store is null || !session.CanRead || PolicyDirty)
            return false;
        var list = Personal.CraftingLists.FirstOrDefault(x => x.Id == listId);
        if (list is null)
            return false;
        var normalizedName = name.Trim();
        if (normalizedName.Length is 0 or > UserInputLimits.CraftingListName || normalizedName.Any(char.IsControl))
        {
            NoticeKey = "craftingList.invalidName";
            return false;
        }
        if (Personal.CraftingLists.Any(x => x.Id != listId
            && string.Equals(x.Name.Trim(), normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            NoticeKey = "craftingList.duplicate";
            return false;
        }
        if (list.Name == normalizedName)
            return true;
        try
        {
            Personal = PersonalDataEditor.SaveChanges(Personal, data =>
                data.CraftingLists.Single(x => x.Id == listId).Name = normalizedName, store.Save);
            CraftingListRevision++;
            Recovered = false;
            NoticeKey = null;
            Trace.Event("craftingList.renamed", $"list={listId}");
            return true;
        }
        catch (Exception ex)
        {
            Fail("craftingList.rename", ex);
            return false;
        }
    }

    public bool DeleteCraftingList(Guid listId)
    {
        if (disposed || !CanSave || store is null || !session.CanRead || PolicyDirty
            || !Personal.CraftingLists.Any(x => x.Id == listId))
            return false;
        try
        {
            Personal = PersonalDataEditor.SaveChanges(Personal, data =>
            {
                var index = data.CraftingLists.FindIndex(x => x.Id == listId);
                data.CraftingLists.RemoveAt(index);
                // 个人数据始终保留一个可用清单；最后一份删除后新建空白默认清单。
                if (data.CraftingLists.Count == 0)
                    data.CraftingLists.Add(new CraftingListDefinition());
                if (data.ActiveCraftingListId == listId)
                    data.ActiveCraftingListId = data.CraftingLists[Math.Min(index, data.CraftingLists.Count - 1)].Id;
            }, store.Save);
            CraftingListRevision++;
            Recovered = false;
            NoticeKey = null;
            Trace.Event("craftingList.deleted", $"list={listId}");
            return true;
        }
        catch (Exception ex)
        {
            Fail("craftingList.delete", ex);
            return false;
        }
    }

    public bool SetActiveCraftingList(Guid listId)
    {
        if (disposed || !CanSave || store is null || !session.CanRead || PolicyDirty
            || !Personal.CraftingLists.Any(x => x.Id == listId)
            || Personal.ActiveCraftingListId == listId)
            return false;
        try
        {
            Personal = PersonalDataEditor.SaveChanges(Personal, data => data.ActiveCraftingListId = listId, store.Save);
            CraftingListRevision++;
            NoticeKey = null;
            Trace.Event("craftingList.active", $"list={listId}");
            return true;
        }
        catch (Exception ex)
        {
            Fail("craftingList.active", ex);
            return false;
        }
    }

    public bool CreateCraftingList(string name, out Guid listId)
    {
        listId = Guid.Empty;
        if (disposed || !CanSave || store is null || !session.CanRead || PolicyDirty)
            return false;
        var normalizedName = name.Trim();
        if (normalizedName.Length is 0 or > UserInputLimits.CraftingListName || normalizedName.Any(char.IsControl))
        {
            NoticeKey = "craftingList.invalidName";
            return false;
        }
        if (Personal.CraftingLists.Any(x => string.Equals(x.Name.Trim(), normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            NoticeKey = "craftingList.duplicate";
            return false;
        }
        if (Personal.CraftingLists.Count >= 100)
        {
            NoticeKey = "craftingList.limit";
            return false;
        }
        var newListId = Guid.NewGuid();
        listId = newListId;
        try
        {
            Personal = PersonalDataEditor.SaveChanges(Personal, data =>
            {
                data.CraftingLists.Add(new CraftingListDefinition(newListId, normalizedName));
                data.ActiveCraftingListId = newListId;
            }, store.Save);
            CraftingListRevision++;
            Recovered = false;
            NoticeKey = null;
            Trace.Event("craftingList.created", $"list={listId}");
            return true;
        }
        catch (Exception ex)
        {
            listId = Guid.Empty;
            Fail("craftingList.create", ex);
            return false;
        }
    }

    public bool ClearActiveCraftingList()
    {
        var list = ActiveCraftingList;
        return list is not null && list.Entries.Count > 0
            && SaveCraftingListEntries(list.Id, []);
    }
}
