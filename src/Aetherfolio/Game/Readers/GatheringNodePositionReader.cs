using System.Globalization;
using System.Text.Json;

using Aetherfolio.Core;

namespace Aetherfolio.Game;

internal readonly record struct GatheringNodePosition(float X, float Y, float Z);

/// <summary>固定提交的公开坐标参考，只在静态来源读取期间持有；不读其他插件的运行文件。</summary>
internal static class GatheringNodePositionReader
{
    private const string Resource = "Aetherfolio.GatheringNodePositions";
    internal const int MaximumPoints = 10_000;
    internal const int MaximumPositions = 30_000;

    internal static IReadOnlyDictionary<uint, GatheringNodePosition[]> ReadEmbedded(CancellationToken token)
    {
        using var stream = typeof(GatheringNodePositionReader).Assembly.GetManifestResourceStream(Resource)
            ?? throw new InvalidDataException("Gathering node reference resource is unavailable.");
        return Read(stream, token);
    }

    internal static IReadOnlyDictionary<uint, GatheringNodePosition[]> Read(Stream stream, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!stream.CanSeek || stream.Length > 1_000_000)
            throw new InvalidDataException("Gathering node reference size exceeded.");
        using var json = JsonDocument.Parse(stream, new()
        {
            MaxDepth = 5
        });
        if (json.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Invalid gathering node references.");
        var result = new Dictionary<uint, GatheringNodePosition[]>();
        var positions = 0;
        foreach (var entry in json.RootElement.EnumerateObject())
        {
            token.ThrowIfCancellationRequested();
            if (result.Count >= MaximumPoints || !uint.TryParse(entry.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                || id == 0 || result.ContainsKey(id) || entry.Value.ValueKind != JsonValueKind.Array
                || entry.Value.GetArrayLength() is < 1 or > 32)
                throw new InvalidDataException("Invalid gathering node reference entry.");
            var values = new List<GatheringNodePosition>();
            foreach (var value in entry.Value.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                if (++positions > MaximumPositions || value.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException("Gathering node reference position budget exceeded.");
                float? x = null, y = null, z = null;
                foreach (var field in value.EnumerateObject())
                {
                    if (field.Value.ValueKind != JsonValueKind.Number || !field.Value.TryGetSingle(out var coordinate)
                        || !float.IsFinite(coordinate) || Math.Abs(coordinate) > 5000)
                        throw new InvalidDataException("Invalid gathering node reference coordinate.");
                    switch (field.Name)
                    {
                        case "X" when x is null:
                            x = coordinate;
                            break;
                        case "Y" when y is null:
                            y = coordinate;
                            break;
                        case "Z" when z is null:
                            z = coordinate;
                            break;
                        default:
                            throw new InvalidDataException("Invalid gathering node reference fields.");
                    }
                }
                if (x is null || y is null || z is null)
                    throw new InvalidDataException("Incomplete gathering node reference.");
                values.Add(new(x.Value, y.Value, z.Value));
            }
            result.Add(id, values.Distinct().ToArray());
        }
        return result;
    }

    /// <summary>参考点必须位于当前游戏记录的区域半径内；不猜地图楼层，不替代游戏Level坐标。</summary>
    internal static GameMapLocation? Resolve(uint territoryId, uint mapId, uint mapTerritory, int mapSize,
        string place, float centerX, float centerZ, float radius, IReadOnlyList<GatheringNodePosition> positions)
    {
        if (territoryId == 0 || mapId == 0 || mapTerritory != territoryId || mapSize <= 0
            || string.IsNullOrWhiteSpace(place) || !float.IsFinite(centerX) || !float.IsFinite(centerZ)
            || !float.IsFinite(radius) || radius <= 0 || radius > 5000)
            return null;
        foreach (var position in positions)
        {
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z)
                || Math.Abs(position.X) > 5000 || Math.Abs(position.Y) > 5000 || Math.Abs(position.Z) > 5000)
                continue;
            var x = position.X - centerX;
            var z = position.Z - centerZ;
            if (x * x + z * z <= (radius + 5) * (radius + 5))
                return new(territoryId, mapId, position.X, position.Y, position.Z, place);
        }
        return null;
    }
}
