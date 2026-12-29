using System.Text.Json;

namespace Aetherfolio.Core;

public sealed partial class CharacterDataPartition
{
    public AchievementCounterStore OpenAchievementCounters(ulong currentCharacter)
    {
        var directory = CurrentDirectory(currentCharacter);
        return new(Path.Combine(directory, "achievement-counters.json"), Path.GetFileName(directory));
    }
}

/// <summary>只保存已确认计数及其采样时间，不保存完成位图、请求队列或失败占位值。</summary>
public sealed class AchievementCounterStore(string path, string scope)
{
    private sealed record Document(int Schema, string Scope, Dictionary<uint, AchievementCounter> Counters);
    private readonly InventoryCacheFile file = new(path, scope);
    public string FilePath => file.FilePath;

    public IReadOnlyDictionary<uint, AchievementCounter> Load() => file.Load(Read)?.Counters ?? [];

    public void Save(IReadOnlyDictionary<uint, AchievementCounter> snapshot)
    {
        var next = new Document(1, scope, snapshot.ToDictionary());
        Validate(next);
        file.Save(next, root =>
        {
            // 同一角色可能有较晚落盘的另一批，按成就合并，不能整份替换。
            foreach (var (id, previous) in Read(root).Counters)
                if (!next.Counters.TryGetValue(id, out var current) || previous.ObservedAt > current.ObservedAt)
                    next.Counters[id] = previous;
            Validate(next);
            return next;
        });
    }

    private Document Read(JsonElement root)
    {
        var document = root.Deserialize<Document>(InventoryCacheFile.Options);
        Validate(document);
        return document!;
    }

    private void Validate(Document? document)
    {
        if (document is not { Schema: 1, Counters.Count: <= 20_000 } || document.Scope != scope
            || document.Counters.Any(x => x.Key == 0 || x.Value is null || x.Value.Maximum == 0
                || x.Value.Current > x.Value.Maximum || x.Value.ObservedAt == default))
            throw new InvalidDataException("Invalid achievement counter snapshot.");
    }
}
