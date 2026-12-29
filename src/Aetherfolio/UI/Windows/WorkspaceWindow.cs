using System.Numerics;

using Aetherfolio.Core;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;

namespace Aetherfolio.UI;

/// <summary>Minimizing skips DrawConditions while IsOpen remains true; Dalamud therefore does not call OnClose.</summary>
public abstract class WorkspaceWindow : Window
{
    private readonly ITextLocalizer text;
    private readonly string titleKey;
    private readonly string stableId;
    private string titleLocale;
    private bool restoreBounds;
    private bool boundedConstraints;
    private WindowSizeConstraints? previousConstraints;
    public bool IsMinimized
    {
        get; private set;
    }
    public virtual string RecoveryTitle => text.T(titleKey);
    public virtual FontAwesomeIcon RecoveryIcon => FontAwesomeIcon.WindowRestore;

    protected WorkspaceWindow(ITextLocalizer text, string titleKey, string stableId)
        : base(text.T(titleKey) + "###" + stableId, ImGuiWindowFlags.NoCollapse, true)
    {
        this.text = text;
        this.titleKey = titleKey;
        this.stableId = stableId;
        titleLocale = text.Locale;
        TitleBarButtons.Add(new()
        {
            Icon = FontAwesomeIcon.WindowMinimize,
            ShowTooltip = () => ImGui.SetTooltip(text.T("window.minimize")),
            Click = button =>
            {
                if (button == ImGuiMouseButton.Left)
                    Minimize();
            }
        });
    }

    protected void SetWindowTitle(string title) => WindowName = title + "###" + stableId;

    public void Minimize()
    {
        if (IsOpen)
            IsMinimized = true;
    }

    public void Restore()
    {
        IsMinimized = false;
        restoreBounds = true;
        IsOpen = true;
        BringToFront();
    }

    public override unsafe bool DrawConditions()
    {
        // Dalamud 在此之后才调用 ImGui.Begin。只换可见标题，保留窗口 ID、位置和草稿。
        if (titleLocale != text.Locale)
        {
            SetWindowTitle(text.T(titleKey));
            titleLocale = text.Locale;
        }
        Flags |= ImGuiWindowFlags.NoCollapse;
        Collapsed = false;
        CollapsedCondition = ImGuiCond.Always;
        ForceMainWindow = true;
        if (!IsOpen)
            IsMinimized = false;
        if (!IsMinimized && restoreBounds && !boundedConstraints && ImGui.GetCurrentContext().Handle != null)
        {
            previousConstraints = SizeConstraints;
            var available = ImGui.GetMainViewport().WorkSize / ImGui.GetIO().FontGlobalScale;
            var requested = previousConstraints ?? new WindowSizeConstraints { MaximumSize = new(float.MaxValue) };
            SizeConstraints = new WindowSizeConstraints
            {
                MinimumSize = Vector2.Min(requested.MinimumSize, available),
                MaximumSize = Vector2.Min(requested.MaximumSize, available)
            };
            boundedConstraints = true;
        }
        return !IsMinimized;
    }

    /// <summary>Called inside Draw, where actual geometry is valid. Host membership alone does not ensure visibility.</summary>
    protected void RepairRestoredBounds()
    {
        if (!restoreBounds)
            return;
        restoreBounds = false;
        if (boundedConstraints)
        {
            SizeConstraints = previousConstraints;
            boundedConstraints = false;
        }
        var viewport = ImGui.GetMainViewport();
        var size = Vector2.Min(ImGui.GetWindowSize(), viewport.WorkSize);
        ImGui.SetWindowSize(size);
        ImGui.SetWindowPos(ViewportBounds.Clamp(ImGui.GetWindowPos(), size, viewport.WorkPos, viewport.WorkSize));
    }
}
