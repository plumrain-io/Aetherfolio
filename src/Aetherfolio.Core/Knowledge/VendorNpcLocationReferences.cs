using System.Text.Json;

namespace Aetherfolio.Core;

/// <summary>公开地图资料中的参考坐标，不代表游戏原生摆放记录或NPC当前一定存在。</summary>
public sealed record VendorNpcLocationReference(uint NpcId, uint MapId, float MapX, float MapY);

/// <summary>收录有地图来源的参考坐标；无法验证地图身份时继续保持未知。</summary>
public static class VendorNpcLocationReferences
{
    private static readonly IReadOnlyList<VendorNpcLocationReference> references = Array.AsReadOnly(
        new VendorNpcLocationReference[]
        {
            new(1006004, 3, 10.0f, 8.4f),
            new(1006005, 11, 11.3f, 14.3f),
            new(1006006, 14, 12.6f, 13.1f),
            new(1054328, 11, 11.4f, 14.3f)
        });

    public static IReadOnlyList<VendorNpcLocationReference> All => references;

    /// <summary>仅在来源读取期间解析有界参考数据，返回值由调用方短期持有。</summary>
    public static IReadOnlyList<VendorNpcLocationReference> ReadEmbedded(CancellationToken token)
    {
        using var stream = typeof(VendorNpcLocationReferences).Assembly
            .GetManifestResourceStream("Aetherfolio.VendorNpcLocations")
            ?? throw new InvalidDataException("Vendor location reference resource is unavailable.");
        return Read(stream, token);
    }

    public static IReadOnlyList<VendorNpcLocationReference> Read(Stream stream, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!stream.CanSeek || stream.Length > 500_000)
            throw new InvalidDataException("Vendor location reference size exceeded.");
        using var json = JsonDocument.Parse(stream, new()
        {
            MaxDepth = 5
        });
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty("schema", out var schema) || schema.GetInt32() != 1
            || !root.TryGetProperty("source", out var source)
            || source.GetString() != "f2918cca2b159d05f569e24b5828b5af38444d0a"
            || !root.TryGetProperty("locations", out var locations) || locations.ValueKind != JsonValueKind.Array
            || locations.GetArrayLength() is < 1 or > 2000)
            throw new InvalidDataException("Invalid vendor location references.");
        var result = new List<VendorNpcLocationReference>(locations.GetArrayLength());
        var seen = new HashSet<uint>();
        foreach (var value in locations.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            if (value.ValueKind != JsonValueKind.Object
                || !value.TryGetProperty("npc", out var npc) || !npc.TryGetUInt32(out var npcId) || npcId == 0
                || !seen.Add(npcId)
                || !value.TryGetProperty("map", out var map) || !map.TryGetUInt32(out var mapId) || mapId == 0
                || !value.TryGetProperty("x", out var x) || !x.TryGetSingle(out var mapX)
                || !value.TryGetProperty("y", out var y) || !y.TryGetSingle(out var mapY)
                || !float.IsFinite(mapX) || !float.IsFinite(mapY)
                || mapX is <= 0 or > 100 || mapY is <= 0 or > 100)
                throw new InvalidDataException("Invalid vendor location reference entry.");
            result.Add(new(npcId, mapId, mapX, mapY));
        }
        return result.AsReadOnly();
    }

    /// <summary>仅单地图地区可由LGB地区直接归属；名字相同或NPC显示标记不能证明楼层。</summary>
    public static uint? ResolveSingleMap(uint territoryId, IReadOnlyList<(uint MapId, uint TerritoryId)> candidates)
        => territoryId != 0 && candidates.Count == 1 && candidates[0].MapId != 0
            && candidates[0].TerritoryId == territoryId ? candidates[0].MapId : null;

    public static bool TryToWorldCoordinates(
        float mapX,
        float mapY,
        float sizeFactor,
        short offsetX,
        short offsetY,
        out float worldX,
        out float worldZ)
    {
        worldX = 0;
        worldZ = 0;
        if (!float.IsFinite(mapX) || !float.IsFinite(mapY)
            || mapX is <= 0 or > 100 || mapY is <= 0 or > 100
            || !float.IsFinite(sizeFactor) || sizeFactor <= 0)
            return false;

        var trueScale = sizeFactor / 100f;
        worldX = WorldCoordinate(mapX, trueScale, offsetX);
        worldZ = WorldCoordinate(mapY, trueScale, offsetY);
        return float.IsFinite(worldX) && float.IsFinite(worldZ)
            && Math.Abs(worldX) <= 100000 && Math.Abs(worldZ) <= 100000;
    }

    private static float WorldCoordinate(float mapCoordinate, float trueScale, short offset)
        => 2048f * (mapCoordinate - 1f) / 41f - 1024f / trueScale - offset;
}
