using System.Runtime.InteropServices;

using Aetherfolio.Core;

using NativeAchievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;
using NativePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace Aetherfolio.Game;

/// <summary>受检复制客户端共享计数槽，不Hook或写入共享请求状态。</summary>
internal static class AchievementProgressReader
{
    private static readonly bool ListStateLayoutVerified = HasOffset(nameof(NativeAchievement.State), 0x08);
    private static readonly bool ProgressSlotLayoutVerified =
        HasOffset(nameof(NativeAchievement.ProgressRequestState), 0x230)
        && HasOffset(nameof(NativeAchievement.ProgressAchievementId), 0x234)
        && HasOffset(nameof(NativeAchievement.ProgressCurrent), 0x238)
        && HasOffset(nameof(NativeAchievement.ProgressMax), 0x23C);
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct CounterSlot(int State, uint Id, uint Current, uint Maximum);

    private static readonly bool PlayerLayoutVerified = typeof(NativePlayerState).GetField(nameof(NativePlayerState.IsLoaded)) is { FieldType: var type } field
        && type == typeof(bool) && field.GetCustomAttributes(typeof(FieldOffsetAttribute), false)
            .OfType<FieldOffsetAttribute>().SingleOrDefault()?.Value == 0;

    // 公开完成查询会先解引用PlayerState.IsLoaded；预检失败时保留Unknown，不能收成Incomplete。
    public static bool IsPlayerLoaded(nint playerState, GameMemoryCopy? copy = null)
        => playerState != 0 && PlayerLayoutVerified
            && CheckedGameMemory.Read(playerState, out byte first, copy) && first == 1
            && CheckedGameMemory.Read(playerState, out byte second, copy) && second == first;

    public static bool IsListLoaded(nint achievement, GameMemoryCopy? copy = null)
        => TryReadListState(achievement, out var state, copy) && state == AchievementProgressState.Loaded;

    // 与详细计数槽分别读取，Invalid才允许请求；Requested绝不能当成尚未发起。
    public static bool TryReadListState(nint achievement, out AchievementProgressState state, GameMemoryCopy? copy = null)
    {
        state = default;
        if (achievement == 0 || !ListStateLayoutVerified
            || !CheckedGameMemory.Read(checked(achievement + 0x08), out int first, copy) || first is < 0 or > 2
            || !CheckedGameMemory.Read(checked(achievement + 0x08), out int second, copy) || first != second)
            return false;
        state = (AchievementProgressState)first;
        return true;
    }

    public static bool TryRead(nint achievement, DateTimeOffset now, out uint id, out AchievementCounter? counter, GameMemoryCopy? copy = null)
    {
        id = 0;
        counter = null;
        if (!TryReadSample(achievement, out var sample, copy) || sample.State != AchievementProgressState.Loaded)
            return false;
        id = sample.Id;
        counter = new(sample.Current, sample.Maximum, now);
        return true;
    }

    public static bool TryReadSample(nint achievement, out AchievementProgressSample sample, GameMemoryCopy? copy = null)
    {
        if (TryReadSlot(achievement, out sample, copy)
            && (sample.State != AchievementProgressState.Loaded || sample.HasValidCounter))
            return true;
        sample = default;
        return false;
    }

    // 已结束的请求可能没有计数（如 0/0）。槽状态用于调度，数值必须另行校验才能发布。
    public static bool TryReadSlot(nint achievement, out AchievementProgressSample sample, GameMemoryCopy? copy = null)
    {
        sample = default;
        if (achievement == 0 || !ProgressSlotLayoutVerified)
            return false;
        var address = checked(achievement + 0x230);
        if (!CheckedGameMemory.Read(address, out CounterSlot first, copy) || first.State is < 0 or > 2
            || first.State == 2 && first.Id == 0
            || !CheckedGameMemory.Read(address, out CounterSlot second, copy) || first != second)
            return false;
        sample = new((AchievementProgressState)first.State, first.Id, first.Current, first.Maximum);
        return true;
    }

    private static bool HasOffset(string name, int offset) => typeof(NativeAchievement).GetField(name)?
        .GetCustomAttributes(typeof(FieldOffsetAttribute), false).OfType<FieldOffsetAttribute>().SingleOrDefault()?.Value == offset;
}
