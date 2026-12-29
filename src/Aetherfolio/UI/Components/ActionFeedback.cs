using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;

namespace Aetherfolio.UI;

/// <summary>操作结果使用宿主通知层；不占页面布局，连续操作只更新同一条通知。</summary>
internal sealed class ActionFeedback(INotificationManager notifications) : IDisposable
{
    private IActiveNotification? active;
    private long observedRevision = -1;
    private long observedScope = -1;
    private bool initialized;

    public void Present(string? key, long revision, long scope, Func<string, string> text)
    {
        if (active?.DismissReason is not null)
            active = null;
        if (initialized && observedScope != scope)
        {
            // 换角色不重放上一作用域的提示；下一次显式操作仍可使用同一文案。
            observedScope = scope;
            observedRevision = revision;
            Dismiss();
            return;
        }
        initialized = true;
        observedScope = scope;
        if (observedRevision == revision)
            return;
        // 先消费事件；宿主服务或本地化失败时由外层异常边界接住，不逐帧重试。
        observedRevision = revision;
        if (key is null)
        {
            Dismiss();
            return;
        }
        var content = text(key);
        var type = Type(key);
        var duration = type == NotificationType.Success ? TimeSpan.FromSeconds(2.5) : TimeSpan.FromSeconds(6);
        var expiry = DateTime.Now + duration;
        if (active is null)
        {
            active = notifications.AddNotification(new Notification
            {
                Title = text("app.title"),
                Content = content,
                MinimizedText = content,
                Type = type,
                InitialDuration = TimeSpan.MaxValue,
                HardExpiry = expiry,
                ExtensionDurationSinceLastInterest = TimeSpan.Zero,
                RespectUiHidden = true,
                Minimized = false
            });
        }
        else
        {
            active.Title = text("app.title");
            active.Content = active.MinimizedText = content;
            active.Type = type;
            active.HardExpiry = expiry;
        }
    }

    private static NotificationType Type(string key) => key switch
    {
        "info.nameCopied" or "info.linkPrinted" or "common.saved" or "common.exported"
            or "craftingList.copiedArtisan" or "craftingList.copiedMaterials"
            or "inventoryExport.saved" or "inventoryExport.pathCopied"
            or "filters.applied" or "checklist.added" or "notebook.opened" => NotificationType.Success,
        "common.failed" or "notebook.block.failed" => NotificationType.Error,
        _ => NotificationType.Warning
    };

    private void Dismiss()
    {
        var notification = active;
        active = null;
        notification?.DismissNow();
    }

    public void Dispose() => Dismiss();
}
