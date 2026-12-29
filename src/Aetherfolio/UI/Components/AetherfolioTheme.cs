using System.Numerics;

using Dalamud.Bindings.ImGui;

namespace Aetherfolio.UI;

/// <summary>Local theme only. No global style writes or host font replacements.</summary>
internal static partial class AetherfolioTheme
{
    [ThreadStatic] private static TooltipAreaScope? tooltipArea;

    /// <summary>只在本次根窗口绘制内生效，退出或异常均还原，独立检索窗口使用自己的边界。</summary>
    public static IDisposable TooltipArea() => new TooltipAreaScope(new(ImGui.GetWindowPos(), ImGui.GetWindowSize()));

    private sealed class TooltipAreaScope : IDisposable
    {
        private readonly TooltipAreaScope? previous = tooltipArea;
        private readonly TooltipBounds bounds;
        private (string Value, StoragePositionGrid? Grid, TooltipHighlight? Highlight, TooltipHeading? Heading)? request;
        private bool disposed;
        public TooltipAreaScope(TooltipBounds bounds)
        {
            this.bounds = bounds;
            tooltipArea = this;
        }
        public void Set(string value, StoragePositionGrid? grid, TooltipHighlight? highlight, TooltipHeading? heading)
            => request = (value, grid, highlight, heading);
        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            tooltipArea = previous;
            // 每个根窗口结束时只绘制一个最终提示，后提交的具体控件覆盖一般提示。
            // 避免同帧BeginTooltip重复进入时内容拼接、尺寸被后一个提示覆盖并出现滚动条。
            if (request is { } content)
                DrawTooltip(content.Value, content.Grid, bounds, content.Highlight, content.Heading);
        }
    }
    public static readonly Vector4 Background = Color(0x18232E);
    public static readonly Vector4 Surface = Color(0x243442);
    public static readonly Vector4 Inset = Color(0x1E2C38);
    public static readonly Vector4 Hover = Color(0x334858);
    public static readonly Vector4 Border = Color(0x516676);
    public static readonly Vector4 Text = Color(0xF1F5F9);
    public static readonly Vector4 Muted = Color(0xC2CEDA);
    public static readonly Vector4 Accent = Color(0x8CD9E8);
    public static readonly Vector4 AccentSurface = Color(0x244852);
    public static readonly Vector4 Primary = Color(0x315A6C);
    public static readonly Vector4 PrimaryHover = Color(0x3E6F82);
    public static readonly Vector4 Success = Color(0x9BDBB5);
    public static readonly Vector4 Warning = Color(0xF0CE8B);
    public static readonly Vector4 Error = Color(0xF4ACBA);
    public static readonly Vector4 Tank = Color(0x88B8FF);
    public static readonly Vector4 Healer = Color(0x8ED6A0);
    public static readonly Vector4 Damage = Color(0xF3A0A6);
    public static Vector4 JobRoleColor(JobFilterRole role) => role switch
    {
        JobFilterRole.Tank => Tank,
        JobFilterRole.Healer => Healer,
        JobFilterRole.Damage => Damage,
        JobFilterRole.Crafting => Warning,
        _ => Accent
    };

    public static float Scale => ImGui.GetFontSize() / 17f;
    public static float Space(float value) => value * Scale;

    public static void HelpMarker(string text)
    {
        ImGui.TextDisabled("(?)");
        if (ImGui.IsItemHovered())
            Tooltip(text);
    }

    // WindowHost pushes its title colors after PreDraw and removes them before PostDraw.
    // Keep style variables inside Draw: the host also owns an Alpha stack across these hooks.
    public static StyleScope Window() => StyleScope.Create(scope => scope
        .Color(ImGuiCol.WindowBg, Background)
        .Color(ImGuiCol.TitleBg, Inset)
        .Color(ImGuiCol.TitleBgActive, Surface)
        .Color(ImGuiCol.TitleBgCollapsed, Inset)
        .Color(ImGuiCol.Border, Border));

    public static StyleScope Content() => StyleScope.Create(scope => scope
        .Color(ImGuiCol.Text, Text).Color(ImGuiCol.TextDisabled, Muted)
        .Color(ImGuiCol.ChildBg, Background).Color(ImGuiCol.PopupBg, Surface)
        .Color(ImGuiCol.Border, Border).Color(ImGuiCol.Separator, Border)
        .Color(ImGuiCol.FrameBg, Inset).Color(ImGuiCol.FrameBgHovered, Hover)
        .Color(ImGuiCol.FrameBgActive, AccentSurface)
        .Color(ImGuiCol.Button, Primary).Color(ImGuiCol.ButtonHovered, PrimaryHover)
        .Color(ImGuiCol.ButtonActive, PrimaryHover)
        .Color(ImGuiCol.Header, AccentSurface).Color(ImGuiCol.HeaderHovered, Hover)
        .Color(ImGuiCol.HeaderActive, AccentSurface)
        .Color(ImGuiCol.CheckMark, Accent).Color(ImGuiCol.SliderGrab, Accent)
        .Color(ImGuiCol.SliderGrabActive, Text)
        .Color(ImGuiCol.TableHeaderBg, Inset)
        .Color(ImGuiCol.TableBorderLight, Border).Color(ImGuiCol.TableBorderStrong, Border)
        .Color(ImGuiCol.TableRowBg, Vector4.Zero)
        .Color(ImGuiCol.TableRowBgAlt, Surface)
        .Color(ImGuiCol.ScrollbarBg, Background)
        .Color(ImGuiCol.ScrollbarGrab, Color(0x515A68))
        .Color(ImGuiCol.ScrollbarGrabHovered, Color(0x687588))
        .Color(ImGuiCol.ScrollbarGrabActive, Primary)
        .Color(ImGuiCol.TextSelectedBg, Color(0x465574))
        .Color(ImGuiCol.NavHighlight, Accent)
        .Var(ImGuiStyleVar.FrameRounding, Space(3))
        .Var(ImGuiStyleVar.ChildRounding, Space(4))
        .Var(ImGuiStyleVar.PopupRounding, Space(4))
        .Var(ImGuiStyleVar.GrabRounding, Space(3))
        .Var(ImGuiStyleVar.ScrollbarRounding, Space(4))
        .Var(ImGuiStyleVar.FrameBorderSize, 1)
        .Var(ImGuiStyleVar.ChildBorderSize, 1)
        .Var(ImGuiStyleVar.FramePadding, new Vector2(Space(8), Space(4)))
        .Var(ImGuiStyleVar.ItemSpacing, new Vector2(Space(8), Space(5)))
        .Var(ImGuiStyleVar.ItemInnerSpacing, new Vector2(Space(6), Space(4)))
        .Var(ImGuiStyleVar.CellPadding, new Vector2(Space(7), Space(3)))
        .Var(ImGuiStyleVar.WindowPadding, new Vector2(Space(10), Space(10))));

    public static StyleScope Button(bool primary, bool selected = false) => StyleScope.Create(scope => scope
        .Color(ImGuiCol.Button, primary ? PrimaryHover : selected ? AccentSurface : Primary)
        .Color(ImGuiCol.ButtonHovered, primary ? Color(0x568EA3) : PrimaryHover)
        .Color(ImGuiCol.ButtonActive, PrimaryHover)
        .Color(ImGuiCol.Text, selected ? Accent : Text));

    public static void Wrapped(string value, bool muted = false, Vector4? color = null)
    {
        ImGui.PushStyleColor(ImGuiCol.Text, color ?? (muted ? Muted : Text));
        try
        {
            ImGui.PushTextWrapPos(0);
            try
            {
                ImGui.TextUnformatted(value);
            }
            finally
            {
                ImGui.PopTextWrapPos();
            }
        }
        finally
        {
            ImGui.PopStyleColor();
        }
    }

    public static void Pill(string value, Vector4 foreground)
    {
        var padding = new Vector2(Space(9), Space(4));
        var size = ImGui.CalcTextSize(value) + padding * 2;
        var start = ImGui.GetCursorScreenPos();
        var background = new Vector4(foreground.X, foreground.Y, foreground.Z, 0.13f);
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(start, start + size, ImGui.GetColorU32(background), size.Y / 2);
        draw.AddText(start + padding, ImGui.GetColorU32(foreground), value);
        ImGui.Dummy(size);
    }

    /// <summary>异步状态始终占一行；图标、文字和悬停说明不改变后续控件位置。</summary>
    public static void StatusLine(string value, string tooltip, Vector4 foreground, bool spinning = false,
        float width = 0, bool showIndicator = true)
    {
        var size = new Vector2(Math.Max(1, width > 0 ? width : ImGui.GetContentRegionAvail().X), ImGui.GetFrameHeight());
        var start = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        var hovered = ImGui.IsItemHovered();
        var draw = ImGui.GetWindowDrawList();
        var color = ImGui.GetColorU32(foreground);
        draw.PushClipRect(start, start + size, true);
        try
        {
            if (showIndicator)
            {
                var center = start + new Vector2(size.Y / 2);
                if (spinning)
                {
                    // 仅真实等待时绘制轻量转圈；延后刷新用静态标记，避免暗示正在读取游戏。
                    var phase = (float)(ImGui.GetTime() % 1) * MathF.Tau;
                    for (var i = 0; i < 8; i++)
                    {
                        var angle = phase + i * MathF.Tau / 8;
                        var dot = center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * Space(5);
                        draw.AddCircleFilled(dot, Space(1.4f), ImGui.GetColorU32(foreground with
                        {
                            W = 0.25f + i * 0.75f / 7
                        }));
                    }
                }
                else
                    draw.AddCircleFilled(center, Space(2.5f), color);
            }
            var textStart = start + new Vector2(showIndicator ? size.Y : 0, ImGui.GetStyle().FramePadding.Y);
            var hintWidth = ImGui.CalcTextSize("(?)").X;
            var hintStart = start + new Vector2(Math.Max(0, size.X - hintWidth), ImGui.GetStyle().FramePadding.Y);
            if (hintStart.X - Space(6) > textStart.X)
            {
                draw.PushClipRect(textStart, new(hintStart.X - Space(6), start.Y + size.Y), true);
                try
                {
                    draw.AddText(textStart, color, value);
                }
                finally
                {
                    draw.PopClipRect();
                }
            }
            draw.AddText(hintStart, ImGui.GetColorU32(Muted), "(?)");
        }
        finally
        {
            draw.PopClipRect();
        }
        if (hovered)
            Tooltip(tooltip);
    }

    /// <summary>记录实际命中的控件，供随后绘制文字的整行/图标控件使用；只在同帧同ID作用域有效。</summary>
    public static TooltipTarget CaptureTooltipTarget(bool allowFocused = false) => new(
        ImGui.GetFrameCount(), ImGui.GetID("###Aetherfolio.Tooltip.Source"),
        ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled | ImGuiHoveredFlags.NoNavOverride),
        allowFocused && ImGui.IsItemFocused());

    public readonly record struct TooltipTarget(int Frame, uint SourceScope, bool Hovered, bool Focused)
    {
        public bool IsActive => (Hovered || Focused) && Frame == ImGui.GetFrameCount()
            && SourceScope == ImGui.GetID("###Aetherfolio.Tooltip.Source")
            && (Hovered ? ImGui.IsWindowHovered() : ImGui.IsWindowFocused());
    }

    public sealed record TooltipRow(string Label, string Value, bool Emphasized = false);
    public sealed record TooltipHeading(string Title, string Subtitle, ImTextureID Icon = default,
        IReadOnlyList<TooltipRow>? Rows = null, Vector4? TitleColor = null);

    public static void Tooltip(string value, StoragePositionGrid? grid = null, TooltipHighlight? highlight = null,
        bool allowFocused = false, TooltipTarget? target = null, TooltipHeading? heading = null)
    {
        // 默认必须命中当前控件；不能让忘记悬停判断的调用每帧占据整个根窗口提示。
        // 禁用控件仍可解释原因；键盘焦点提示只由明确需要它的调用方开启。
        if (!(target ?? CaptureTooltipTarget(allowFocused)).IsActive)
            return;
        if (tooltipArea is { } area)
        {
            area.Set(value, grid, highlight, heading);
            return;
        }
        var viewport = ImGui.GetWindowViewport();
        DrawTooltip(value, grid, new(viewport.Pos, viewport.Size), highlight, heading);
    }

    private static void DrawTooltip(string value, StoragePositionGrid? grid, TooltipBounds root, TooltipHighlight? highlight,
        TooltipHeading? heading = null)
    {
        var viewport = ImGui.GetWindowViewport();
        var screen = new TooltipBounds(viewport.Pos, viewport.Size);
        var bounds = TooltipLayout.Intersect(root, screen, Space(6));
        var padding = Vector2.Min(ImGui.GetStyle().WindowPadding, Vector2.Max(Vector2.Zero, (bounds.Size - Vector2.One) / 4));
        var maximumText = Vector2.Max(Vector2.One, bounds.Size - padding * 2 - new Vector2(2));
        // 根窗口几乎完全移出屏幕时不绘制容纳不了一行文字的提示。
        if (maximumText.Y < ImGui.GetTextLineHeight() || maximumText.X < ImGui.CalcTextSize("…").X)
            return;
        var cell = Math.Max(Space(18), ImGui.GetTextLineHeight());
        var gap = Space(3);
        var gridSize = grid is null ? Vector2.Zero : new Vector2((grid.Columns + 1) * (cell + gap) - gap, (grid.Rows + 1) * (cell + gap) - gap);
        var diagramHeight = grid is null ? 0 : gridSize.Y + ImGui.GetStyle().ItemSpacing.Y;
        // 极窄/出屏根窗容纳不了完整模型时保留文字行列，不裁掉一部分格子误导位置。
        if (gridSize.X > maximumText.X || diagramHeight + ImGui.GetTextLineHeight() > maximumText.Y)
        {
            grid = null;
            gridSize = Vector2.Zero;
            diagramHeight = 0;
        }
        var width = Math.Max(1, Math.Min(Space(420), maximumText.X));
        var headingSize = Vector2.Zero;
        if (heading is not null)
        {
            var iconWidth = heading.Icon == default ? 0 : Space(48) + ImGui.GetStyle().ItemSpacing.X;
            var textWidth = Math.Max(1, width - iconWidth);
            headingSize = new(width, Math.Max(iconWidth == 0 ? 0 : Space(48),
                ImGui.CalcTextSize(heading.Title, false, textWidth).Y
                + ImGui.GetStyle().ItemSpacing.Y + ImGui.CalcTextSize(heading.Subtitle, false, textWidth).Y));
            if (headingSize.Y + ImGui.GetTextLineHeightWithSpacing() > maximumText.Y)
            {
                value = heading.Title + "\n" + heading.Subtitle + "\n" + value;
                heading = null;
                headingSize = Vector2.Zero;
            }
        }
        var headingHeight = heading is null ? 0 : headingSize.Y + ImGui.GetStyle().ItemSpacing.Y;
        var rows = heading?.Rows ?? [];
        var rowHeight = ImGui.GetTextLineHeightWithSpacing();
        var rowCount = Math.Min(rows.Count, Math.Max(0, (int)((maximumText.Y - headingHeight - ImGui.GetTextLineHeight()) / rowHeight)));
        var rowsHeight = rowCount * rowHeight;
        var maximumTextHeight = Math.Max(ImGui.GetTextLineHeight(), maximumText.Y - diagramHeight - headingHeight - rowsHeight);
        var measured = ImGui.CalcTextSize(value, false, width);
        if (measured.Y > maximumTextHeight)
        {
            width = maximumText.X;
            measured = ImGui.CalcTextSize(value, false, width);
        }
        if (measured.Y > maximumTextHeight)
        {
            // 极小窗口只呈现可容纳的预览，按字素截断，避免切断HQ符号/代理对。
            // 数量等核心信息在调用处置前；完整位置和长说明由详情承担。
            var elements = System.Globalization.StringInfo.ParseCombiningCharacters(value);
            var low = 0;
            var high = elements.Length;
            while (low < high)
            {
                var middle = (low + high + 1) / 2;
                var end = middle == elements.Length ? value.Length : elements[middle];
                if (ImGui.CalcTextSize(value[..end] + "…", false, width).Y <= maximumTextHeight)
                    low = middle;
                else
                    high = middle - 1;
            }
            value = value[..(low == elements.Length ? value.Length : elements[low])] + "…";
            measured = ImGui.CalcTextSize(value, false, width);
        }
        var contentSize = new Vector2(Math.Max(Math.Max(measured.X, gridSize.X), headingSize.X), measured.Y + diagramHeight + headingHeight + rowsHeight);
        var placement = TooltipLayout.Place(bounds, ImGui.GetMousePos(), contentSize + padding * 2 + new Vector2(2), Space(12));
        ImGui.SetNextWindowPos(placement.Position, ImGuiCond.Always);
        ImGui.SetNextWindowSize(placement.Size, ImGuiCond.Always);
        using var style = StyleScope.Create(scope => scope.Var(ImGuiStyleVar.WindowPadding, padding)
            .Var(ImGuiStyleVar.WindowMinSize, Vector2.One));
        var visible = ImGui.Begin("###Aetherfolio.Hover", ImGuiWindowFlags.Tooltip | ImGuiWindowFlags.NoDecoration
            | ImGuiWindowFlags.NoInputs | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing
            | ImGuiWindowFlags.NoDocking | ImGuiWindowFlags.NoScrollWithMouse);
        try
        {
            if (!visible)
                return;
            if (heading is not null)
            {
                var origin = ImGui.GetCursorScreenPos();
                var iconWidth = heading.Icon == default ? 0 : Space(48) + ImGui.GetStyle().ItemSpacing.X;
                if (iconWidth > 0)
                    ImGui.GetWindowDrawList().AddImage(heading.Icon, origin, origin + new Vector2(Space(48)));
                ImGui.SetCursorScreenPos(origin + new Vector2(iconWidth, 0));
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width - iconWidth);
                ImGui.TextColored(heading.TitleColor ?? Accent, heading.Title);
                ImGui.SetCursorScreenPos(new(origin.X + iconWidth, ImGui.GetCursorScreenPos().Y));
                ImGui.TextColored(Muted, heading.Subtitle);
                ImGui.PopTextWrapPos();
                ImGui.SetCursorScreenPos(origin + new Vector2(0, headingHeight));
            }
            for (var i = 0; i < rowCount; i++)
            {
                var row = rows[i];
                var origin = ImGui.GetCursorScreenPos();
                var valueWidth = ImGui.CalcTextSize(row.Value, false).X;
                var valueX = origin.X + Math.Max(0, width - valueWidth);
                var draw = ImGui.GetWindowDrawList();
                draw.PushClipRect(origin, origin + new Vector2(Math.Max(0, width - valueWidth - Space(8)), rowHeight), true);
                draw.AddText(origin, ImGui.ColorConvertFloat4ToU32(row.Emphasized ? Accent : Muted), row.Label);
                draw.PopClipRect();
                draw.PushClipRect(origin, origin + new Vector2(width, rowHeight), true);
                draw.AddText(new(valueX, origin.Y), ImGui.ColorConvertFloat4ToU32(row.Emphasized ? Accent : Text), row.Value);
                draw.PopClipRect();
                ImGui.Dummy(new(width, Math.Max(1, rowHeight - ImGui.GetStyle().ItemSpacing.Y)));
            }
            ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
            try
            {
                if (highlight is null)
                    ImGui.TextUnformatted(value);
                else
                {
                    // 分行上色，行间距为0，保持与整串CalcTextSize相同的换行/高度预算。
                    using var lineStyle = new StyleScope().Var(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 0));
                    var start = 0;
                    foreach (var line in value.Split('\n'))
                    {
                        if (line.Length == 0)
                            ImGui.Dummy(new(0, ImGui.GetTextLineHeight()));
                        else
                        {
                            using var color = new StyleScope().Color(ImGuiCol.Text,
                                start >= highlight.Value.Start && start < highlight.Value.Start + highlight.Value.Length ? Accent : Text);
                            ImGui.TextUnformatted(line);
                        }
                        start += line.Length + 1;
                    }
                }
            }
            finally
            {
                ImGui.PopTextWrapPos();
            }
            if (grid is not null)
                DrawPositionGrid(grid, gridSize, cell, gap);
        }
        finally
        {
            ImGui.End();
        }
    }

    private static void DrawPositionGrid(StoragePositionGrid grid, Vector2 size, float cell, float gap)
    {
        var start = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        var draw = ImGui.GetWindowDrawList();
        var pitch = cell + gap;
        draw.PushClipRect(start, start + size, true);
        try
        {
            for (var column = 0; column < grid.Columns; column++)
            {
                var label = (column + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var origin = start + new Vector2((column + 1) * pitch, 0);
                draw.AddText(origin + (new Vector2(cell) - ImGui.CalcTextSize(label)) / 2, ImGui.GetColorU32(column == grid.Column ? Accent : Muted), label);
            }
            for (var row = 0; row < grid.Rows; row++)
            {
                var label = (row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                var origin = start + new Vector2(0, (row + 1) * pitch);
                draw.AddText(origin + (new Vector2(cell) - ImGui.CalcTextSize(label)) / 2, ImGui.GetColorU32(row == grid.Row ? Accent : Muted), label);
                for (var column = 0; column < grid.Columns; column++)
                {
                    if (row * grid.Columns + column >= grid.CellCount)
                        break;
                    var selected = row == grid.Row && column == grid.Column;
                    var min = start + new Vector2((column + 1) * pitch, (row + 1) * pitch);
                    var max = min + new Vector2(cell);
                    draw.AddRectFilled(min, max, ImGui.GetColorU32(selected ? AccentSurface : Inset));
                    draw.AddRect(min, max, ImGui.GetColorU32(selected ? Accent : Border));
                    if (selected)
                        draw.AddCircleFilled((min + max) / 2, Space(3), ImGui.GetColorU32(Accent));
                }
            }
        }
        finally
        {
            draw.PopClipRect();
        }
    }

    private static Vector4 Color(uint rgb) => new(((rgb >> 16) & 255) / 255f,
        ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);
}

internal sealed class StyleScope : IDisposable
{
    private int colors;
    private int variables;
    public static StyleScope Create(Action<StyleScope> configure)
    {
        var scope = new StyleScope();
        try
        {
            configure(scope);
            return scope;
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }
    public StyleScope Color(ImGuiCol key, Vector4 value)
    {
        ImGui.PushStyleColor(key, value);
        colors++;
        return this;
    }
    public StyleScope Var(ImGuiStyleVar key, float value)
    {
        ImGui.PushStyleVar(key, value);
        variables++;
        return this;
    }
    public StyleScope Var(ImGuiStyleVar key, Vector2 value)
    {
        ImGui.PushStyleVar(key, value);
        variables++;
        return this;
    }
    public void Dispose()
    {
        var variableCount = variables;
        var colorCount = colors;
        variables = 0;
        colors = 0;
        try
        {
            if (variableCount > 0)
                ImGui.PopStyleVar(variableCount);
        }
        finally
        {
            if (colorCount > 0)
                ImGui.PopStyleColor(colorCount);
        }
    }
}
