using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    private sealed record ItemLinkRequest(ItemKey Item, long ScopeRevision);
    private ItemLinkRequest? requestedItemLink;
    private readonly Action<ItemKey> printItemLink;
    public bool CanPrintItemLink => !disposed && !updatesPaused && session.CanRead && Game.IsCompatible;

    public void RequestItemLink(ItemKey item)
    {
        if (!CanPrintItemLink)
        {
            NoticeKey = "info.linkUnavailable";
            return;
        }
        // 只复制物品身份；不保留选择对象、原生指针或动态名称。连续点击在同一帧合并。
        Interlocked.Exchange(ref requestedItemLink, new(item, PersonalScopeRevision));
    }

    private void PrintRequestedItemLink()
    {
        if (Interlocked.Exchange(ref requestedItemLink, null) is not { } request)
            return;
        if (!CanPrintItemLink || request.ScopeRevision != PersonalScopeRevision)
            return;
        ExceptionBoundary.Run("items.link.print", () =>
        {
            var item = Game.FindItem(request.Item.ItemId);
            if (item is null || request.Item.IsHQ && !item.CanHq)
            {
                NoticeKey = "info.linkUnavailable";
                return;
            }
            printItemLink(request.Item);
            NoticeKey = "info.linkPrinted";
            Trace.Event("items.link.print", $"itemId={request.Item.ItemId} hq={request.Item.IsHQ}");
        }, (name, error) =>
{
    NoticeKey = "info.linkUnavailable";
    Trace.Fault(name, error);
});
    }
}
