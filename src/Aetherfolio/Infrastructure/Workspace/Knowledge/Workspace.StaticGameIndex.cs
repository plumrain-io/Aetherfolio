using Aetherfolio.Game;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private SqliteStaticGameIndex StaticGameIndex
    {
        get;
    }

    private IReadOnlyDictionary<uint, int> ReadRelatedRecipeCounts(uint[] ids, CancellationToken token)
    {
        var counts = new Dictionary<uint, int>();
        string status = "staticIndex.unavailable";
        bool Read()
        {
            counts.Clear();
            if (!StaticGameIndex.TryGetRecipeOutputCounts(ids, token, out var result, out status))
                return false;
            foreach (var (id, count) in result)
                counts[id] = count;
            return true;
        }
        if (!Read() && StaticGameIndex.IsEnabled)
        {
            using var operation = Trace.Start("staticIndex.recipeOutputs.rebuild");
            if (StaticGameIndex.TryStoreRecipeOutputs(Game.ReadRecipeOutputIds(token), token, out var size, out status))
            {
                token.ThrowIfCancellationRequested();
                Read();
            }
            operation.Success($"status={status};items={size}");
        }
        token.ThrowIfCancellationRequested();
        Trace.Event("staticIndex.recipeOutputs.query", $"status={status};requested={ids.Length};resolved={counts.Count}");
        return counts;
    }
}
