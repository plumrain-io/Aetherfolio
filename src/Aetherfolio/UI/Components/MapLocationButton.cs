using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Game.Text.SeStringHandling.Payloads;

namespace Aetherfolio.UI;

/// <summary>共享地图动作，调用方决定名称、位置精度及所在布局。</summary>
internal static class MapLocationButton
{
    public static string Label(GameMapLocation location, bool areaOnly = false)
    {
        if (areaOnly)
            return location.Place;
        var coordinates = new MapLinkPayload(location.TerritoryId, location.MapId,
            (int)(location.X * 1000), (int)(location.Z * 1000)).CoordinateString;
        return location.Place + " " + coordinates;
    }

    public static void Draw(Workspace state, GameMapLocation location, string id, uint npcId = 0,
        bool areaOnly = false, string? qualifier = null)
    {
        using var style = AetherfolioTheme.Button(false);
        if (TextChoice.Button(id, Label(location, areaOnly)))
            state.RequestMap(location, npcId);
        if (qualifier is not null)
        {
            ActionFlow.Next(qualifier);
            ImGui.TextDisabled(qualifier);
        }
    }
}
