using System.Diagnostics;

using Aetherfolio.Core;

namespace Aetherfolio.Infrastructure;

public sealed partial class Workspace
{
    public Uri? ExternalReferenceUrl(uint itemId, ItemReferenceSite site)
    {
        if (disposed || Game.FindItem(itemId) is not { } item)
            return null;
        return ItemExternalReferences.Url(site, itemId, Game.ItemNamesAreChinese ? item.Name : null,
            Knowledge?.FishMethods(itemId) ?? ItemFishingMethod.None);
    }

    /// <summary>只响应明确点击；只传递静态物品身份，不附带角色、库存、查询或个人策略。</summary>
    public void OpenExternalReference(uint itemId, ItemReferenceSite site)
    {
        if (ExternalReferenceUrl(itemId, site) is not { } url)
            return;
        OpenBrowser(url, "items.external.open", $"itemId={itemId};site={site}");
    }

    internal void OpenProjectLink(ProjectLink link)
    {
        if (!disposed)
            OpenBrowser(link.Url, "settings.about.open", $"link={link.Id}");
    }

    private void OpenBrowser(Uri url, string operationName, string details)
    {
        ExceptionBoundary.Run(operationName, () =>
        {
            using var process = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
            Trace.Event(operationName, details);
        }, (operation, error) =>
        {
            NoticeKey = "external.failed";
            Trace.Fault(operation, error);
        });
    }
}
