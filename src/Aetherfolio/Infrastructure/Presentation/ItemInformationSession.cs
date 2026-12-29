using Aetherfolio.Core;
using Aetherfolio.Game;

namespace Aetherfolio.Infrastructure;

public enum ItemInformationNavigation
{
    Entry,
    Related,
    Back,
    Close
}

public sealed record PendingItemInformation(ItemFact? Item, bool Hq, ItemInformationNavigation Navigation);
public readonly record struct ItemInformationStamp(long Scope, long Revision, ItemKey Item);

/// <summary>单次查看链拥有身份、品质、草稿与返回历史；不依赖窗口、目录或 ImGui。</summary>
public sealed class ItemInformationSession
{
    private const int MaximumHistory = 64;
    private readonly List<ItemKey> history = [];
    public ItemFact? Item
    {
        get; private set;
    }
    public ItemKey Key => new(Item?.Id ?? 0, Hq);
    public bool Hq
    {
        get; private set;
    }
    public bool IsOpen => Item is not null;
    public long Scope
    {
        get; private set;
    }
    public long Revision
    {
        get; private set;
    }
    public bool CanGoBack => history.Count > 0;
    public int HistoryCount => history.Count;
    public PendingItemInformation? Pending
    {
        get; private set;
    }
    public string Tags { get; set; } = "";
    public string Note { get; set; } = "";
    public bool Protected
    {
        get; set;
    }
    public long Retain
    {
        get; set;
    }
    public bool InputValid { get; set; } = true;
    public ItemInformationStamp Stamp => new(Scope, Revision, Key);

    public bool IsCurrent(ItemInformationStamp stamp)
        => IsOpen && stamp == Stamp;

    public bool IsDirty(PersonalData data)
        => Item is not null && (!InputValid || !PersonalDataEditor.Matches(data, Key, Tags, Note, Protected, Retain));

    public bool Request(ItemFact? item, bool hq, ItemInformationNavigation navigation, bool dirty)
    {
        if (navigation != ItemInformationNavigation.Close && (item is null || item.Id == 0 || hq && !item.CanHq))
            return false;
        if (navigation != ItemInformationNavigation.Close && IsOpen && Key == new ItemKey(item!.Id, hq))
        {
            Pending = null;
            return true;
        }
        var request = new PendingItemInformation(item, hq, navigation);
        if (dirty)
        {
            Pending = request;
            return true;
        }
        Apply(request);
        return true;
    }

    public bool Back(Func<ItemKey, ItemFact?> resolve, bool dirty)
    {
        if (history.Count == 0 || resolve(history[^1]) is not { } target)
            return false;
        return Request(target, history[^1].IsHQ, ItemInformationNavigation.Back, dirty);
    }

    public bool Resolve(bool save, Func<bool> persist)
    {
        if (Pending is not { } pending)
            return false;
        var before = Stamp;
        if (save && !persist())
            return false;
        // 保存回调不得在角色或目标已经变化后继续应用原请求。
        if (before != Stamp || Pending != pending)
            return false;
        Apply(pending);
        return true;
    }

    public void CancelPending() => Pending = null;

    public void LoadPolicy(PersonalData data)
    {
        var policy = data.Items.FirstOrDefault(x => x.Item == Key);
        Tags = policy is null ? "" : string.Join(", ", policy.Tags);
        Note = policy?.Note ?? "";
        Protected = policy?.IsProtected ?? false;
        Retain = policy?.RetainQuantity ?? 0;
        InputValid = true;
    }

    public void Reset(long scope)
    {
        Scope = scope;
        Apply(new(null, false, ItemInformationNavigation.Close));
    }

    private void Apply(PendingItemInformation request)
    {
        if (request.Navigation == ItemInformationNavigation.Related && IsOpen)
        {
            if (history.Count == MaximumHistory)
                history.RemoveAt(0);
            history.Add(Key);
        }
        else if (request.Navigation == ItemInformationNavigation.Back)
        {
            if (history.Count > 0)
                history.RemoveAt(history.Count - 1);
        }
        else
            history.Clear();
        Item = request.Navigation == ItemInformationNavigation.Close ? null : request.Item;
        Hq = Item is not null && request.Hq;
        Pending = null;
        Tags = Note = "";
        Protected = false;
        Retain = 0;
        InputValid = true;
        Revision++;
    }
}
