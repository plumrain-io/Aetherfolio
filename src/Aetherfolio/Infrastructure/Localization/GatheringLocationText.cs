using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

internal static class GatheringLocationText
{
    internal static string Key(GatheringLocationKind kind) => kind switch
    {
        GatheringLocationKind.Node => "info.gatheringLocationNode",
        GatheringLocationKind.CommunityNodeReference => "info.gatheringLocationCommunityNode",
        GatheringLocationKind.AreaReference => "info.gatheringLocationArea",
        _ => "info.gatheringLocationUnknown"
    };
}
