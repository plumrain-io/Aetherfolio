using System.Numerics;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Plugin.Services;

using Theme = Aetherfolio.UI.AetherfolioTheme;

namespace Aetherfolio.UI;

/// <summary>通用多选职业按钮；支持生产/采集及战斗职业，选择状态由页面持有。</summary>
internal sealed class JobFilterSelector(ITextureProvider textures, DiagnosticTrace trace)
{
    private readonly HashSet<uint> failedIcons = [];
    private IReadOnlyList<ItemWearableJob>? observedReadOnlyJobs;
    private IReadOnlyList<IGrouping<JobFilterRole?, ItemWearableJob>> readOnlyGroups = [];

    public void ResetReadOnly()
    {
        observedReadOnlyJobs = null;
        readOnlyGroups = [];
    }

    /// <summary>静态职业事实只读展示，不提供全选/清空，不改变任何页面的筛选状态。</summary>
    public void DrawReadOnly(string id, IReadOnlyList<ItemWearableJob> jobs, ITextLocalizer text)
    {
        if (!ReferenceEquals(observedReadOnlyJobs, jobs))
        {
            observedReadOnlyJobs = jobs;
            readOnlyGroups = jobs.GroupBy(x => JobFilterSelection.RoleOf(x.ClassJobId))
                .OrderBy(x => x.Key is { } role ? (int)role : int.MaxValue).ToArray();
        }
        if (jobs.Count == 0 || !ImGui.BeginTable(id, 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoSavedSettings))
            return;
        try
        {
            var roleWidth = readOnlyGroups.Max(x => ImGui.CalcTextSize(text.T(x.Key is { } role ? RoleKey(role) : "jobs.role.other")).X);
            ImGui.TableSetupColumn("###role", ImGuiTableColumnFlags.WidthFixed, Math.Max(Theme.Space(44), roleWidth));
            ImGui.TableSetupColumn("###jobs", ImGuiTableColumnFlags.WidthStretch);
            var size = new Vector2(Theme.Space(30));
            var gap = Theme.Space(3);
            using var spacing = new StyleScope().Var(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap));
            foreach (var group in readOnlyGroups)
            {
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                var color = group.Key is { } role ? Theme.JobRoleColor(role) : Theme.Text;
                ImGui.TextColored(color, text.T(group.Key is { } known ? RoleKey(known) : "jobs.role.other"));
                ImGui.TableNextColumn();
                var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
                var first = true;
                foreach (var job in group)
                {
                    if (!first && ImGui.GetItemRectMax().X + gap + size.X <= right)
                        ImGui.SameLine();
                    first = false;
                    var position = ImGui.GetCursorScreenPos();
                    // Dummy保留悬停范围；不画按钮底色或选择角标，避免被误认为筛选器。
                    ImGui.Dummy(size);
                    var hovered = ImGui.IsItemHovered();
                    if (!DrawIcon(job.ClassJobId, position + new Vector2(Theme.Space(2)), position + size - new Vector2(Theme.Space(2)), Vector4.One))
                    {
                        var fallback = IconFallback(text, job.ClassJobId, job.Name);
                        ImGui.GetWindowDrawList().AddText(position + (size - ImGui.CalcTextSize(fallback)) / 2,
                            ImGui.ColorConvertFloat4ToU32(Theme.Text), fallback);
                    }
                    if (hovered)
                        Theme.Tooltip(JobFilterSelection.JobLabel(text, job.ClassJobId, job.Name));
                }
            }
        }
        finally
        {
            ImGui.EndTable();
        }
    }

    private static string IconFallback(ITextLocalizer text, uint classJobId, string unknown)
    {
        // 未知职业的客户端全名只放在悬停提示，避免超出图标边界。
        if (text.Locale == "en-US")
            return JobFilterSelection.JobLabel(text, classJobId, "?", compact: true);
        var label = JobFilterSelection.JobLabel(text, classJobId, unknown);
        return label[..Math.Min(2, label.Length)];
    }

    public void DrawSummary(uint classJobId, int level, ITextLocalizer text, string hint)
    {
        var name = JobFilterSelection.JobLabel(text, classJobId, "");
        if (name.Length == 0)
            return;
        var size = new Vector2(ImGui.GetTextLineHeight());
        var position = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        var tooltipTarget = Theme.CaptureTooltipTarget();
        var hasIcon = DrawIcon(classJobId, position, position + size, new(1, 1, 1, 1));
        if (hasIcon)
        {
            ImGui.SameLine(0, Theme.Space(4));
            ImGui.TextUnformatted(level.ToString(text.Culture));
        }
        else
        {
            ImGui.SetCursorScreenPos(position);
            ImGui.TextUnformatted(name + " · " + level.ToString(text.Culture));
        }
        if (!tooltipTarget.IsActive)
            tooltipTarget = Theme.CaptureTooltipTarget();
        if (tooltipTarget.IsActive)
            Theme.Tooltip(name + "\n" + hint, target: tooltipTarget);
    }

    private bool DrawIcon(uint classJobId, Vector2 min, Vector2 max, Vector4 tint)
    {
        var icon = 62000u + classJobId;
        if (failedIcons.Contains(icon))
            return false;
        try
        {
            if (textures.TryGetFromGameIcon(new GameIconLookup(icon), out var shared) && shared.TryGetWrap(out var wrap, out _))
            {
                ImGui.GetWindowDrawList().AddImage(wrap.Handle, min, max, Vector2.Zero, Vector2.One, ImGui.ColorConvertFloat4ToU32(tint));
                return true;
            }
        }
        catch (Exception ex)
        {
            failedIcons.Add(icon);
            trace.Fault("ui.jobs.icon", ex);
        }
        return false;
    }
    public bool Draw(string id, JobFilterSelection options, ISet<uint> selected, ITextLocalizer text)
    {
        var changed = false;
        var size = new Vector2(Theme.Space(36));
        var gap = Theme.Space(4);
        var right = ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X;
        var start = ImGui.GetCursorScreenPos().X;
        ImGui.PushID(id);
        using var spacing = new StyleScope().Var(ImGuiStyleVar.ItemSpacing, new Vector2(gap, gap));
        try
        {
            var grouped = options.Groups.Count > 1 || options.Groups.Any(x => x.Sections.Count > 1);
            ImGui.BeginDisabled(options.Entries.Count == 0);
            try
            {
                using (var style = Theme.Button(false, options.IsAllSelected(selected)))
                    if (ImGui.Button(text.T("browse.all") + "###all", new(Math.Max(size.X,
                        ImGui.CalcTextSize(text.T("browse.all")).X + ImGui.GetStyle().FramePadding.X * 2), size.Y)))
                        changed |= options.SelectAll(selected);
            }
            finally
            {
                ImGui.EndDisabled();
            }
            if (grouped)
                DrawClear();
            foreach (var group in options.Groups)
            {
                var color = Theme.JobRoleColor(group.Role);
                if (grouped)
                    ImGui.TextColored(color, text.T(RoleKey(group.Role)));
                foreach (var section in group.Sections)
                {
                    if (group.Sections.Count > 1)
                        ImGui.TextUnformatted(text.T(BranchKey(section.Branch)));
                    var first = grouped;
                    foreach (var entry in section.Entries)
                    {
                        if (!first)
                            Next(size.X);
                        first = false;
                        DrawJob(entry, color);
                    }
                }
            }
            if (!grouped)
                DrawClear();
        }
        finally
        {
            ImGui.PopID();
        }
        return changed;

        void DrawJob(JobFilterEntry entry, Vector4 color)
        {
            var choice = entry.Choice;
            ImGui.PushID((int)choice.Value);
            try
            {
                var active = selected.Contains(choice.Value);
                var position = ImGui.GetCursorScreenPos();
                using (var style = StyleScope.Create(scope => scope
                    .Color(ImGuiCol.Button, active ? Vector4.Lerp(Theme.Inset, color, 0.25f) : Theme.Hover)
                    .Color(ImGuiCol.ButtonHovered, Vector4.Lerp(Theme.Inset, color, 0.4f))
                    .Color(ImGuiCol.ButtonActive, Vector4.Lerp(Theme.Inset, color, 0.55f))))
                    if (ImGui.Button("###job", size))
                    {
                        options.Toggle(choice.Value, selected);
                        active = !active;
                        changed = true;
                    }
                var hovered = ImGui.IsItemHovered();
                var focused = ImGui.IsItemFocused();
                var draw = ImGui.GetWindowDrawList();
                // 选择器和只读摘要共用ClassJob游戏图标及失败隔离。
                var hasIcon = DrawIcon(choice.ClassJobId, position + new Vector2(Theme.Space(4)),
                    position + size - new Vector2(Theme.Space(4)), new(1, 1, 1, active || hovered || focused ? 1 : 0.72f));
                if (!hasIcon)
                {
                    var fallback = IconFallback(text, choice.ClassJobId, "");
                    draw.AddText(position + (size - ImGui.CalcTextSize(fallback)) / 2, ImGui.ColorConvertFloat4ToU32(Theme.Text), fallback);
                }
                if (active)
                {
                    var packed = ImGui.ColorConvertFloat4ToU32(color);
                    draw.AddRect(position, position + size, packed, Theme.Space(3), ImDrawFlags.None, Theme.Space(2));
                    // 角标同时表示选中，不只依赖底色差异。
                    draw.AddRectFilled(position + size - new Vector2(Theme.Space(7)), position + size - new Vector2(Theme.Space(3)), packed);
                }
                if (hovered || focused)
                    Theme.Tooltip(JobFilterSelection.JobLabel(text, choice.ClassJobId, ""), allowFocused: true);
            }
            finally
            {
                ImGui.PopID();
            }
        }

        void DrawClear()
        {
            var clearText = text.T("jobs.clear");
            Next(ImGui.CalcTextSize(clearText).X + ImGui.GetStyle().FramePadding.X * 2);
            ImGui.BeginDisabled(!options.Entries.Any(x => selected.Contains(x.Choice.Value)));
            try
            {
                if (ImGui.Button(clearText + "###clear", new(0, size.Y)))
                    changed |= options.Clear(selected);
            }
            finally
            {
                ImGui.EndDisabled();
            }
        }

        void Next(float width)
        {
            if (ImGui.GetItemRectMax().X + gap + width <= right)
                ImGui.SameLine();
            else
                ImGui.SetCursorPosX(start - ImGui.GetWindowPos().X + ImGui.GetScrollX());
        }
    }

    private static string RoleKey(JobFilterRole role) => role switch
    {
        JobFilterRole.Tank => "jobs.role.tank",
        JobFilterRole.Healer => "jobs.role.healer",
        JobFilterRole.Damage => "jobs.role.damage",
        JobFilterRole.Crafting => "jobs.role.crafting",
        _ => "jobs.role.gathering"
    };
    private static string BranchKey(JobFilterBranch branch) => branch switch
    {
        JobFilterBranch.Melee => "jobs.branch.melee",
        JobFilterBranch.PhysicalRanged => "jobs.branch.physicalRanged",
        _ => "jobs.branch.magicalRanged"
    };
}
