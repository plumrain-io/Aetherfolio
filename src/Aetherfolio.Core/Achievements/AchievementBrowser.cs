using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Aetherfolio.Core;

public enum AchievementCompletion
{
    Unknown, Incomplete, Complete
}
public sealed record AchievementGroup(uint Id, string Name, int Order);
public sealed record AchievementEntry(uint Id, string Name, string Description, AchievementGroup Kind,
    AchievementGroup Category, int Order, int Points, uint RewardItemId, string RewardItemName,
    string RewardTitle, IReadOnlyList<string> RelatedNames)
{
    public IReadOnlyList<AchievementRelation> RelatedAchievements { get; init; } = [];
}
public sealed record AchievementRelation(uint Id, string Name);
public sealed record AchievementCounter(uint Current, uint Maximum, DateTimeOffset ObservedAt);
public sealed record AchievementQuery(string Text = "", uint? Kind = null, uint? Category = null,
    AchievementCompletion? Completion = null, bool UseRegex = true, uint? RewardItemId = null,
    bool HideUnavailableAndLegacy = true);
public sealed record AchievementQueryResult(IReadOnlyList<AchievementEntry> Rows, int Total);
public sealed class AchievementQueryException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>游戏数据 ID 语义明确分开；原因和资料链接不进入运行时判定。</summary>
public sealed record AchievementAvailabilityRules(FrozenSet<uint> AchievementKindIds, FrozenSet<uint> AchievementIds)
{
    public static AchievementAvailabilityRules Empty { get; } = new(FrozenSet<uint>.Empty, FrozenSet<uint>.Empty);

    public static AchievementAvailabilityRules Parse(Stream json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 12 });
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Achievement availability data must be a JSON array.");

        var kindIds = new HashSet<uint>();
        var achievementIds = new HashSet<uint>();
        var groups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in document.RootElement.EnumerateArray())
        {
            if (group.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Achievement availability groups must be JSON objects.");
            var name = RequiredString(group, "group");
            if (!groups.Add(name))
                throw new InvalidDataException("Achievement availability groups must have unique names.");
            _ = RequiredString(group, "reason");
            var sources = RequiredArray(group, "sources");
            if (sources.GetArrayLength() == 0 || sources.EnumerateArray().Any(x =>
                x.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(x.GetString())))
                throw new InvalidDataException("Achievement availability groups require source references.");

            var before = kindIds.Count + achievementIds.Count;
            AddIds(group, "achievementKindIds", kindIds);
            AddIds(group, "achievementIds", achievementIds);
            if (before == kindIds.Count + achievementIds.Count)
                throw new InvalidDataException("Achievement availability groups must contain at least one ID.");
        }

        return new(kindIds.ToFrozenSet(), achievementIds.ToFrozenSet());
    }

    private static string RequiredString(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(value.GetString()))
            throw new InvalidDataException($"Achievement availability field '{name}' must be a non-empty string.");
        return value.GetString()!;
    }

    private static JsonElement RequiredArray(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"Achievement availability field '{name}' must be an array.");
        return value;
    }

    private static void AddIds(JsonElement group, string field, HashSet<uint> destination)
    {
        foreach (var value in RequiredArray(group, field).EnumerateArray())
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetUInt32(out var id) || id == 0)
                throw new InvalidDataException($"Achievement availability field '{field}' contains an invalid ID.");
            if (!destination.Add(id))
                throw new InvalidDataException($"Achievement availability field '{field}' contains a duplicate ID.");
        }
    }
}

