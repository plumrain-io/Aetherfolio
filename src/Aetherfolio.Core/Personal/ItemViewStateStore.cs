namespace Aetherfolio.Core;

/// <summary>角色分区内的轻量检索状态，与个人策略及可清理的库存文件分开保存。</summary>
public sealed class ItemViewStateStore
{
    public const int CurrentSchemaVersion = CharacterViewStateFile<ItemBrowseFilter>.CurrentSchemaVersion;
    public const int MaximumBytes = CharacterViewStateFile<ItemBrowseFilter>.MaximumBytes;
    private readonly CharacterViewStateFile<ItemBrowseFilter> file;
    public string FilePath => file.FilePath;
    public string BackupPath => file.BackupPath;
    public ItemViewStateStore(string path, string scope) => file = new(path, scope, Validate);
    public ViewStateLoadResult<ItemBrowseFilter> Load() => file.Load();
    public void Save(ItemBrowseFilter filter, ViewPageCursor? cursor = null) => file.Save(filter, cursor);

    public static void Validate(ItemBrowseFilter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (filter.Text is null || filter.Text.Length > UserInputLimits.SearchExpression || filter.Category is null || filter.Category.Length > 256
            || filter.Tag is null || filter.Tag.Length > 64 || !Enum.IsDefined(filter.Scope)
            || !Enum.IsDefined(filter.Quality) || !Enum.IsDefined(filter.Policy) || !Enum.IsDefined(filter.Sort)
            || !Enum.IsDefined(filter.Source) || filter.Status is { } quality && !Enum.IsDefined(quality)
            || filter.MinQuantity < 0 || filter.MaxQuantity < 0 || filter.MinQuantity > filter.MaxQuantity)
            throw new InvalidDataException("Invalid item view conditions.");
        var options = filter.Options ?? new();
        if (!ValidRange(options.MinLevel, options.MaxLevel) || !ValidRange(options.MinItemLevel, options.MaxItemLevel)
            || !ValidRange(options.MinMateriaSlots, options.MaxMateriaSlots)
            || options.MinMateriaSlots > 5 || options.MaxMateriaSlots > 5)
            throw new InvalidDataException("Invalid item view ranges.");
        // 保留尚未修正的正则正文；这里只验证结构，不执行或编译查询。
    }
    private static bool ValidRange(int? min, int? max) => !(min < 0 || max < 0 || min > max);
}
