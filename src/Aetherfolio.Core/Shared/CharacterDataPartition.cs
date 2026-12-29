using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Aetherfolio.Core;

public sealed class InventoryCacheResetException(int resetFiles, IEnumerable<Exception> failures)
    : AggregateException("Inventory cache reset incomplete.", failures)
{
    public int ResetFiles { get; } = resetFiles;
    public int FailedFiles => InnerExceptions.Count;
}

/// <summary>默认只打开当前角色分区。没有经核验的账号归属，绝不猜测同账号或枚举其它分区。</summary>
public sealed partial class CharacterDataPartition(string root)
{
    private readonly string root = Path.GetFullPath(root);
    public bool HasUnassignedLegacy => File.Exists(Path.Combine(root, "personal-data.json"));
    public PersonalDataStore OpenCurrent(ulong currentCharacter)
        => new(Path.Combine(CurrentDirectory(currentCharacter), "personal-data.json"));
    public ItemViewStateStore OpenItemView(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "item-view.json"), Path.GetFileName(directory));
    }
    public NotebookViewStateStore OpenNotebookViews(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "notebook-views.json"), Path.GetFileName(directory));
    }
    public OrganizationRuleStore OpenOrganizationRules(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "organization-rules.json"), Path.GetFileName(directory));
    }
    public OptimizationTagSelectionStore OpenOptimizationTags(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "optimization-tags.json"), Path.GetFileName(directory));
    }
    public RetainerWithdrawalListStore OpenRetainerWithdrawalList(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "withdrawal-list.json"), Path.GetFileName(directory));
    }
    public RetainerCacheStore OpenRetainers(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "retainer-inventory.json"), Path.GetFileName(directory));
    }
    public RetainerMarketCacheStore OpenRetainerMarket(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "retainer-market.json"), Path.GetFileName(directory));
    }
    public RetainerEquipmentCacheStore OpenRetainerEquipment(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "retainer-equipment.json"), Path.GetFileName(directory));
    }
    public RetainerRosterCacheStore OpenRetainerRoster(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "retainer-roster.json"), Path.GetFileName(directory));
    }
    public CharacterInventoryCacheStore OpenInventory(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "inventory.json"), Path.GetFileName(directory));
    }
    public SaddlebagCacheStore OpenSaddlebags(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "saddlebag-inventory.json"), Path.GetFileName(directory));
    }
    /// <summary>只清显式指定的当前角色采集数据；个人策略/密钥/设置和其他分区不在白名单内。</summary>
    public int ClearInventoryCaches(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        var failures = new List<Exception>();
        var cacheFiles = new[]
        {
            "inventory.json",
            "retainer-inventory.json",
            "retainer-roster.json",
            "saddlebag-inventory.json",
            "retainer-market.json",
            "retainer-equipment.json"
        };
        var resetFiles = 0;
        foreach (var name in cacheFiles)
            try
            {
                InventoryCacheFile.Reset(Path.Combine(directory, name));
                resetFiles++;
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        if (failures.Count > 0)
            throw new InventoryCacheResetException(resetFiles, failures);
        return cacheFiles.Length;
    }
    private string CurrentDirectory(ulong currentCharacter)
    {
        if (currentCharacter == 0)
            throw new InvalidOperationException("Character scope is unavailable.");
        Directory.CreateDirectory(root);
        var keyPath = Path.Combine(root, "character-partition.key");
        if (!File.Exists(keyPath))
        {
            var key = RandomNumberGenerator.GetBytes(32);
            try
            {
                using var stream = new FileStream(keyPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                stream.Write(key);
                stream.Flush(true);
            }
            catch (IOException) when (File.Exists(keyPath)) { }
        }
        var secret = File.ReadAllBytes(keyPath);
        if (secret.Length != 32)
            throw new InvalidDataException("Invalid partition key.");
        Span<byte> identity = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(identity, currentCharacter);
        var partition = Convert.ToHexString(HMACSHA256.HashData(secret, identity)).ToLowerInvariant();
        return Path.Combine(root, "characters", partition);
    }
}

public sealed record ResourceAccessScope(ulong ActiveCharacter, string? VerifiedAccount = null)
{
    /// <summary>即使显式允许跨角色，双方账号归属也必须已核验且相同；跨账号始终拒绝。</summary>
    public bool CanInspect(ulong targetCharacter, string? targetVerifiedAccount = null, bool allowOtherCharacters = false)
    {
        if (ActiveCharacter == 0 || targetCharacter == 0)
            return false;
        if (targetCharacter == ActiveCharacter)
            return true;
        return allowOtherCharacters && !string.IsNullOrWhiteSpace(VerifiedAccount)
            && !string.IsNullOrWhiteSpace(targetVerifiedAccount)
            && string.Equals(VerifiedAccount, targetVerifiedAccount, StringComparison.Ordinal);
    }
}
