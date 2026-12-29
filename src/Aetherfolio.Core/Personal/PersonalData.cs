using System.Text.Json;

namespace Aetherfolio.Core;

public sealed record TagDefinition(Guid Id, string Name);
public sealed record SavedItemFilterDefinition(Guid Id, string Name, ItemBrowseFilter Filter);
public sealed record CraftingListEntry(uint RecipeId, int Crafts = 1);

public sealed class CraftingListDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public List<CraftingListEntry> Entries { get; set; } = [];

    public CraftingListDefinition()
    {
    }

    public CraftingListDefinition(Guid id, string name, IEnumerable<CraftingListEntry>? entries = null)
    {
        Id = id;
        Name = name;
        Entries = entries?.ToList() ?? [];
    }
}

public sealed class PersonalItemProfile
{
    public ItemKey Item
    {
        get; set;
    }
    public List<string> Tags { get; set; } = [];
    public string Note { get; set; } = "";
    public bool IsProtected
    {
        get; set;
    }
    public long RetainQuantity
    {
        get; set;
    }
}

public sealed class PersonalData
{
    public PersonalData()
    {
        var list = new CraftingListDefinition();
        CraftingLists = [list];
        ActiveCraftingListId = list.Id;
    }

    public int SchemaVersion { get; set; } = PersonalDataStore.CurrentSchemaVersion;
    public string Locale { get; set; } = "zh-CN";
    public List<PersonalItemProfile> Items { get; set; } = [];
    public List<TagDefinition> TagDefinitions { get; set; } = [];
    public List<SavedItemFilterDefinition> SavedFilters { get; set; } = [];
    public List<uint> RecipeTargets { get; set; } = [];
    public List<ItemKey> DirectPurchaseItems { get; set; } = [];
    public List<CraftingListDefinition> CraftingLists { get; set; } = [];
    public Guid ActiveCraftingListId
    {
        get; set;
    }

    public PersonalItemProfile GetOrCreate(ItemKey item)
    {
        var existing = Items.FirstOrDefault(x => x.Item == item);
        if (existing is not null)
            return existing;
        var profile = new PersonalItemProfile { Item = item };
        Items.Add(profile);
        return profile;
    }
}

public sealed class UnsupportedSchemaVersionException(int version)
    : Exception($"Personal data schema {version} is newer than supported schema {PersonalDataStore.CurrentSchemaVersion}.")
{
    public int Version { get; } = version;
}

public sealed record PersonalDataLoadResult(PersonalData Data, bool RecoveredFromBackup, bool WasMigrated);

