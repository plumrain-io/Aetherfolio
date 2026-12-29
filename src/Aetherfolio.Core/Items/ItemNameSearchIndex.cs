using System.Globalization;
using System.Text;

namespace Aetherfolio.Core;

/// <summary>只保存派生查询音节，不替换游戏名称。多音字按字符分支匹配，不展开笛卡尔积。</summary>
public sealed class ItemNameSearchName
{
    private readonly string[][] readings;
    private readonly int[] syllableSlots;
    private readonly int maximumSpellingLength;
    internal ItemNameSearchName(string[][] readings, int[] syllableSlots)
    {
        this.readings = readings;
        this.syllableSlots = syllableSlots;
        foreach (var slot in syllableSlots)
        {
            var length = 0;
            foreach (var spelling in readings[slot])
                length = Math.Max(length, spelling.Length);
            maximumSpellingLength = checked(maximumSpellingLength + length);
        }
    }

    public bool Matches(string query)
    {
        if (!IsPhoneticQuery(query))
            return false;
        Span<char> pattern = stackalloc char[query.Length];
        var literals = 0;
        var length = 0;
        for (var i = 0; i < query.Length; i++)
        {
            // 连续*等价于一个，避免人为拉长的通配符扩大状态向量。
            if (query[i] == '*' && length > 0 && pattern[length - 1] == '*')
                continue;
            pattern[length++] = char.ToLowerInvariant(query[i]);
            if (query[i] != '*')
                literals++;
        }
        if (literals > maximumSpellingLength)
            return false;
        // 每个音节独立选择首字母或全拼，查询可从任意字符开始并在中途结束。
        // “灵银块”既支持 lyinkuai，也支持用 l*yinkuai 显式省略一段拼音。
        return MatchesPattern(pattern[..length]);
    }
    public static bool IsPhoneticQuery(string query)
    {
        if (string.IsNullOrEmpty(query) || query.Length > 512)
            return false;
        var hasLetter = false;
        foreach (var character in query)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character != '*')
                return false;
            hasLetter |= char.IsAsciiLetter(character);
        }
        return hasLetter;
    }

    private bool MatchesPattern(ReadOnlySpan<char> query)
    {
        // 四个有界状态向量随本次匹配离开栈；不按物品分配队列/集合，也不持久化查询。
        // 空间仅随查询长度增长，最长512字符时为2052字节，读音分支不做笛卡尔积。
        var size = query.Length + 1;
        Span<bool> states = stackalloc bool[size * 4];
        states.Clear();
        var boundary = states[..size];
        var following = states.Slice(size, size);
        var branch = states.Slice(size * 2, size);
        var next = states.Slice(size * 3, size);
        foreach (var slot in syllableSlots)
        {
            following.Clear();
            var alternatives = readings[slot];
            foreach (var spelling in alternatives)
            {
                // 每条读音分支从同一音节边界开始，中途不能跳到另一条读音。
                boundary.CopyTo(branch);
                for (var offset = 0; offset < spelling.Length; offset++)
                {
                    branch[0] = true; // 默认前后模糊，允许从当前拼音字符开始。
                    Advance(branch, next, query, spelling[offset]);
                    if (next[query.Length])
                        return true;
                    if (offset == 0)
                        Merge(next, following); // 只取本音节首字母。
                    var swap = branch;
                    branch = next;
                    next = swap;
                }
                Merge(branch, following); // 完整读音进入下一音节。
            }
            var swapBoundary = boundary;
            boundary = following;
            following = swapBoundary;
        }
        return false;
    }

    private static void Advance(Span<bool> current, Span<bool> next, ReadOnlySpan<char> query, char character)
    {
        next.Clear();
        for (var i = 0; i < query.Length; i++)
        {
            if (!current[i])
                continue;
            if (query[i] == '*')
            {
                current[i + 1] = true; // 不消耗字符，继续处理后面的查询。
                next[i] = true; // 消耗一个字符，仍停在同一个通配符。
            }
            else if (query[i] == character)
                next[i + 1] = true;
        }
        for (var i = 0; i < query.Length; i++)
            if (next[i] && query[i] == '*')
                next[i + 1] = true;
    }

    private static void Merge(ReadOnlySpan<bool> source, Span<bool> destination)
    {
        for (var i = 0; i < source.Length; i++)
            destination[i] |= source[i];
    }
}

public static class ItemNameSearchIndex
{
    public const string DictionaryVersion = "pinyin-data-0.15.0-9e5e9bd";
    public static IReadOnlyList<CatalogItem> Build(IReadOnlyList<CatalogItem> catalog, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(catalog);
        // 只保留当前目录实际用到的字符；音节数组跨物品共享，不持有完整汉字字典。
        var needed = new HashSet<int>();
        foreach (var item in catalog)
        {
            token.ThrowIfCancellationRequested();
            foreach (var rune in item.Name.EnumerateRunes())
                needed.Add(rune.Value);
        }
        var readings = new Dictionary<int, string[]>();
        using var stream = typeof(ItemNameSearchIndex).Assembly.GetManifestResourceStream("Aetherfolio.PinyinData")
            ?? throw new InvalidDataException("Missing pronunciation data.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (!line.StartsWith("U+", StringComparison.Ordinal))
                continue;
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            var comment = line.IndexOf('#', StringComparison.Ordinal);
            if (colon < 3 || comment < colon || !int.TryParse(line.AsSpan(2, colon - 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var scalar))
                throw new InvalidDataException("Invalid pronunciation data.");
            if (!needed.Contains(scalar))
                continue;
            readings.Add(scalar, line[(colon + 1)..comment].Trim().Split(',').Select(Normalize)
                .Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToArray());
        }
        // 英文、数字及符号也按字符共享，避免每个物品的数字后缀分配重复小数组。
        foreach (var scalar in needed)
        {
            if (!readings.ContainsKey(scalar))
                readings.Add(scalar, [new Rune(scalar).ToString().ToLowerInvariant()]);
        }
        // 每个唯一名称只保存紧凑的读音槽位；读音组由这一版索引共享。
        var readingSlots = new Dictionary<int, int>(readings.Count);
        var sharedReadings = new string[readings.Count][];
        var nextSlot = 0;
        foreach (var (scalar, alternatives) in readings)
        {
            readingSlots.Add(scalar, nextSlot);
            sharedReadings[nextSlot++] = alternatives;
        }
        // 相同名称共享派生结果，NQ/HQ复用同一个CatalogItem，不按品质复制索引。
        var names = new Dictionary<string, ItemNameSearchName>(StringComparer.Ordinal);
        var result = new CatalogItem[catalog.Count];
        for (var i = 0; i < result.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var item = catalog[i];
            if (!names.TryGetValue(item.Name, out var name))
            {
                var slots = item.Name.EnumerateRunes().Select(rune => readingSlots[rune.Value]).ToArray();
                names.Add(item.Name, name = new(sharedReadings, slots));
            }
            result[i] = item with
            {
                SearchName = name
            };
        }
        return Array.AsReadOnly(result);
    }
    private static string Normalize(string value)
    {
        var result = new StringBuilder();
        foreach (var c in value.Normalize(NormalizationForm.FormD))
        {
            if (c == '\u0308' && result.Length > 0 && result[^1] == 'u')
                result[^1] = 'v';
            else if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                result.Append(char.ToLowerInvariant(c));
        }
        return result.ToString();
    }
}
