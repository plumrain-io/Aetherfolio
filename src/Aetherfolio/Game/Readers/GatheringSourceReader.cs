using Aetherfolio.Core;

using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

internal sealed record GatheringSourceReadResult(IReadOnlyList<ItemGatheringSource> Sources, int Points,
    int NodeGroups, int AreaGroups, int UnknownLocationGroups, int TimedGroups, int EphemeralGroups,
    int UnknownScheduleGroups, int ScheduleFaults, int LocationFaults, int CommunityNodeGroups, int ReferenceFaults);

/// <summary>仅静态表。辅助表和去重键只在读取中持有；返回值不保留Excel行或模块。</summary>
internal static class GatheringSourceReader
{
    internal readonly record struct AreaMap(uint Id, uint TerritoryId, uint SubPlaceId);
    private readonly record struct ScheduleKey(GatheringScheduleKind Kind, GatheringTimeWindow? First,
        GatheringTimeWindow? Second, GatheringTimeWindow? Third);
    private readonly record struct SourceKey(uint GatheringId, bool Spearfishing, uint BaseId, uint TerritoryId,
        uint PlaceId, uint SubCategoryId, GatheringMapKey? Area, GameMapLocation? Location,
        GatheringLocationKind LocationKind, GatheringSchedule Schedule);
    private sealed record Node(uint PointId, uint BaseId, uint TerritoryId, uint PlaceId, uint SubCategoryId,
        string Name, string Type, int Level, GameMapLocation? Location, GatheringLocationKind LocationKind,
        GatheringSchedule Schedule, GatheringArea? Area, bool IsSpecialContentSource, IReadOnlyList<uint> LinkedItems,
        GameMapLocation? GroupingLocation, GatheringLocationKind GroupingKind);

