namespace Aetherfolio.UI;

/// <summary>Measured workspace budget. Display constraints never overwrite a user's preferred width.</summary>
internal readonly record struct WorkspaceLayout(float BodyWidth, float DetailWidth, bool SideBySide)
{
    public static float NavigationWidth(float available, float preferred, float minimumBody, float scale, float minimumNavigation = 0)
    {
        var minimum = Math.Max(128 * scale, minimumNavigation);
        return Math.Clamp(preferred, minimum, Math.Max(minimum, Math.Min(420 * scale, available - minimumBody - 8 * scale)));
    }

    /// <summary>短窗不强行同时显示两个不可用的滚动区；保留附着Session及显式分离操作。</summary>
    public static float StackedBodyHeight(float available, float minimumBody, float minimumDetail, float spacing)
        => available >= minimumBody + minimumDetail + spacing
            ? Math.Clamp((available - spacing) * .52f, minimumBody, available - minimumDetail - spacing) : 0;

    public static WorkspaceLayout Calculate(float available, bool detailOpen, float preferredDetail,
        float minimumBody, float minimumDetail, float divider)
    {
        if (!detailOpen || available < minimumBody + minimumDetail + divider)
            return new(available, 0, false);
        var detail = Math.Clamp(preferredDetail, minimumDetail, available - minimumBody - divider);
        return new(available - detail - divider, detail, true);
    }
}