/// <summary>纯托管目录筛选；未知完成状态与未完成严格分离。</summary>
public static class AchievementBrowser
{
    public static AchievementQueryResult Query(IReadOnlyList<AchievementEntry> entries, AchievementQuery query,
        IReadOnlyDictionary<uint, AchievementCompletion> completion, CancellationToken token = default,
        AchievementAvailabilityRules? availability = null)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(entries);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(completion);
        ArgumentNullException.ThrowIfNull(query.Text);
        if (query.Text.Length > UserInputLimits.SearchExpression)
            throw new AchievementQueryException("achievement.searchTooLong");
        if (query.Completion is { } state && !Enum.IsDefined(state))
            throw new ArgumentOutOfRangeException(nameof(query));
        var text = query.Text.Trim();
        var exactId = uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id);
        Regex? regex = null;
        if (text.Length != 0 && !exactId && query.UseRegex)
        {
            try
            {
                regex = new(text, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50));
            }
            catch (ArgumentException)
            {
                throw new AchievementQueryException("search.invalidRegex");
            }
        }
        var timer = Stopwatch.StartNew();
        var rows = new List<AchievementEntry>();
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (timer.Elapsed > TimeSpan.FromSeconds(1))
                throw new AchievementQueryException("search.regexTimeout");
            if (query.HideUnavailableAndLegacy && availability is { } rules
                && ((rules.AchievementKindIds.Contains(entry.Kind.Id)
                        || rules.AchievementIds.Contains(entry.Id))
                    && completion.GetValueOrDefault(entry.Id) == AchievementCompletion.Incomplete))
                continue;
            if (query.RewardItemId is { } rewardItemId && entry.RewardItemId != rewardItemId
                || query.Kind is { } kind && entry.Kind.Id != kind || query.Category is { } category && entry.Category.Id != category
                || query.Completion is { } selected && completion.GetValueOrDefault(entry.Id) != selected)
                continue;
            try
            {
                if (text.Length != 0 && !(exactId ? entry.Id == id : Match(entry.Name) || Match(entry.Description)
                    || Match(entry.RewardItemName) || Match(entry.RewardTitle) || entry.RelatedNames.Any(Match)))
                    continue;
            }
            catch (RegexMatchTimeoutException)
            {
                throw new AchievementQueryException("search.regexTimeout");
            }
            rows.Add(entry);
        }
        var sorted = rows.OrderBy(x => x.Kind.Order).ThenBy(x => x.Kind.Id).ThenBy(x => x.Category.Order)
            .ThenBy(x => x.Category.Id).ThenBy(x => x.Order).ThenBy(x => x.Id).ToArray();
        return new(Array.AsReadOnly(sorted), sorted.Length);

        bool Match(string value) => regex?.IsMatch(value) ?? value.Contains(text, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>导出只接受成就事实，无角色名、ContentId或账号字段。行范围由调用方的完整筛选结果决定。</summary>
public static class AchievementExport
{
    private static readonly JsonSerializerOptions ExportOptions = new() { WriteIndented = true };

    public static string Create(IReadOnlyList<AchievementEntry> rows, IReadOnlyDictionary<uint, AchievementCompletion> completion,
        IReadOnlyDictionary<uint, AchievementCounter> counters, DateTimeOffset capturedAt, bool csv)
    {
        var values = rows.Select(x => new
        {
            id = x.Id,
            name = x.Name,
            description = x.Description,
            kind = x.Kind.Name,
            category = x.Category.Name,
            points = x.Points,
            completion = completion.GetValueOrDefault(x.Id).ToString().ToLowerInvariant(),
            current = counters.TryGetValue(x.Id, out var count) ? (uint?)count.Current : null,
            maximum = count?.Maximum,
            counterObservedAt = count?.ObservedAt,
            rewardItemId = x.RewardItemId,
            rewardItem = x.RewardItemName,
            rewardTitle = x.RewardTitle
        }).ToArray();
        if (!csv)
            return JsonSerializer.Serialize(new
            {
                schema = 1,
                capturedAt,
                rows = values
            }, ExportOptions);
        var output = new StringBuilder("id,name,description,kind,category,points,completion,current,maximum,counterObservedAt,rewardItemId,rewardItem,rewardTitle\r\n");
        foreach (var row in values)
            output.AppendLine(string.Join(',', row.id.ToString(CultureInfo.InvariantCulture), Cell(row.name), Cell(row.description),
                Cell(row.kind), Cell(row.category), row.points.ToString(CultureInfo.InvariantCulture), row.completion,
                row.current?.ToString(CultureInfo.InvariantCulture) ?? "", row.maximum?.ToString(CultureInfo.InvariantCulture) ?? "",
                Cell(row.counterObservedAt?.ToString("O", CultureInfo.InvariantCulture) ?? ""),
                row.rewardItemId.ToString(CultureInfo.InvariantCulture), Cell(row.rewardItem), Cell(row.rewardTitle)));
        return output.ToString();
    }

    public static string Save(string directory, string content, DateTimeOffset capturedAt, bool csv, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(directory))
            throw new ArgumentException("Expected an absolute downloads directory.", nameof(directory));
        Directory.CreateDirectory(directory);
        var stamp = capturedAt.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var name = "AF-Achievement-" + stamp;
        var extension = csv ? ".csv" : ".json";
        var temporary = Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            // CSV 带 BOM 便于表格软件识别中文；JSON 使用无 BOM 的 UTF-8。
            File.WriteAllText(temporary, content, new UTF8Encoding(csv));
            for (var suffix = 0; ; suffix++)
            {
                token.ThrowIfCancellationRequested();
                var tail = suffix == 0 ? "" : "-" + suffix.ToString(CultureInfo.InvariantCulture);
                var path = Path.Combine(directory, name + tail + extension);
                try
                {
                    File.Move(temporary, path);
                    return path;
                }
                catch (IOException) when (suffix < 99 && File.Exists(path))
                {
                    // 同一时间戳的导出不能覆盖已有文件。
                }
            }
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static string Cell(string value)
    {
        // 来自游戏的文本同样不允许被表格软件当公式执行。
        var trimmed = value.AsSpan().TrimStart();
        if (!trimmed.IsEmpty && (trimmed[0] is '=' or '+' or '-' or '@' || value[0] is '\t' or '\r' or '\n'))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
