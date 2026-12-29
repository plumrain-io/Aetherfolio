using System.Numerics;

using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>纯托管浮动入口；复用宿主共享纹理，不订阅游戏Hook或启动库存读取。</summary>
internal sealed class FloatingLauncherWindow : Window, IDisposable
{
    private readonly Workspace state;
    private readonly Action open, settings;
    private readonly Func<bool> isMainOpen;
    private ISharedImmediateTexture? icon;
    private readonly ExceptionCircuitBreaker drawing = new();
    private readonly FloatingLauncherBar bar = new();
    private Vector2? preferredOffset;
    private long positionRevision = -1;
    private bool positioned;
    private StyleScope? style;
    public Func<IReadOnlyList<WorkspaceWindow>> MinimizedWindows { get; set; } = () => [];

    public FloatingLauncherWindow(Workspace state, ITextureProvider textures, Action open, Action settings, Func<bool> isMainOpen)
        : base("AF###Aetherfolio.Launcher", ImGuiWindowFlags.NoDecoration
            | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse
            | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBackground, true)
    {
        this.state = state;
        this.open = open;
        this.settings = settings;
        this.isMainOpen = isMainOpen;
        ExceptionBoundary.Run("ui.launcher.icon", () => icon = textures.GetFromManifestResource(
            typeof(FloatingLauncherWindow).Assembly, "Aetherfolio.Resources.tray-icon.png"), Report);
        IsOpen = true;
        ShowCloseButton = false;
        RespectCloseHotkey = false;
        DisableWindowSounds = true;
        DisableFadeInFadeOut = true;
        AllowPinning = AllowClickthrough = AllowBackgroundBlur = false;
    }
    public override bool DrawConditions()
    {
        if (state.ShowFloatingLauncher.Value || MinimizedWindows().Count > 0)
            return true;
        bar.Reset();
        return false;
    }
    private void Report(string operation, Exception error) => state.Trace.Fault(operation, error);
    public override void PreDraw() => drawing.Run("ui.launcher.preDraw", () =>
    {
        var reset = positionRevision != state.FloatingLauncherPositionRevision;
        if (!positioned || reset)
        {
            var viewport = ImGui.GetMainViewport();
            Position = viewport.WorkPos - viewport.Pos + new Vector2(32, 160);
            PositionCondition = positioned ? ImGuiCond.Always : ImGuiCond.FirstUseEver;
            positioned = true;
            positionRevision = state.FloatingLauncherPositionRevision;
            preferredOffset = null;
        }
        else
            Position = null;
        ForceMainWindow = true;
        Size = FloatingLauncherBar.Measure(MinimizedWindows().Count, ImGui.GetMainViewport().WorkSize) / ImGuiHelpers.GlobalScale;
        SizeCondition = ImGuiCond.Always;
        style = StyleScope.Create(scope => scope.Var(ImGuiStyleVar.WindowPadding, Vector2.Zero)
            .Var(ImGuiStyleVar.WindowMinSize, Vector2.One));
    }, Report, () => IsOpen = false);
    public override void PostDraw()
    {
        var current = style;
        style = null;
        ExceptionBoundary.Run("ui.launcher.postDraw", () => current?.Dispose(), Report);
    }
    public override void Draw() => drawing.Run("ui.launcher.draw", DrawCore, Report, () => IsOpen = false);
    private void DrawCore()
    {
        var viewport = ImGui.GetMainViewport();
        var windowSize = ImGui.GetWindowSize();
        preferredOffset ??= ImGui.GetWindowPos() - viewport.Pos;
        // 临时缩小Viewport或托盘增宽只修正显示；本会话恢复尺寸后回到原偏好位置。
        ImGui.SetWindowPos(ViewportBounds.Clamp(viewport.Pos + preferredOffset.Value, windowSize, viewport.WorkPos, viewport.WorkSize));
        var minimized = MinimizedWindows();
        var action = bar.Draw(windowSize, minimized.Count, icon?.GetWrapOrDefault()?.Handle, isMainOpen(),
            ImGui.IsPopupOpen("launcher.menu"), state.Text.T("launcher.hint"),
            state.Text.T("launcher.menu", new
            {
                count = minimized.Count
            }), out var drag);
        if (drag != Vector2.Zero)
        {
            var moved = ViewportBounds.Clamp(ImGui.GetWindowPos() + drag, windowSize, viewport.WorkPos, viewport.WorkSize);
            preferredOffset = moved - viewport.Pos;
            ImGui.SetWindowPos(moved);
        }
        if (action == FloatingLauncherAction.OpenWorkspace)
            open();
        else if (action == FloatingLauncherAction.OpenMenu)
            ImGui.OpenPopup("launcher.menu");

        var padding = Theme.Space(8);
        var popupSize = Vector2.Min(new(Theme.Space(300), Theme.Space(360)), viewport.WorkSize);
        var estimatedHeight = Math.Min(popupSize.Y, (minimized.Count + 4) * ImGui.GetFrameHeightWithSpacing() + padding * 2);
        ImGui.SetNextWindowPos(ViewportBounds.Popup(ImGui.GetWindowPos(), windowSize, new(popupSize.X, estimatedHeight),
            viewport.WorkPos, viewport.WorkSize), ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(Vector2.Min(new(Theme.Space(220), 1), popupSize), popupSize);
        using var popupStyle = StyleScope.Create(scope => scope.Var(ImGuiStyleVar.WindowPadding, new Vector2(padding))
            .Var(ImGuiStyleVar.ItemSpacing, new Vector2(Theme.Space(6), Theme.Space(3)))
            .Var(ImGuiStyleVar.PopupRounding, Theme.Space(6)).Color(ImGuiCol.PopupBg, Theme.Inset)
            .Color(ImGuiCol.Text, Theme.Text).Color(ImGuiCol.TextDisabled, Theme.Muted)
            .Color(ImGuiCol.Header, Theme.AccentSurface).Color(ImGuiCol.HeaderHovered, Theme.Hover)
            .Color(ImGuiCol.HeaderActive, Theme.AccentSurface).Color(ImGuiCol.Separator, Theme.Border));
        if (ImGui.BeginPopup("launcher.menu"))
        {
            try
            {
                if (!minimized.Any(window => window is MainWindow) && ImGui.MenuItem(state.Text.T("launcher.open")))
                    open();
                DrawRecoveryEntries(minimized);
                ImGui.Separator();
                if (ImGui.MenuItem(state.Text.T("launcher.settings")))
                    settings();
                if (ImGui.MenuItem(state.Text.T("launcher.reset")))
                    state.ResetFloatingLauncherPosition();
                if (ImGui.MenuItem(state.Text.T(state.ShowFloatingLauncher.Value ? "launcher.hide" : "launcher.show")))
                    state.ShowFloatingLauncher.Set(!state.ShowFloatingLauncher.Value);
                ImGui.SetWindowPos(ViewportBounds.Clamp(ImGui.GetWindowPos(), ImGui.GetWindowSize(), viewport.WorkPos, viewport.WorkSize));
            }
            finally { ImGui.EndPopup(); }
        }
    }
    private void DrawRecoveryEntries(IReadOnlyList<WorkspaceWindow> entries)
    {
        foreach (var window in entries)
        {
            var title = window.RecoveryTitle;
            var width = Math.Max(1, Math.Min(Theme.Space(284), ImGui.GetContentRegionAvail().X));
            var clicked = FloatingLauncherBar.RecoveryEntry(window.WindowName.Split("###").Last(), title,
                window.RecoveryIcon.ToIconString(), UiBuilder.IconFont, width);
            var hovered = ImGui.IsItemHovered();
            if (clicked)
            {
                window.Restore();
                ImGui.CloseCurrentPopup();
            }
            if (hovered)
                Theme.Tooltip(title + " · " + state.Text.T("window.restore"));
        }
    }
    public void Dispose()
    {
        bar.Reset();
        icon = null;
    }
}
