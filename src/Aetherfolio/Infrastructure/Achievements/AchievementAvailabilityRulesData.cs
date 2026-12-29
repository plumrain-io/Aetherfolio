using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

internal static class AchievementAvailabilityRulesData
{
    private const string ResourceName = "Aetherfolio.Achievements.achievement-availability.json";

    public static AchievementAvailabilityRules Load()
    {
        using var stream = typeof(Workspace).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException("Achievement availability resource is missing.");
        return AchievementAvailabilityRules.Parse(stream);
    }
}
