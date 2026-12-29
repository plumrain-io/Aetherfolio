using Aetherfolio.Core;

using Lumina.Excel.Sheets;

namespace Aetherfolio.Game;

public sealed partial class LocalGameData
{
    private IReadOnlyList<ItemVentureSource> ReadVentureSources(CancellationToken cancellationToken, out bool complete)
    {
        var normal = data.GetExcelSheet<RetainerTaskNormal>();
        var result = new List<ItemVentureSource>();
        var rejected = 0;
        var jobDefinitions = data.GetExcelSheet<ClassJob>().Select(x => new EquipmentJobDefinition(x.RowId,
            x.Abbreviation.ToString(), x.Name.ToString())).ToArray();
        var flags = typeof(ClassJobCategory).GetProperties().Where(x => x.PropertyType == typeof(bool)
            && x.GetIndexParameters().Length == 0).ToArray();
        var categories = new Dictionary<uint, ItemJobRestriction>();
        foreach (var task in data.GetExcelSheet<RetainerTask>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (task.RowId == 0 || task.IsRandom || task.Task.RowId == 0)
                continue;
            if (!normal.TryGetRow(task.Task.RowId, out var output) || output.Item.RowId == 0)
                continue;
            var category = task.ClassJobCategory.Value;
            if (!categories.TryGetValue(category.RowId, out var restriction))
            {
                restriction = EquipmentJobReader.Resolve(category.RowId, category.Name.ToString(),
                    flags.Select(x => new KeyValuePair<string, bool>(x.Name, (bool)x.GetValue(category)!)), jobDefinitions);
                categories.Add(category.RowId, restriction);
            }
            var source = new ItemVentureSource(task.RowId, output.Item.RowId,
                task.ClassJobCategory.Value.Name.ToString(), task.RetainerLevel, task.VentureCost,
                task.MaxTimemin, task.RequiredItemLevel, task.RequiredGathering,
                Array.AsReadOnly(output.Quantity.Select(x => (int)x).ToArray()))
            {
                ClassJobIds = Array.AsReadOnly(restriction.Jobs.Select(x => x.ClassJobId).ToArray()),
                JobRequirementsKnown = restriction.IsComplete,
            };
            var quantityStat = source.ClassJobIds.Count == 1 && source.ClassJobIds[0] == 18
                ? RetainerVentureStat.FishingPerception
                : source.ClassJobIds.Count > 0 && source.ClassJobIds.All(x => x is 16 or 17)
                    ? RetainerVentureStat.Perception
                    : source.ClassJobIds.Count > 0 && source.ClassJobIds.All(x => x is not (16 or 17 or 18))
                        ? RetainerVentureStat.ItemLevel : RetainerVentureStat.Unknown;
            if (source.JobRequirementsKnown && quantityStat != RetainerVentureStat.Unknown
                && task.RetainerTaskParameter.ValueNullable is { } parameters)
            {
                var thresholds = quantityStat switch
                {
                    RetainerVentureStat.FishingPerception => parameters.PerceptionFSH.Select(x => (int)x).ToArray(),
                    RetainerVentureStat.Perception => parameters.PerceptionDoL.Select(x => (int)x).ToArray(),
                    _ => parameters.ItemLevelDoW.Select(x => (int)x).ToArray()
                };
                if (thresholds.Length + 1 == source.QuantityTiers.Count
                    && thresholds.All(x => x >= 0) && thresholds.SequenceEqual(thresholds.Order()))
                    source = source with
                    {
                        QuantityStat = quantityStat,
                        YieldTiers = Array.AsReadOnly(new[] { new RetainerVentureTier(0, source.QuantityTiers[0]) }
                            .Concat(thresholds.Select((x, i) => new RetainerVentureTier(x, source.QuantityTiers[i + 1]))).ToArray())
                    };
            }
            if (!source.IsValid)
            {
                rejected++;
                continue;
            }
            result.Add(source);
        }
        complete = rejected == 0;
        trace.Event("items.ventures.read", $"accepted={result.Count};rejected={rejected}");
        return result;
    }
}
