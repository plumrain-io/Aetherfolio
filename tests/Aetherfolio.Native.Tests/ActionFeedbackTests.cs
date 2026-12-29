using Aetherfolio.UI;

using Dalamud.Interface.ImGuiNotification;
using Dalamud.Interface.ImGuiNotification.EventArgs;
using Dalamud.Plugin.Services;

internal static class ActionFeedbackTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Action feedback is event driven and rapid copy and export results reuse one host notification", () =>
        {
            var host = new Notifications();
            using var feedback = new ActionFeedback(host);
            feedback.Present("info.nameCopied", 1, 1, Text);
            var shown = host.Items.Single();
            feedback.Present("info.nameCopied", 1, 1, _ => throw new Exception("Unchanged event must not be rendered again."));
            shown.HardExpiry = DateTime.Now.AddSeconds(-1);
            feedback.Present("info.nameCopied", 2, 1, Text);
            Check(shown.HardExpiry > DateTime.Now && host.Items.Count == 1);
            feedback.Present("common.exported", 3, 1, Text);
            Check(host.Items.Count == 1 && shown.Content == Text("common.exported"));
            Check(shown.MinimizedText == shown.Content && shown.Type == NotificationType.Success);
            Check(shown.RespectUiHidden && shown.ExtensionDurationSinceLastInterest == TimeSpan.Zero);
            feedback.Present("inventoryExport.saved", 4, 1, Text);
            Check(host.Items.Count == 1 && shown.Content == Text("inventoryExport.saved") && shown.Type == NotificationType.Success);
            feedback.Present("inventoryExport.pathCopied", 5, 1, Text);
            Check(host.Items.Count == 1 && shown.Content == Text("inventoryExport.pathCopied") && shown.Type == NotificationType.Success);
        });
        test("An expired or dismissed result is released without replay and a new same-key action is visible", () =>
        {
            var host = new Notifications();
            using var feedback = new ActionFeedback(host);
            feedback.Present("info.nameCopied", 1, 1, Text);
            host.Items.Single().DismissNow();
            feedback.Present("info.nameCopied", 1, 1, Text);
            Check(host.Items.Count == 1);
            feedback.Present("info.nameCopied", 2, 1, Text);
            Check(host.Items.Count == 2 && host.Items[1].DismissReason is null);
        });
        test("Action feedback keeps failures and warnings visible and clear and unload dismiss active feedback", () =>
        {
            var host = new Notifications();
            var feedback = new ActionFeedback(host);
            feedback.Present("common.failed", 1, 1, Text);
            Check(host.Items.Single().Type == NotificationType.Error);
            feedback.Present("browse.resolveDraftFirst", 2, 1, Text);
            Check(host.Items.Single().Type == NotificationType.Warning);
            feedback.Present(null, 3, 1, Text);
            Check(host.Items.Single().DismissReason is not null);
            feedback.Present("common.saved", 4, 1, Text);
            feedback.Dispose();
            feedback.Dispose();
            Check(host.Items.Count == 2 && host.Items.All(x => x.DismissReason is not null));
        });
        test("Character scope changes dismiss feedback without replaying the previous character result", () =>
        {
            var host = new Notifications();
            using var feedback = new ActionFeedback(host);
            feedback.Present("info.nameCopied", 1, 1, Text);
            feedback.Present("info.nameCopied", 1, 2, Text);
            feedback.Present("info.nameCopied", 1, 2, Text);
            Check(host.Items.Count == 1 && host.Items[0].DismissReason is not null);
            feedback.Present("info.nameCopied", 2, 2, Text);
            Check(host.Items.Count == 2 && host.Items[1].DismissReason is null);
        });
        test("A notification service failure is not retried every frame and later operations can recover", () =>
        {
            var host = new Notifications { Fail = true };
            using var feedback = new ActionFeedback(host);
            try
            {
                feedback.Present("info.nameCopied", 1, 1, Text);
                throw new Exception("Expected host failure.");
            }
            catch (InvalidOperationException) { }
            feedback.Present("info.nameCopied", 1, 1, Text);
            Check(host.Attempts == 1);
            host.Fail = false;
            feedback.Present("info.nameCopied", 2, 1, Text);
            Check(host.Attempts == 2 && host.Items.Count == 1);
        });
    }

    private static string Text(string key) => "localized:" + key;
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Action feedback assertion failed.");
    }

    private sealed class Notifications : INotificationManager
    {
        public readonly List<Active> Items = [];
        public bool Fail;
        public int Attempts;
        public IActiveNotification AddNotification(Notification notification)
        {
            Attempts++;
            if (Fail)
                throw new InvalidOperationException();
            var active = new Active(notification);
            Items.Add(active);
            return active;
        }
    }

    // 仅为独立进程测试模拟宿主句柄，产品不实现宿主的通知接口。
    private sealed class Active(Notification source) : IActiveNotification
    {
        public string Content { get; set; } = source.Content;
        public string? Title { get; set; } = source.Title;
        public string? MinimizedText { get; set; } = source.MinimizedText;
        public NotificationType Type { get; set; } = source.Type;
        public INotificationIcon? Icon { get; set; } = source.Icon;
        public Dalamud.Interface.Textures.ISharedImmediateTexture? IconTexture { get; set; } = source.IconTexture;
        public DateTime HardExpiry { get; set; } = source.HardExpiry;
        public TimeSpan InitialDuration { get; set; } = source.InitialDuration;
        public TimeSpan ExtensionDurationSinceLastInterest { get; set; } = source.ExtensionDurationSinceLastInterest;
        public bool ShowIndeterminateIfNoExpiry { get; set; } = source.ShowIndeterminateIfNoExpiry;
        public bool RespectUiHidden { get; set; } = source.RespectUiHidden;
        public bool Minimized { get; set; } = source.Minimized;
        public bool UserDismissable { get; set; } = source.UserDismissable;
        public float Progress { get; set; } = source.Progress;
        public long Id => 1;
        public DateTime CreatedAt { get; } = DateTime.Now;
        public DateTime EffectiveExpiry => HardExpiry;
        public NotificationDismissReason? DismissReason
        {
            get; private set;
        }
        public void DismissNow() => DismissReason = default(NotificationDismissReason);
        public void ExtendBy(TimeSpan extension) => HardExpiry += extension;
        public event Action<INotificationDismissArgs> Dismiss { add { } remove { } }
        public event Action<INotificationClickArgs> Click { add { } remove { } }
        public event Action<INotificationDrawArgs> DrawActions { add { } remove { } }
    }
}
