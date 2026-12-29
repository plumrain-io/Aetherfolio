using Aetherfolio.Core;
using Aetherfolio.Game;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>详情独立于工作台。窗口只绘制自身 Session，不借用目录的选择与筛选。</summary>
public sealed class ItemInformationWindow : WorkspaceWindow, IDisposable
{
    private readonly Workspace services;
    private readonly ItemInformationSession session;
    private readonly ItemInfoPanel panel;
    private readonly ItemPolicyEditor policy;
    private readonly Action<ItemKey> openSources;
    private readonly Action openMain;
    private readonly ExceptionCircuitBreaker drawing = new();
    private StyleScope? windowStyle;
    private long revision = -1;
    private string contextTag = "";
    private bool disposed;
    public bool IsInline
    {
        get; private set;
    }
    public Func<bool> CanAttach { get; set; } = () => false;
    public Action<uint, bool>? SearchRelatedRecipes
    {
        get; set;
    }
    private int lastDrawFrame = -1;
    private bool previousInline;
    private float scroll;
    private int selectedTab;
    private bool hostChanged;
    public override string RecoveryTitle => session.Item?.Name ?? T("ui.item.detail");
    public override FontAwesomeIcon RecoveryIcon => FontAwesomeIcon.Book;

    public ItemInformationWindow(Workspace services, ITextureProvider textures, Action<ItemKey> openSources, Action openMain)
        : base(services.Text, "ui.item.detail", "Aetherfolio.ItemInformation")
    {
        this.services = services;
        session = services.ItemInformation;
        this.openSources = openSources;
        this.openMain = openMain;
        panel = new(services, new(
            (item, key) => services.OpenItemInformation(item, key.IsHQ, related: true),
            DrawContext, SearchRecipes: (item, _) =>
            {
                SearchRelatedRecipes?.Invoke(item.Id, false);
            }, SearchAchievements: item =>
            {
                if (services.SearchAchievementsForItem(item.Id))
                    openMain();
            }, OpenSources: openSources,
            SearchRecipeUses: (item, _) => SearchRelatedRecipes?.Invoke(item.Id, true)), textures);
        policy = new(services, session);
        Size = new(540, 650);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new(360, 300),
            MaximumSize = new(float.MaxValue, float.MaxValue)
        };
    }

    public void Open()
    {
        if (disposed || !session.IsOpen)
            return;
        drawing.Reset();
        if (!IsInline)
            Restore();
    }

    public void OpenFloating()
    {
        hostChanged |= IsInline;
        IsInline = false;
        Open();
    }

    public bool Attach()
    {
        if (!session.IsOpen || !CanAttach())
        {
            services.NoticeKey = "window.attachUnavailable";
            return false;
        }
        IsInline = true;
        IsOpen = false;
        hostChanged = true;
        return true;
    }

    public void DrawInline()
    {
        if (IsInline && session.IsOpen)
            drawing.Run("ui.information.inline", DrawCore, Report, StopDrawing);
    }

    public void Synchronize()
    {
        if (disposed)
            return;
        if (!session.IsOpen || session.Scope != services.PersonalScopeRevision)
        {
            IsOpen = false;
            IsInline = false;
            if (revision != -1)
                ReleaseView();
        }
        else if (revision != -1 && revision != session.Revision)
            ReleaseView();
    }

    private string T(string key) => services.Text.T(key);
    private void Report(string operation, Exception error) => services.Trace.Fault(operation, error);
    private void ReleaseView()
    {
        panel.Reset();
        policy.Reset();
        contextTag = "";
        revision = -1;
    }

    public override void OnClose() => ExceptionBoundary.Run("ui.information.close", () =>
    {
        if (IsInline)
            return;
        services.CloseItemInformation();
        IsOpen = session.IsOpen;
        if (IsOpen)
            BringToFront();
        else
            ReleaseView();
    }, Report);

    public override void PreDraw() => drawing.Run("ui.information.preDraw", () =>
    {
        SetWindowTitle(RecoveryTitle);
        windowStyle = Theme.Window();
    }, Report, StopDrawing);
    public override void PostDraw()
    {
        var style = windowStyle;
        windowStyle = null;
        ExceptionBoundary.Run("ui.information.postDraw", () => style?.Dispose(), Report, StopDrawing);
    }
    public override void Draw() => drawing.Run("ui.information.draw", DrawCore, Report, StopDrawing);

    private void DrawCore()
    {
        if (lastDrawFrame == ImGui.GetFrameCount())
            return;
        lastDrawFrame = ImGui.GetFrameCount();
        if (!IsInline)
            RepairRestoredBounds();
        if (previousInline != IsInline || hostChanged)
        {
            hostChanged = true;
            ImGui.SetScrollY(scroll);
            previousInline = IsInline;
        }
        else
            scroll = ImGui.GetScrollY();
        using var style = Theme.Content();
        using var tooltip = Theme.TooltipArea();
        if (Button(IsInline ? "window.detach" : "window.attach", "host"))
        {
            if (IsInline)
                OpenFloating();
            else
                Attach();
            return;
        }
        if (IsInline)
        {
            ActionFlow.Next(T("common.close"));
            if (Button("common.close", "inlineClose"))
            {
                services.CloseItemInformation();
                if (!session.IsOpen)
                    IsInline = false;
                return;
            }
        }
        if (session.Scope != services.PersonalScopeRevision || session.Item is not { } item)
        {
            IsOpen = false;
            ReleaseView();
            return;
        }
        if (revision != session.Revision)
        {
            ReleaseView();
            revision = session.Revision;
            ImGui.SetScrollY(0);
        }
        if (session.Pending is { } pending)
        {
            Theme.Wrapped(T(pending.Navigation == ItemInformationNavigation.Close
                ? "info.closeDraft" : "browse.pendingSelection"), color: Theme.Warning);
            if (pending.Item is { } target)
                Theme.Wrapped(target.Name + (pending.Hq ? " · HQ" : " · NQ"));
            ImGui.BeginDisabled(!services.CanSave || !session.InputValid);
            try
            {
                if (Button("browse.saveContinue", "saveContinue"))
                    services.ContinueItemSelection(true);
            }
            finally
            {
                ImGui.EndDisabled();
            }
            ActionFlow.Next(T("browse.discardContinue"));
            if (Button("browse.discardContinue", "discardContinue"))
                services.ContinueItemSelection(false);
            ActionFlow.Next(T("browse.cancel"));
            if (Button("browse.cancel", "cancelPending"))
                services.CancelItemSelection();
            ImGui.Separator();
            // 本帧不能用切换前的 item 继续绘制另一个身份或已经关闭的草稿。
            if (revision != session.Revision)
                return;
        }
        if (session.CanGoBack)
        {
            if (Button("info.backRelated", "back"))
                services.BackItemInformation();
        }
        if (revision != session.Revision)
            return;
        var key = session.Key;
        var tabToRestore = selectedTab;
        if (!ImGui.BeginTabBar("information.sections"))
            return;
        try
        {
            if (ImGui.BeginTabItem(T("ui.item.detail") + "###facts", hostChanged && tabToRestore == 0 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
            {
                selectedTab = 0;
                try
                {
                    var next = panel.Draw("information", item, key);
                    if (next != key)
                        services.OpenItemInformation(item, next.IsHQ, related: true);
                }
                finally
                {
                    ImGui.EndTabItem();
                }
            }
            if (session.Key == key && session.Revision == revision
                && !ItemDetailApplicability.IsBalance(item.Id)
                && ImGui.BeginTabItem(T("item.policy") + "###policy", hostChanged && tabToRestore == 1 ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None))
            {
                selectedTab = 1;
                try
                {
                    policy.Draw();
                }
                finally
                {
                    ImGui.EndTabItem();
                }
            }
        }
        finally
        {
            ImGui.EndTabBar();
            hostChanged = false;
        }
    }

    private bool Button(string key, string id)
    {
        using var button = Theme.Button(false);
        return ImGui.Button(T(key) + "###information." + id);
    }

    private void DrawContext(ItemFact item, ItemKey key)
    {
        if (!ImGui.BeginPopupContextItem("information.context", ImGuiPopupFlags.MouseButtonRight))
            return;
        try
        {
            if (ImGui.MenuItem(T("info.copyName")))
            {
                ImGui.SetClipboardText(item.Name);
                services.NoticeKey = "info.nameCopied";
            }
            NotebookActions.Menu(services, item.Id);
            ItemExternalReferenceMenu.Draw(services, item.Id);
            if (services.HasKnownVendorSource(key) && ImGui.MenuItem(T("info.findVendorLocations")))
                openSources(key);
            if (ImGui.MenuItem(T("info.findHeld")))
            {
                services.FindHeldItem(key);
                openMain();
            }
            ItemTagContextMenu.Draw(services, key, ref contextTag, tag =>
            {
                if (services.ApplyTagFilter(tag, includeMissing: true))
                    openMain();
            });
        }
        finally
        {
            ImGui.EndPopup();
        }
    }

    public void StopDrawing()
    {
        IsOpen = false;
        IsInline = false;
        // 绘制故障保留 Session 草稿；用户再次打开时才恢复绘制。
        ReleaseView();
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        IsOpen = false;
        IsInline = false;
        services.CloseItemInformation(force: true);
        ReleaseView();
    }
}