    public static GatheringSourceReadResult Read(ExcelModule excel, CancellationToken cancellationToken,
        Action<string, Exception>? reportFault = null,
        Func<CancellationToken, IReadOnlyDictionary<uint, GatheringNodePosition[]>>? readNodePositions = null)
    {
        IReadOnlyDictionary<uint, GatheringNodePosition[]> references;
        var referenceFaults = 0;
        try
        {
            references = (readNodePositions ?? GatheringNodePositionReader.ReadEmbedded)(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            references = new Dictionary<uint, GatheringNodePosition[]>();
            referenceFaults++;
            reportFault?.Invoke("items.gathering.nodeReferences", ex);
        }
        var points = excel.GetSheet<GatheringPoint>();
        var bases = excel.GetSheet<GatheringPointBase>();
        var types = excel.GetSheet<GatheringType>();
        var maps = excel.GetSheet<Map>();
        var territories = excel.GetSheet<TerritoryType>();
        var contentFinderConditions = excel.GetSheet<ContentFinderCondition>();
        var areas = new Dictionary<GatheringMapKey, GatheringArea?>();
        var specialTerritories = new Dictionary<uint, bool>();
        bool IsSpecialTerritory(TerritoryType territory)
        {
            if (specialTerritories.TryGetValue(territory.RowId, out var cached))
                return cached;

            var conditionId = territory.ContentFinderCondition.RowId;
            var isSpecial = IsSpecialContentTerritory(conditionId,
                conditionId != 0 && contentFinderConditions.TryGetRow(conditionId, out var condition) && condition.RowId != 0);
            specialTerritories.Add(territory.RowId, isSpecial);
            return isSpecial;
        }

        GatheringArea? ReadArea(uint territoryId, uint mapId)
        {
            var key = new GatheringMapKey(territoryId, mapId);
            if (areas.TryGetValue(key, out var cached))
                return cached;
            GatheringArea? area = null;
            if (territoryId != 0 && territories.TryGetRow(territoryId, out var territory))
            {
                var territoryName = territory.PlaceName.ValueNullable?.Name.ToString() ?? "";
                var region = territory.PlaceNameRegion.ValueNullable?.Name.ToString() ?? "";
                var mapName = "";
                var subArea = "";
                if (mapId != 0 && maps.TryGetRow(mapId, out var map) && map.TerritoryType.RowId == territoryId)
                {
                    mapName = map.PlaceName.ValueNullable?.Name.ToString() ?? "";
                    subArea = map.PlaceNameSub.ValueNullable?.Name.ToString() ?? "";
                }
                else
                    mapId = 0;
                if (string.IsNullOrWhiteSpace(territoryName))
                    territoryName = mapName;
                if (!string.IsNullOrWhiteSpace(territoryName))
                    area = new(territoryId, region, territoryName, mapId, mapName, subArea);
            }
            areas.Add(key, area);
            return area;
        }
        var areaMaps = maps.Where(x => x.RowId != 0 && x.TerritoryType.RowId != 0)
            .GroupBy(x => x.TerritoryType.RowId).ToDictionary(x => x.Key,
                x => (IReadOnlyList<AreaMap>)x.Select(m => new AreaMap(m.RowId, m.TerritoryType.RowId, m.PlaceNameSub.RowId)).ToArray());
        var exact = new Dictionary<uint, List<GameMapLocation>>();
        foreach (var row in excel.GetSheet<Level>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            // EXDSchema明确Type14的Object为GatheringPoint，不能将其他Level坐标关联到采集点。
            if (row.Type != 14 || row.Object.RowId == 0 || row.Territory.RowId == 0
                || !points.TryGetRow(row.Object.RowId, out var point) || point.RowId == 0
                || row.Territory.ValueNullable is not { } levelTerritory
                || row.Map.ValueNullable is not { } map)
                continue;
            var pointTerritory = point.TerritoryType.ValueNullable;
            if (point.TerritoryType.RowId != 0 && pointTerritory is null)
                continue;
            if (!AcceptExactLocation(point.TerritoryType.RowId, pointTerritory?.Map.RowId ?? 0,
                    pointTerritory?.PlaceName.RowId ?? 0, row.Territory.RowId, map.RowId, map.TerritoryType.RowId,
                    map.SizeFactor, row.X, row.Y, row.Z))
                continue;
            var name = map.PlaceName.ValueNullable?.Name.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(name))
                name = levelTerritory.PlaceName.ValueNullable?.Name.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(name))
                continue;
            if (!exact.TryGetValue(point.RowId, out var locations))
                exact[point.RowId] = locations = [];
            locations.Add(new(row.Territory.RowId, map.RowId, row.X, row.Y, row.Z, name));
        }

