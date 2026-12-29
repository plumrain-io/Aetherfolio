using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Aetherfolio.Core;

public static class TextKeys
{
    public const string CommandUnknown = "command.error.unknown";
    public const string CommandUnexpectedArguments = "command.error.unexpectedArguments";
    public const string IntegrationProbeFailed = "integration.error.probeFailed";
    public const string IntegrationCallFailed = "integration.error.callFailed";
    public const string IntegrationUnavailable = "integration.error.unavailable";
    public const string IntegrationUnsupported = "integration.error.unsupported";
    public const string IntegrationSubmitted = "integration.execution.submitted";
    public const string IntegrationRejected = "integration.execution.rejected";
}

public interface ITextLocalizer
{
    string Locale
    {
        get;
    }
    IReadOnlyList<string> AvailableLocales
    {
        get;
    }
    CultureInfo Culture
    {
        get;
    }
    event EventHandler? LocaleChanged;
    string T(string key, object? arguments = null);
    bool SetLocale(string locale);
}

public sealed class TextLocalizer : ITextLocalizer
{
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> locales;
    private IReadOnlyDictionary<string, string> resources;
    public string Locale { get; private set; } = "zh-CN";
    public IReadOnlyList<string> AvailableLocales
    {
        get;
    }
    public CultureInfo Culture => CultureInfo.GetCultureInfo(Locale);
    public event EventHandler? LocaleChanged;
    public event Action<string>? MissingKey;
    public IReadOnlyDictionary<string, string> Resources => resources;

    public TextLocalizer(IEnumerable<KeyValuePair<string, string>>? additionalResources = null)
    {
        var entries = DefaultResources.Concat(additionalResources ?? []).ToArray();
        var errors = TextResourceValidator.Validate(entries);
        if (errors.Count > 0)
            throw new ArgumentException(string.Join(Environment.NewLine, errors), nameof(additionalResources));
        resources = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(entries.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal));
        locales = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase) { [Locale] = resources };
        AvailableLocales = [Locale];
    }

    public TextLocalizer(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> localizedResources)
    {
        ArgumentNullException.ThrowIfNull(localizedResources);
        if (!localizedResources.TryGetValue("zh-CN", out var baseline))
            throw new ArgumentException("The zh-CN localization bundle is required as the baseline.", nameof(localizedResources));
        var loaded = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (locale, bundle) in localizedResources)
        {
            _ = CultureInfo.GetCultureInfo(locale);
            var entries = DefaultResources.Concat(bundle).ToArray();
            var errors = TextResourceValidator.Validate(entries);
            if (errors.Count > 0)
                throw new ArgumentException(string.Join(Environment.NewLine, errors), nameof(localizedResources));
            loaded.Add(locale, new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(entries.ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal)));
        }
        var baselineEntries = DefaultResources.Concat(baseline).ToDictionary(x => x.Key, x => x.Value, StringComparer.Ordinal);
        foreach (var (locale, bundle) in loaded.Where(x => !string.Equals(x.Key, "zh-CN", StringComparison.OrdinalIgnoreCase)))
        {
            var errors = TextResourceValidator.ValidatePlaceholderCompatibility(baselineEntries, bundle);
            if (errors.Count > 0)
                throw new ArgumentException($"Localization '{locale}' is incomplete: {string.Join(Environment.NewLine, errors)}", nameof(localizedResources));
        }
        locales = loaded;
        AvailableLocales = loaded.Keys.Order(StringComparer.Ordinal).ToArray();
        resources = locales[Locale];
    }

    public bool SetLocale(string locale)
    {
        // 尚未实现的语言不能出现在选项中，也不能通过配置强制进入半翻译状态。
        if (!AvailableLocales.Contains(locale, StringComparer.OrdinalIgnoreCase))
        {
            CoreTrace.Warning(8000, "localization.locale.unsupported; fallback=zh-CN");
            return false;
        }
        var normalized = AvailableLocales.First(x => string.Equals(x, locale, StringComparison.OrdinalIgnoreCase));
        if (Locale == normalized)
            return true;
        Locale = normalized;
        resources = locales[normalized];
        LocaleChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public string T(string key, object? arguments = null)
    {
        if (!resources.TryGetValue(key, out var template))
        {
            CoreTrace.Warning(8090, "localization.key.missing");
            MissingKey?.Invoke(key);
            return $"[{key}]";
        }
        var values = ToValues(arguments);
        var result = new StringBuilder();
        for (var i = 0; i < template.Length; i++)
        {
            var c = template[i];
            if ((c is '{' or '}') && i + 1 < template.Length && template[i + 1] == c)
            {
                result.Append(c);
                i++;
                continue;
            }
            if (c != '{')
            {
                result.Append(c);
                continue;
            }
            var end = template.IndexOf('}', i + 1);
            var token = template[(i + 1)..end];
            var colon = token.IndexOf(':', StringComparison.Ordinal);
            var name = colon < 0 ? token : token[..colon];
            var format = colon < 0 ? null : token[(colon + 1)..];
            if (!values.TryGetValue(name, out var value))
                throw new FormatException($"Missing localization argument '{name}' for '{key}'.");
            if (format is not null && value is not IFormattable)
                throw new FormatException($"Localization argument '{name}' for '{key}' does not support format '{format}'.");
            result.Append(value is IFormattable formattable ? formattable.ToString(format, Culture) : value?.ToString() ?? "");
            i = end;
        }
        return result.ToString();
    }

    private static IReadOnlyDictionary<string, object?> ToValues(object? arguments)
    {
        if (arguments is null)
            return System.Collections.ObjectModel.ReadOnlyDictionary<string, object?>.Empty;
        if (arguments is IReadOnlyDictionary<string, object?> values)
            return values;
        if (arguments is IDictionary dictionary)
        {
            var result = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (DictionaryEntry entry in dictionary)
                result.Add(entry.Key.ToString() ?? throw new ArgumentException("Null localization argument name."), entry.Value);
            return result;
        }
        return arguments.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(x => x.CanRead && x.GetIndexParameters().Length == 0)
            .ToDictionary(x => x.Name, x => x.GetValue(arguments), StringComparer.Ordinal);
    }

    private static readonly IReadOnlyDictionary<string, string> DefaultResources = new Dictionary<string, string>
    {
        [TextKeys.CommandUnknown] = "未知或尚未启用的子命令。输入 help 查看可用命令。",
        [TextKeys.CommandUnexpectedArguments] = "这个子命令不接受额外参数。",
        [TextKeys.IntegrationProbeFailed] = "无法确认可选插件状态；仍可查看与导出计划。",
        [TextKeys.IntegrationCallFailed] = "可选插件调用失败，执行结果待核验。",
        [TextKeys.IntegrationUnavailable] = "需要安装或启用对应插件才能直接执行；仍可导出清单。",
        [TextKeys.IntegrationUnsupported] = "当前接口不支持此操作；请导出清单后手动导入。",
        [TextKeys.IntegrationSubmitted] = "请求已提交，等待权威状态回读。",
        [TextKeys.IntegrationRejected] = "外部插件未接受请求。",
        ["common.action.save"] = "保存",
        ["common.action.cancel"] = "取消",
        ["common.action.export"] = "导出",
        ["common.state.unknown"] = "未知",
        ["inventory.quality.fresh"] = "已更新",
        ["inventory.quality.stale"] = "已过期",
        ["inventory.quality.unavailable"] = "不可用",
        ["inventory.quality.unknown"] = "未知",
        ["inventory.count.value"] = "共 {count:N0} 件物品",
        ["integration.state.notInstalled"] = "未安装",
        ["integration.state.disabledOrUnavailable"] = "已禁用或不可连接",
        ["integration.state.ready"] = "可用",
        ["integration.state.incompatible"] = "版本不兼容",
        ["integration.state.error"] = "接口出错",
        ["integration.state.unknown"] = "未知",
        ["execution.state.draft"] = "草案",
        ["execution.state.submitted"] = "已提交，待核验",
        ["execution.state.running"] = "执行中",
        ["execution.state.completed"] = "已核验完成",
        ["execution.state.failed"] = "失败",
        ["execution.state.unknown"] = "状态未知，待核验",
    };
}

