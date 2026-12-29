using System.Globalization;

namespace Aetherfolio.Core;

public sealed record RetainerWithdrawalListLoadResult(IReadOnlyList<RetainerWithdrawalItem> Items, bool RecoveredFromBackup);

/// <summary>只保存当前角色的提取需求，不保存运行任务、原生槽位或任何操作重放信息。</summary>
public sealed class RetainerWithdrawalListStore
{
    private sealed record SavedList(IReadOnlyDictionary<string, long> Items);
    private readonly CharacterViewStateFile<SavedList> file;
    public string FilePath => file.FilePath;
    public string BackupPath => file.BackupPath;

    public RetainerWithdrawalListStore(string path, string scope) => file = new(path, scope, Validate);

    public RetainerWithdrawalListLoadResult Load()
    {
        var loaded = file.Load();
        return new(loaded.Filter is { } list ? Decode(list) : Array.Empty<RetainerWithdrawalItem>(), loaded.RecoveredFromBackup);
    }

    public void Save(IEnumerable<RetainerWithdrawalItem> items)
    {
        var rows = RetainerWithdrawalList.Validate(items);
        file.Save(new(rows.ToDictionary(x => x.ItemId.ToString(CultureInfo.InvariantCulture) + (x.Hq ? ":hq" : ":nq"), x => x.Quantity)));
    }

    private static IReadOnlyList<RetainerWithdrawalItem> Decode(SavedList list)
    {
        if (list.Items is null || list.Items.Count > RetainerWithdrawalList.MaximumEntries)
            throw new InvalidDataException("Invalid withdrawal list.");
        var rows = new List<RetainerWithdrawalItem>(list.Items.Count);
        foreach (var (key, quantity) in list.Items)
        {
            var parts = key.Split(':');
            if (parts.Length != 2 || !uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                || id < 2 || parts[0] != id.ToString(CultureInfo.InvariantCulture) || parts[1] is not ("nq" or "hq")
                || quantity is < 1 or > RetainerWithdrawalList.MaximumQuantity)
                throw new InvalidDataException("Invalid withdrawal list entry.");
            rows.Add(new(id, quantity, parts[1] == "hq"));
        }
        return RetainerWithdrawalList.Validate(rows);
    }

    private static void Validate(SavedList list) => _ = Decode(list);
}