        // 子行RowId是GatheringItem，字段是GatheringPoint；不能只读取Base.Item而漏掉种子等隐藏物品。
        var pointItems = new Dictionary<uint, HashSet<uint>>();
        var linkCount = 0;
        foreach (var group in excel.GetSubrowSheet<GatheringItemPoint>())
            foreach (var link in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++linkCount > 100_000)
                    throw new InvalidDataException("Gathering item-point budget exceeded.");
                if (link.RowId == 0 || link.GatheringPoint.RowId == 0)
                    continue;
                if (!pointItems.TryGetValue(link.GatheringPoint.RowId, out var links))
                    pointItems.Add(link.GatheringPoint.RowId, links = []);
                links.Add(link.RowId);
            }
        // 排序后的ID集合仅用作本次读取的去重键，避免合并掉同地区、同时间但物品不同的点。
        var itemSets = new Dictionary<string, (int Id, uint[] Items)>(StringComparer.Ordinal);
        var schedules = new Dictionary<ScheduleKey, GatheringSchedule>();
        var nodes = new List<Node>();
        var seen = new Dictionary<(uint Base, uint Territory, uint Place, uint SubCategory,
            uint Map, GameMapLocation? Location, GatheringLocationKind Kind, GatheringSchedule Schedule, int ItemSet), int>();
        var pointCount = 0;
        var scheduleFaults = 0;
        var locationFaults = 0;
        foreach (var point in points)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (point.RowId == 0 || point.GatheringPointBase.RowId == 0
                || !bases.TryGetRow(point.GatheringPointBase.RowId, out var pointBase) || pointBase.RowId == 0
                // GatheringType的0行是有效“采掘”；RowRef.ValueNullable会把0视为空，须直接按行读取。
                || !types.TryGetRow(pointBase.GatheringType.RowId, out var type))
                continue;
            var territory = point.TerritoryType.ValueNullable;
            var isSpecialContentSource = territory is { } knownTerritory && IsSpecialTerritory(knownTerritory);
            var place = point.PlaceName.ValueNullable;
            var name = place?.Name.ToString() ?? "";
            if (string.IsNullOrWhiteSpace(name))
                name = territory?.PlaceName.ValueNullable?.Name.ToString() ?? "";
            var typeName = type.Name.ToString();
            var hasExact = exact.TryGetValue(point.RowId, out var locations);
            if (string.IsNullOrWhiteSpace(typeName)
                    || !hasExact && (string.IsNullOrWhiteSpace(name) || territory is null || territory.Value.RowId == 0))
                continue;
            pointCount++;
            if (pointCount > 20_000)
                throw new InvalidDataException("Gathering point budget exceeded.");
            var linked = pointItems.TryGetValue(point.RowId, out var linkedIds)
                ? linkedIds.Where(id => !pointBase.Item.Any(x => x.Is<GatheringItem>() && x.RowId == id)).Order().ToArray() : [];
            var itemSetKey = string.Join(",", linked);
            if (!itemSets.TryGetValue(itemSetKey, out var itemSet))
                itemSets.Add(itemSetKey, itemSet = (itemSets.Count, linked));
            GatheringSchedule schedule;
            try
            {
                schedule = GatheringScheduleReader.Read(excel, point.RowId);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                schedule = GatheringSchedule.Unknown;
                if (scheduleFaults++ == 0)
                    reportFault?.Invoke("items.gathering.schedule", ex);
            }
            // 按时段事实驻留，同区域的重复点只保留代表点，不能吞掉不同时间或解锁分组。
            var key = new ScheduleKey(schedule.Kind, At(0), At(1), At(2));
            if (schedules.TryGetValue(key, out var shared))
                schedule = shared;
            else
                schedules.Add(key, schedule);
            GatheringTimeWindow? At(int i) => i < schedule.Windows.Count ? schedule.Windows[i] : null;

            if (hasExact)
            {
                foreach (var location in locations!)
                    Add(location, GatheringLocationKind.Node, location.MapId);
                continue;
            }
            GameMapLocation? area = null;
            GameMapLocation? reference = null;
            uint knownMapId = 0;
            try
            {
                var territoryId = territory!.Value.RowId;
                var mapId = SelectAreaMap(territoryId, point.PlaceName.RowId, areaMaps.GetValueOrDefault(territoryId) ?? []);
                knownMapId = mapId ?? 0;
                if (mapId is { } id && maps.TryGetRow(id, out var map) && map.SizeFactor > 0
                    && excel.GetSheet<ExportedGatheringPoint>().TryGetRow(pointBase.RowId, out var exported)
                    && exported.Radius > 0 && ValidCoordinate(exported.X, exported.Y))
                // ExportedGatheringPoint.X/Y为世界平面X/Z；Y高度未知，地图链接只消费X/Z。
                {
                    area = new(territoryId, map.RowId, exported.X, 0, exported.Y, map.PlaceName.Value.Name.ToString());
                    if (references.TryGetValue(point.RowId, out var positions))
                        reference = GatheringNodePositionReader.Resolve(territoryId, map.RowId, map.TerritoryType.RowId,
                            map.SizeFactor, area.Place, exported.X, exported.Y, exported.Radius, positions);
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (locationFaults++ == 0)
                    reportFault?.Invoke("items.gathering.location", ex);
            }
            Add(area, area is null ? GatheringLocationKind.Unknown : GatheringLocationKind.AreaReference, knownMapId, reference);

            void Add(GameMapLocation? location, GatheringLocationKind kind, uint mapId, GameMapLocation? nodeReference = null)
            {
                var territoryId = location?.TerritoryId ?? territory!.Value.RowId;
                var nodeName = kind == GatheringLocationKind.Node ? location!.Place : name;
                // 仍按游戏区域/时段/物品集合合组，外部坐标不扩大为每个采集点一行。
                var groupKey = (pointBase.RowId, territoryId, point.PlaceName.RowId, point.GatheringSubCategory.RowId,
                    mapId, location, kind, schedule, itemSet.Id);
                var actualLocation = nodeReference ?? location;
                var actualKind = nodeReference is null ? kind : GatheringLocationKind.CommunityNodeReference;
                if (seen.TryGetValue(groupKey, out var index))
                {
                    if (nodeReference is not null && nodes[index].LocationKind == GatheringLocationKind.AreaReference)
                        nodes[index] = nodes[index] with
                        {
                            PointId = point.RowId,
                            Location = actualLocation,
                            LocationKind = actualKind
                        };
                    return;
                }
                seen.Add(groupKey, nodes.Count);
                nodes.Add(new(point.RowId, pointBase.RowId, territoryId, point.PlaceName.RowId,
                    point.GatheringSubCategory.RowId, nodeName, typeName, pointBase.GatheringLevel, actualLocation, actualKind, schedule,
                    ReadArea(territoryId, mapId), isSpecialContentSource, itemSet.Items, location, kind));
            }
        }

        var gatheringItems = excel.GetSheet<GatheringItem>();
        var spearItems = excel.GetSheet<SpearfishingItem>();
        var items = excel.GetSheet<Item>();
        var sources = new List<ItemGatheringSource>();
        var sourceKeys = new Dictionary<SourceKey, int>();
        foreach (var node in nodes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pointBase = bases.GetRow(node.BaseId);
            foreach (var entry in pointBase.Item)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.RowId == 0)
                    continue;
                if (entry.Is<GatheringItem>() && gatheringItems.TryGetRow(entry.RowId, out var gatheringItem) && gatheringItem.RowId != 0)
                {
                    AddGatheringItem(gatheringItem);
                }
                else if (entry.Is<SpearfishingItem>() && spearItems.TryGetRow(entry.RowId, out var spearItem) && spearItem.RowId != 0)
                {
                    var id = spearItem.Item.RowId;
                    if (id == 0 || !items.TryGetRow(id, out var item) || item.RowId == 0 || item.Name.IsEmpty)
                        continue;
                    if (!FirstSource(spearItem.RowId, true))
                        continue;
                    var level = spearItem.GatheringItemLevel.ValueNullable;
                    sources.Add(new ItemGatheringSource(id, spearItem.RowId, node.PointId, node.BaseId, node.Name, node.Type, node.Level,
                        level?.GatheringItemLevel, null, level?.Stars ?? (byte)0, false, true, node.Location, node.LocationKind, node.Schedule)
                    {
                        GatheringTypeId = pointBase.GatheringType.RowId,
                        Area = node.Area,
                        IsSpecialContentSource = node.IsSpecialContentSource
                    });
                }
            }
            foreach (var id in node.LinkedItems)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (pointBase.GatheringType.RowId <= 3 && gatheringItems.TryGetRow(id, out var gatheringItem))
                    AddGatheringItem(gatheringItem);
            }
            if (sources.Count > 100_000)
                throw new InvalidDataException("Gathering source budget exceeded.");

            void AddGatheringItem(GatheringItem gatheringItem)
            {
                var id = gatheringItem.Item.RowId;
                if (id == 0 || !items.TryGetRow(id, out var item) || item.RowId == 0 || item.Name.IsEmpty)
                    return;
                if (!FirstSource(gatheringItem.RowId, false))
                    return;
                var level = gatheringItem.GatheringItemLevel.ValueNullable;
                sources.Add(new ItemGatheringSource(id, gatheringItem.RowId, node.PointId, node.BaseId, node.Name, node.Type, node.Level,
                    level?.GatheringItemLevel, gatheringItem.PerceptionReq > 0 ? gatheringItem.PerceptionReq : null,
                    level?.Stars ?? (byte)0, gatheringItem.IsHidden, false, node.Location, node.LocationKind, node.Schedule)
                {
                    GatheringTypeId = pointBase.GatheringType.RowId,
                    Area = node.Area,
                    IsSpecialContentSource = node.IsSpecialContentSource
                });
            }
            bool FirstSource(uint gatheringId, bool spearfishing)
            {
                var key = new SourceKey(gatheringId, spearfishing, node.BaseId, node.TerritoryId, node.PlaceId,
                    node.SubCategoryId, node.Area?.Key, node.GroupingLocation, node.GroupingKind, node.Schedule);
                if (!sourceKeys.TryGetValue(key, out var index))
                {
                    sourceKeys.Add(key, sources.Count);
                    return true;
                }
                // 不同隐藏物品集合会形成多组；共同物品仍合并为同一地区/时段来源。
                if (node.LocationKind == GatheringLocationKind.CommunityNodeReference
                    && sources[index].LocationKind == GatheringLocationKind.AreaReference)
                    sources[index] = sources[index] with
                    {
                        GatheringPointId = node.PointId,
                        Location = node.Location,
                        LocationKind = node.LocationKind
                    };
                return false;
            }
        }
        return new(Array.AsReadOnly(sources.Distinct().ToArray()), pointCount,
            nodes.Count(x => x.LocationKind == GatheringLocationKind.Node), nodes.Count(x => x.LocationKind == GatheringLocationKind.AreaReference),
            nodes.Count(x => x.LocationKind == GatheringLocationKind.Unknown), nodes.Count(x => x.Schedule.Kind == GatheringScheduleKind.Timed),
            nodes.Count(x => x.Schedule.Kind == GatheringScheduleKind.Ephemeral), nodes.Count(x => x.Schedule.Kind == GatheringScheduleKind.Unknown),
            scheduleFaults, locationFaults, nodes.Count(x => x.LocationKind == GatheringLocationKind.CommunityNodeReference),
            referenceFaults);
    }

    internal static bool AcceptExactLocation(uint pointTerritory, uint pointMap, uint pointPlace,
        uint levelTerritory, uint mapId, uint mapTerritory, int mapSize, float x, float y, float z)
    {
        // 部分GatheringPoint关联未分配地区（Map/Place均为0），可信Level14可补全；
        // 已分配地区发生冲突仍拒收，不能把其他地区坐标嫁接过来。
        return levelTerritory != 0 && mapId != 0 && mapTerritory == levelTerritory && mapSize > 0
            && ValidCoordinate(x, z) && float.IsFinite(y)
            && (pointTerritory == levelTerritory || pointTerritory == 0 || pointMap == 0 && pointPlace == 0);
    }

    internal static uint? SelectAreaMap(uint territoryId, uint placeId, IReadOnlyList<AreaMap> candidates)
    {
        var matching = candidates.Where(x => x.Id != 0 && x.TerritoryId == territoryId).ToArray();
        if (territoryId == 0)
            return null;
        if (matching.Length == 1)
            return matching[0].Id;
        // 多层地图仅接受唯一的子地区对应，不猜TerritoryType.Map所指的默认层。
        var subPlace = matching.Where(x => placeId != 0 && x.SubPlaceId == placeId).ToArray();
        return subPlace.Length == 1 ? subPlace[0].Id : null;
    }
    internal static bool IsSpecialContentTerritory(uint contentFinderConditionId, bool conditionExists)
        => contentFinderConditionId != 0 && conditionExists;

    private static bool ValidCoordinate(float x, float z) => float.IsFinite(x) && float.IsFinite(z)
        && Math.Abs(x) <= 100000 && Math.Abs(z) <= 100000;
}
