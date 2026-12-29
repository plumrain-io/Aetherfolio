using System.Collections.Frozen;

namespace Aetherfolio.Core;

public sealed record OptimizationTagSelectionLoadResult(IReadOnlySet<Guid> TagIds, bool RecoveredFromBackup);

/// <summary>按角色保存优化排除标签的稳定ID；不保存标签名称、物品结果或库存。</summary>
public sealed class OptimizationTagSelectionStore
{
    public const int MaximumTags = 256;
    private sealed record Selection(IReadOnlyDictionary<Guid, bool> ExcludedTags);
    private readonly CharacterViewStateFile<Selection> file;

    public string FilePath => file.FilePath;
    public string BackupPath => file.BackupPath;

    public OptimizationTagSelectionStore(string path, string scope)
        => file = new(path, scope, Validate);

    public OptimizationTagSelectionLoadResult Load()
    {
        var loaded = file.Load();
        var tags = loaded.Filter is { } value ? value.ExcludedTags.Keys.ToFrozenSet() : FrozenSet<Guid>.Empty;
        return new(tags, loaded.RecoveredFromBackup);
    }

    public void Save(IReadOnlySet<Guid> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (tags.Count > MaximumTags)
        {
            throw new InvalidDataException("Too many optimization exclusion tags.");
        }
        // 对象键表达有界集合，沿用公共视图文件的重复字段/未来schema/分区保护。
        file.Save(new(tags.ToDictionary(id => id, _ => true)));
    }

    private static void Validate(Selection value)
    {
        if (value.ExcludedTags is null || value.ExcludedTags.Count > MaximumTags
            || value.ExcludedTags.Any(x => x.Key == Guid.Empty || !x.Value))
        {
            throw new InvalidDataException("Invalid optimization exclusion tags.");
        }
    }
}
