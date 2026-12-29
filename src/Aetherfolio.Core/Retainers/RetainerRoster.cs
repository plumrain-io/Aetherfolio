using System.Text.Json;

namespace Aetherfolio.Core;

/// <summary>当前已审计版本可用于雇员的职业/等级。未分配或异常字节不构造资格事实。</summary>
public sealed record RetainerProfession(byte ClassJobId, byte Level)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => ClassJobId is >= 1 and <= 42 && ClassJobId is not (>= 8 and <= 15) and not 36
        && Level is >= 1 and <= 100;
    public static RetainerProfession? FromObserved(byte classJobId, byte level)
    {
        var value = new RetainerProfession(classJobId, level);
        return value.IsValid ? value : null;
    }
}

public sealed record RetainerRosterEntry(ulong Token, string? Name, RetainerProfession? Profession = null);

/// <summary>名单与库存分别采集。列入名单不代表库存已加载，更不能证明库存为零。</summary>
public sealed class RetainerRosterSnapshot
{
    public DateTimeOffset CapturedAt
    {
        get;
    }
    public IReadOnlyList<RetainerRosterEntry> Entries
    {
        get;
    }
    public RetainerRosterSnapshot(DateTimeOffset capturedAt, IEnumerable<RetainerRosterEntry> entries)
    {
        var frozen = entries.ToArray();
        if (capturedAt == default || frozen.Length > 10 || frozen.Any(x => x is null || x.Token == 0
            || x.Profession is { IsValid: false }
            || x.Name is not null && (string.IsNullOrWhiteSpace(x.Name) || x.Name.Length > 32 || x.Name.Any(char.IsControl)))
            || frozen.Select(x => x.Token).Distinct().Count() != frozen.Length)
            throw new InvalidDataException("Invalid retainer roster.");
        CapturedAt = capturedAt;
        Entries = Array.AsReadOnly(frozen);
    }
    public bool SameContents(RetainerRosterSnapshot other) => Entries.SequenceEqual(other.Entries);
}

/// <summary>只保存托管身份和访问上下文；没有原生地址。ObjectId用于识别同一雇员再次被召唤。</summary>
public sealed record RetainerObservation(RetainerRosterSnapshot Roster, ulong ActiveToken, uint ObjectId, bool IsListOpen,
    IReadOnlyDictionary<ulong, int>? MarketCounts = null);

/// <summary>跨帧确认的完整名单身份；持久化修剪不依赖姓名、库存是否已加载或单个样本时间。</summary>
public sealed class RetainerCacheMembership
{
    public DateTimeOffset CapturedAt
    {
        get;
    }
    public IReadOnlyList<ulong> Tokens
    {
        get;
    }

    public RetainerCacheMembership(DateTimeOffset capturedAt, IReadOnlyList<ulong> tokens)
    {
        if (capturedAt == default || tokens is null || tokens.Count > 10
            || tokens.Any(x => x == 0) || tokens.Distinct().Count() != tokens.Count)
            throw new InvalidDataException("Invalid retainer cache membership.");
        CapturedAt = capturedAt;
        Tokens = Array.AsReadOnly(tokens.Order().ToArray());
    }

    public bool Includes(ulong token) => Tokens.Contains(token);

    public static RetainerCacheMembership FromRoster(RetainerRosterSnapshot roster)
        => new(roster.CapturedAt, roster.Entries.Select(x => x.Token).ToArray());

    public static RetainerCacheMembership? Latest(RetainerCacheMembership? existing, RetainerCacheMembership? incoming)
        => existing is not null && (incoming is null || existing.CapturedAt >= incoming.CapturedAt) ? existing : incoming;
}

/// <summary>独立角色名单缓存；整份名单按采样时间拒绝旧加载实例晚写。</summary>
public sealed class RetainerRosterCacheStore(string path, string scope)
{
    private readonly InventoryCacheFile file = new(path, scope);
    public string FilePath => file.FilePath;
    public bool CanRebuildAfterLoadFailure => file.CanRebuildAfterLoadFailure;
    public bool RecoveredOnLoad => file.RecoveredOnLoad;
    public RetainerRosterSnapshot? Load() => file.Load(Read);
    public void Save(RetainerRosterSnapshot sample) => file.Save(Document(sample), json =>
    {
        var existing = Read(json);
        return Document(existing.CapturedAt > sample.CapturedAt ? existing : sample);
    });
    private CacheDocument Document(RetainerRosterSnapshot sample) => new(1, scope, sample.CapturedAt, sample.Entries.ToArray());
    private RetainerRosterSnapshot Read(JsonElement json)
    {
        var document = json.Deserialize<CacheDocument>(InventoryCacheFile.Options);
        if (document is null || document.Schema != 1 || document.Scope != scope || document.Entries is null)
            throw new InvalidDataException("Invalid retainer roster scope or schema.");
        return new(document.CapturedAt, document.Entries);
    }
    private sealed record CacheDocument(int Schema, string Scope, DateTimeOffset CapturedAt, RetainerRosterEntry[] Entries);
}
