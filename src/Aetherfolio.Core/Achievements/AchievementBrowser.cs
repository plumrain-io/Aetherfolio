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
    AchievementCompletion? Completion = null, bool UseRegex = true, uint? RewardItemId = null);
public sealed record AchievementQueryResult(IReadOnlyList<AchievementEntry> Rows, int Total);
public sealed class AchievementQueryException(string code) : Exception(code)
{
    public string Code { get; } = code;
}

/// <summary>纯托管目录筛选；未知完成状态与未完成严格分离。</summary>
public static class AchievementBrowser
{
    public static AchievementQueryResult Query(IReadOnlyList<AchievementEntry> entries, AchievementQuery query,
        IReadOnlyDictionary<uint, AchievementCompletion> completion, CancellationToken token = default)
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

    private static string Cell(string value)
    {
        // 来自游戏的文本同样不允许被表格软件当公式执行。
        var trimmed = value.AsSpan().TrimStart();
        if (!trimmed.IsEmpty && (trimmed[0] is '=' or '+' or '-' or '@' || value[0] is '\t' or '\r' or '\n'))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }
}
