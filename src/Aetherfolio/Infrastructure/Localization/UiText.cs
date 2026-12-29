using System.Reflection;
using System.Text.Json;

namespace Aetherfolio.Infrastructure;

public static class UiText
{
    public static IReadOnlyDictionary<string, string> Resources => Load("zh-CN");

    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> LoadAll()
    {
        const string prefix = "Aetherfolio.Resources.";
        var bundles = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var resourceName in typeof(UiText).Assembly.GetManifestResourceNames()
            .Where(x => x.StartsWith(prefix, StringComparison.Ordinal) && x.EndsWith(".json", StringComparison.Ordinal)))
        {
            var locale = resourceName[prefix.Length..^5];
            if (locale.Length == 0 || locale.Contains('.', StringComparison.Ordinal))
                throw new InvalidDataException($"Invalid localization resource name: {resourceName}");
            if (!bundles.TryAdd(locale, Load(locale)))
                throw new InvalidDataException($"Duplicate localization resource: {locale}");
        }
        return bundles;
    }

    private static IReadOnlyDictionary<string, string> Load(string locale)
    {
        var resourceName = $"Aetherfolio.Resources.{locale}.json";
        using var stream = typeof(UiText).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidDataException($"Localization resource is missing: {locale}");
        var resources = JsonSerializer.Deserialize<Dictionary<string, string>>(stream)
            ?? throw new InvalidDataException($"Localization resource is invalid: {locale}");
        return new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(resources);
    }
}