public static partial class TextResourceValidator
{
    [GeneratedRegex(@"^[a-z][a-zA-Z0-9]*(?:\.[a-z][a-zA-Z0-9]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();
    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9]*(?::[^{}]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPattern();

    public static IReadOnlyList<string> Validate(IEnumerable<KeyValuePair<string, string>> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var errors = new List<string>();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!KeyPattern().IsMatch(entry.Key))
                errors.Add($"Invalid semantic resource key: {entry.Key}");
            if (!keys.Add(entry.Key))
                errors.Add($"Duplicate resource key: {entry.Key}");
            if (entry.Value.Contains("##", StringComparison.Ordinal))
                errors.Add($"Control IDs must stay outside resource: {entry.Key}");
            try
            {
                _ = GetPlaceholders(entry.Value);
            }
            catch (FormatException ex)
            {
                errors.Add($"{entry.Key}: {ex.Message}");
            }
        }
        return errors;
    }

    public static IReadOnlySet<string> GetPlaceholders(string template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var placeholders = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] is not ('{' or '}'))
                continue;
            if (i + 1 < template.Length && template[i + 1] == template[i])
            {
                i++;
                continue;
            }
            if (template[i] == '}')
                throw new FormatException("Unmatched closing brace.");
            var end = template.IndexOf('}', i + 1);
            if (end < 0)
                throw new FormatException("Unmatched opening brace.");
            var token = template[(i + 1)..end];
            if (!TokenPattern().IsMatch(token))
                throw new FormatException($"Invalid named placeholder: {token}");
            placeholders.Add(token.Split(':')[0]);
            i = end;
        }
        return placeholders;
    }

    public static IReadOnlyList<string> ValidatePlaceholderCompatibility(
        IReadOnlyDictionary<string, string> baseline, IReadOnlyDictionary<string, string> candidate)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidate);
        var errors = new List<string>();
        foreach (var (key, template) in baseline)
        {
            if (!candidate.TryGetValue(key, out var translation))
            {
                errors.Add($"Missing resource key: {key}");
                continue;
            }
            if (!GetPlaceholders(template).SetEquals(GetPlaceholders(translation)))
                errors.Add($"Placeholder mismatch: {key}");
        }
        return errors;
    }
}
