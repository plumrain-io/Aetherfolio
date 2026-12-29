namespace Aetherfolio;

internal static class BuildInfo
{
    private static readonly System.Reflection.Assembly Assembly = typeof(BuildInfo).Assembly;
    internal static readonly string Version = Assembly.GetName().Version?.ToString(3) ?? "—";
    // Use the compile-time reference, not the host currently resolving IDataManager.
    internal static readonly int ApiLevel = Assembly.GetReferencedAssemblies()
        .SingleOrDefault(reference => reference.Name == "Dalamud")?.Version?.Major ?? -1;
    internal static readonly object Diagnostics = new { version = Version, api = ApiLevel, runtime = Environment.Version.Major };
}