public sealed class PersonalDataStore(string path)
{
    public const int CurrentSchemaVersion = 7;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };
    public string FilePath { get; } = Path.GetFullPath(path);
    public string BackupPath => FilePath + ".bak";

    public PersonalDataLoadResult Load()
    {
        CoreTrace.Verbose(1000, "personal.load.begin");
        try
        {
            PersonalDataLoadResult result;
            if (!File.Exists(FilePath))
                result = File.Exists(BackupPath) ? Read(BackupPath, true) : new(new PersonalData(), false, false);
            else
            {
                try
                {
                    result = Read(FilePath, false);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                {
                    // 只恢复损坏内容；未来 schema 是有效数据，绝不能回退后覆盖它。
                    if (!File.Exists(BackupPath))
                        throw;
                    CoreTrace.Warning(1091, "personal.load.recoverBackup");
                    result = Read(BackupPath, true);
                }
            }
            CoreTrace.Verbose(1001, $"personal.load.complete; profiles={result.Data.Items.Count}; recovered={result.RecoveredFromBackup}; migrated={result.WasMigrated}");
            return result;
        }
        catch (Exception ex)
        {
            CoreTrace.Failure(1099, "personal.load.failed", ex);
            throw;
        }
    }

    private static PersonalDataLoadResult Read(string file, bool recovered)
    {
        var json = File.ReadAllText(file);
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Personal data root must be an object.");
        // 序列化器按大小写不敏感读取；版本门禁必须采用相同规则，并拒绝重复字段遮蔽高版本。
        foreach (var field in root.EnumerateObject().Where(x => string.Equals(x.Name, "schemaVersion", StringComparison.OrdinalIgnoreCase)))
            if (field.Value.ValueKind == JsonValueKind.Number && field.Value.TryGetInt32(out var futureVersion) && futureVersion > CurrentSchemaVersion)
                throw new UnsupportedSchemaVersionException(futureVersion);
        var schema = RequiredRootField(root, "schemaVersion", JsonValueKind.Number);
        if (!schema.TryGetInt32(out var version) || version < 1)
            throw new InvalidDataException("Missing or invalid personal data schemaVersion.");
        _ = RequiredRootField(root, "items", JsonValueKind.Array);
        _ = RequiredRootField(root, "locale", JsonValueKind.String);
        if (version >= 3)
            _ = RequiredRootField(root, "tagDefinitions", JsonValueKind.Array);
        if (version >= 4)
            _ = RequiredRootField(root, "savedFilters", JsonValueKind.Array);
        if (version >= 5)
        {
            _ = RequiredRootField(root, "recipeTargets", JsonValueKind.Array);
            _ = RequiredRootField(root, "directPurchaseItems", JsonValueKind.Array);
        }
        string legacyCraftingListName = "";
        List<CraftingListEntry> legacyCraftingList = [];
        if (version >= 6 && version < 7)
        {
            legacyCraftingListName = RequiredRootField(root, "craftingListName", JsonValueKind.String).GetString() ?? "";
            legacyCraftingList = JsonSerializer.Deserialize<List<CraftingListEntry>>(
                RequiredRootField(root, "craftingList", JsonValueKind.Array).GetRawText(), JsonOptions) ?? [];
        }
        if (version >= 7)
        {
            _ = RequiredRootField(root, "craftingLists", JsonValueKind.Array);
            _ = RequiredRootField(root, "activeCraftingListId", JsonValueKind.String);
        }
        var data = JsonSerializer.Deserialize<PersonalData>(json, JsonOptions)
            ?? throw new InvalidDataException("Empty personal data.");
        // v3 把旧标签汇入公共注册表；保留物品/HQ身份和策略，旧文件只在显式保存时写回。
        if (version < 3)
            TagRegistry.ImportLegacy(data);
        // v4 新增按角色保存的检索条件。旧版本没有此信息，迁移为空集合，不合成任何筛选。
        if (version < 4)
            data.SavedFilters = [];
        // v5 将现有的“首次制作”选中项与直接采购覆盖放入角色分区数据；不变造数量或游戏进度。
        if (version < 5)
        {
            data.RecipeTargets = [];
            data.DirectPurchaseItems = [];
        }
        if (version < 7)
        {
            var list = new CraftingListDefinition(Guid.NewGuid(), legacyCraftingListName, legacyCraftingList);
            data.CraftingLists = [list];
            data.ActiveCraftingListId = list.Id;
        }
        data.SchemaVersion = CurrentSchemaVersion;
        Validate(data);
        return new(data, recovered, version != CurrentSchemaVersion);
    }

    private static JsonElement RequiredRootField(JsonElement root, string name, JsonValueKind kind)
    {
        var fields = root.EnumerateObject().Where(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (fields.Length != 1 || fields[0].Value.ValueKind != kind)
            throw new InvalidDataException($"Missing, duplicated or invalid personal data field: {name}.");
        return fields[0].Value;
    }

    public void Save(PersonalData data)
    {
        CoreTrace.Verbose(1100, "personal.save.begin");
        try
        {
            SaveCore(data);
            CoreTrace.Verbose(1101, $"personal.save.complete; profiles={data.Items.Count}; schema={data.SchemaVersion}");
        }
        catch (Exception ex)
        {
            CoreTrace.Failure(1199, "personal.save.failed", ex);
            throw;
        }
    }

    private void SaveCore(PersonalData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.SchemaVersion != CurrentSchemaVersion)
            throw new UnsupportedSchemaVersionException(data.SchemaVersion);
        Validate(data);
        // 备份同样可能来自新版插件；不允许旧版用一个空对象遮蔽或覆盖它。
        if (File.Exists(BackupPath))
        {
            try
            {
                _ = Read(BackupPath, true);
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException) { }
        }
        var directory = Path.GetDirectoryName(FilePath)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(FilePath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, data, JsonOptions);
                stream.Flush(true);
            }
            if (File.Exists(FilePath))
            {
                // 即使调用者没有先 Load，也保护高版本文件，避免旧插件重启后静默降级覆盖。
                var existingIsValid = true;
                try
                {
                    _ = Read(FilePath, false);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                {
                    existingIsValid = false;
                }
                if (!existingIsValid)
                {
                    // 恢复后的第一次保存保留可用备份，并另外保全损坏原件供排查。
                    File.Copy(FilePath, FilePath + $".corrupt.{Guid.NewGuid():N}");
                    File.Replace(temporary, FilePath, null);
                }
                else
                    File.Replace(temporary, FilePath, BackupPath);
            }
            else
                File.Move(temporary, FilePath);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    private static void Validate(PersonalData data)
    {
        if (data.Items is null || data.Locale is null)
            throw new InvalidDataException("Missing personal data fields.");
        if (data.SavedFilters is null || data.RecipeTargets is null || data.DirectPurchaseItems is null
            || data.CraftingLists is null)
            throw new InvalidDataException("Missing personal collections.");
        if (data.Items.Any(x => x is null || x.Item.ItemId == 0 || x.Tags is null || x.Note is null || x.RetainQuantity < 0))
            throw new InvalidDataException("Invalid personal item policy.");
        if (data.Items.Select(x => x.Item).Distinct().Count() != data.Items.Count)
            throw new InvalidDataException("Duplicate item policy identity.");
        TagRegistry.Validate(data);
        SavedItemFilterRegistry.Validate(data);
        if (data.RecipeTargets.Count > 20000 || data.RecipeTargets.Any(x => x == 0)
            || data.RecipeTargets.Distinct().Count() != data.RecipeTargets.Count)
            throw new InvalidDataException("Invalid saved recipe targets.");
        if (data.DirectPurchaseItems.Count > 10000 || data.DirectPurchaseItems.Any(x => x.ItemId == 0)
            || data.DirectPurchaseItems.Distinct().Count() != data.DirectPurchaseItems.Count)
            throw new InvalidDataException("Invalid direct purchase overrides.");
        if (data.CraftingLists.Count is < 1 or > 100 || data.CraftingLists.Any(x => x is null
            || x.Id == Guid.Empty || x.Name is null || x.Name.Length > UserInputLimits.CraftingListName || x.Entries is null
            || x.Entries.Count > 20000
            || x.Entries.Any(entry => entry is null || entry.RecipeId == 0 || entry.Crafts is < 1 or > UserInputLimits.MaximumCrafts)
            || x.Entries.Select(entry => entry.RecipeId).Distinct().Count() != x.Entries.Count))
            throw new InvalidDataException("Invalid crafting lists.");
        if (data.CraftingLists.Sum(x => x.Entries.Count) > 20000)
            throw new InvalidDataException("Crafting list entry budget exceeded.");
        if (data.CraftingLists.Select(x => x.Id).Distinct().Count() != data.CraftingLists.Count
            || data.CraftingLists.Select(x => x.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != data.CraftingLists.Count
            || !data.CraftingLists.Any(x => x.Id == data.ActiveCraftingListId))
            throw new InvalidDataException("Invalid active crafting list.");
    }
}
