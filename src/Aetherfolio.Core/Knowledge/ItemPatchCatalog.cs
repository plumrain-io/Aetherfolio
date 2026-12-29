using System.Globalization;
using System.Text.Json;

namespace Aetherfolio.Core;

/// <summary>补充数据中的国际服物品加入版本；不从配方编号、道具ID或当前客户端版本猜测。</summary>
public readonly record struct ItemPatchVersion(decimal Number, string Suffix = "") : IComparable<ItemPatchVersion>
{
    public int CompareTo(ItemPatchVersion other)
        => Number != other.Number ? Number.CompareTo(other.Number) : string.CompareOrdinal(Suffix, other.Suffix);
    public override string ToString() => Number.ToString("0.0#", CultureInfo.InvariantCulture) + Suffix;

    public static bool TryParse(string? value, out ItemPatchVersion patch)
    {
        patch = default;
        if (string.IsNullOrEmpty(value))
            return false;
        var suffix = value[^1] is >= 'a' and <= 'z' ? value[^1..] : "";
        var number = suffix.Length == 0 ? value : value[..^1];
        var dot = number.IndexOf('.', StringComparison.Ordinal);
        if (dot >= 0 && number.Length - dot - 1 > 2)
            return false;
        if (!decimal.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            || parsed <= 0 || parsed >= 100 || parsed * 100 != decimal.Truncate(parsed * 100))
            return false;
        patch = new(parsed, suffix);
        return true;
    }
}

/// <summary>一次读取嵌入映射，压缩为有序连续区间；不持有JSON文档、物品对象或全量字典。</summary>
public sealed class ItemPatchCatalog
{
    private readonly record struct PatchRange(uint Start, uint End, ItemPatchVersion Patch);
    private readonly PatchRange[] ranges;
    public int ItemCount
    {
        get;
    }
    public int RangeCount => ranges.Length;
    private ItemPatchCatalog(PatchRange[] ranges, int count)
    {
        this.ranges = ranges;
        ItemCount = count;
    }

    public static ItemPatchCatalog LoadEmbedded(CancellationToken cancellationToken = default)
    {
        var assembly = typeof(ItemPatchCatalog).Assembly;
        using var items = assembly.GetManifestResourceStream("Aetherfolio.ItemPatches")
            ?? throw new InvalidDataException("Missing item patch data.");
        using var versions = assembly.GetManifestResourceStream("Aetherfolio.PatchNames")
            ?? throw new InvalidDataException("Missing patch version data.");
        return Read(items, versions, cancellationToken);
    }

    public static ItemPatchCatalog Read(Stream items, Stream versions, CancellationToken cancellationToken = default)
    {
        using var versionDocument = JsonDocument.Parse(versions, new()
        {
            MaxDepth = 8
        });
        using var itemDocument = JsonDocument.Parse(items, new()
        {
            MaxDepth = 4
        });
        var patches = new Dictionary<uint, ItemPatchVersion>();
        foreach (var field in versionDocument.RootElement.EnumerateObject())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (patches.Count >= 512 || !uint.TryParse(field.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                || !field.Value.TryGetProperty("version", out var value)
                || !ItemPatchVersion.TryParse(value.GetString(), out var patch) || !patches.TryAdd(id, patch))
                throw new InvalidDataException("Invalid patch version mapping.");
        }
        var rows = new List<(uint Id, ItemPatchVersion Patch)>();
        var seen = new HashSet<uint>();
        foreach (var field in itemDocument.RootElement.EnumerateObject())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (seen.Count >= 200_000 || !uint.TryParse(field.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                || id == 0 || !seen.Add(id) || !field.Value.TryGetUInt32(out var patchId))
                throw new InvalidDataException("Invalid item patch mapping.");
            if (patches.TryGetValue(patchId, out var patch))
                rows.Add((id, patch));
        }
        rows.Sort((a, b) => a.Id.CompareTo(b.Id));
        var result = new List<PatchRange>();
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Count > 0 && result[^1].End != uint.MaxValue && result[^1].End + 1 == row.Id
                && result[^1].Patch == row.Patch)
                result[^1] = result[^1] with
                {
                    End = row.Id
                };
            else
                result.Add(new(row.Id, row.Id, row.Patch));
        }
        return new(result.ToArray(), rows.Count);
    }

    public ItemPatchVersion? Read(uint itemId)
    {
        var lo = 0;
        var hi = ranges.Length - 1;
        while (lo <= hi)
        {
            var mid = lo + (hi - lo) / 2;
            var row = ranges[mid];
            if (itemId < row.Start)
                hi = mid - 1;
            else if (itemId > row.End)
                lo = mid + 1;
            else
                return row.Patch;
        }
        return null;
    }
}
