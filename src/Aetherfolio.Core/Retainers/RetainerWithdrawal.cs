using System.Text.Json;

namespace Aetherfolio.Core;

public enum WithdrawalMode
{
    Fixed, TopUp
}

public sealed record RetainerWithdrawalItem(uint ItemId, long Quantity, bool Hq = false)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ItemKey Key => new(ItemId, Hq);
}

public sealed record RetainerWithdrawalSlot(ItemKey Item, uint Container, int Slot, long Quantity);
public sealed record RetainerWithdrawalTransfer(RetainerWithdrawalSlot Source, long Quantity,
    long BagBefore, long RetainerBefore)
{
    public bool RequiresQuantityInput => Source.Item.ItemId is >= 2 and <= 19 || Quantity < Source.Quantity;
}

/// <summary>有界提取清单；仅在双向库存差额完全匹配后减少剩余量，不猜测失败动作。</summary>
public sealed class RetainerWithdrawal
{
    public const int MaximumJsonLength = 65536;
    private static readonly JsonSerializerOptions ImportOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };
    private readonly Dictionary<ItemKey, long> remaining;
    private readonly Dictionary<ItemKey, long>? targets;
    private readonly Dictionary<ItemKey, long> allowance;
    public WithdrawalMode Mode => targets == null ? WithdrawalMode.Fixed : WithdrawalMode.TopUp;
    public IReadOnlyDictionary<ItemKey, long> Actionable => targets == null ? Remaining
        : remaining.ToDictionary(kv => kv.Key, kv => Math.Min(kv.Value, allowance[kv.Key]));
    public bool LimitReached => targets != null && remaining.Any(x => x.Value > allowance[x.Key]);
    public IReadOnlyDictionary<ItemKey, long> Remaining
    {
        get;
    }
    public long Retrieved
    {
        get; private set;
    }
    public RetainerWithdrawalTransfer? Pending
    {
        get; private set;
    }
    public bool Complete => remaining.Values.All(x => x == 0);

    public RetainerWithdrawal(IEnumerable<RetainerWithdrawalItem> items,
        IReadOnlyDictionary<ItemKey, long>? topUpLimits = null)
    {
        var list = items.Take(201).ToArray();
        if (list.Length is < 1 or > 200 || list.Any(x => x is null || x.ItemId < 2 || x.Quantity is < 1 or > 999999)
            || list.Select(x => x.Key).Distinct().Count() != list.Length)
            throw new ArgumentException("retainer.withdraw.invalid");
        remaining = list.ToDictionary(x => x.Key, x => x.Quantity);
        if (topUpLimits != null)
        {
            targets = new(remaining);
            foreach (var (key, target) in targets)
            {
                if (!topUpLimits.TryGetValue(key, out var limit) || limit < 0 || limit > target)
                    throw new ArgumentException("retainer.withdraw.invalid");
                remaining[key] = limit;
            }
        }
        allowance = new(remaining);
        Remaining = new System.Collections.ObjectModel.ReadOnlyDictionary<ItemKey, long>(remaining);
    }

    public static RetainerWithdrawal Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        if (json.Length > MaximumJsonLength)
            throw new ArgumentException("retainer.withdraw.invalid");
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("retainer.withdraw.invalid");
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("retainer.withdraw.invalid");
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in entry.EnumerateObject())
                if (!names.Add(property.Name))
                    throw new ArgumentException("retainer.withdraw.invalid");
        }
        return new(JsonSerializer.Deserialize<RetainerWithdrawalItem[]>(json, ImportOptions) ?? throw new ArgumentException("retainer.withdraw.invalid"));
    }

    public RetainerWithdrawalTransfer? Prepare(IEnumerable<RetainerWithdrawalSlot> slots,
        IReadOnlyDictionary<ItemKey, long> bag, Func<ItemKey, long> capacity)
    {
        if (Pending is not null)
            return Pending;
        // 仅无在途时用完整现场背包重算；授权余量独立递减，消耗不会扩大上限。
        if (targets != null)
            foreach (var (key, target) in targets)
                remaining[key] = Math.Max(0, target - bag.GetValueOrDefault(key));
        var all = slots.ToArray();
        foreach (var slot in all)
        {
            var needed = Math.Min(remaining.GetValueOrDefault(slot.Item), allowance.GetValueOrDefault(slot.Item));
            var amount = Math.Min(Math.Min(needed, slot.Quantity), capacity(slot.Item));
            if (amount <= 0)
                continue;
            Pending = new(slot, amount, bag.GetValueOrDefault(slot.Item),
                all.Where(x => x.Item == slot.Item).Sum(x => x.Quantity));
            return Pending;
        }
        return null;
    }

    public bool Confirm(long bagNow, long retainerNow)
    {
        if (Pending is not { } transfer || bagNow - transfer.BagBefore != transfer.Quantity
            || transfer.RetainerBefore - retainerNow != transfer.Quantity)
            return false;
        var key = transfer.Source.Item;
        allowance[key] -= transfer.Quantity;
        remaining[key] = targets == null ? remaining[key] - transfer.Quantity : Math.Max(0, targets[key] - bagNow);
        Retrieved += transfer.Quantity;
        Pending = null;
        return true;
    }
}
