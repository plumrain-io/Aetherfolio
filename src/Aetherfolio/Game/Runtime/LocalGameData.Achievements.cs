using System.Collections.Concurrent;

using Aetherfolio.Core;

using AchievementSheet = Lumina.Excel.Sheets.Achievement;
using NativeAchievement = FFXIVClientStructs.FFXIV.Client.Game.UI.Achievement;
using NativePlayerState = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState;

namespace Aetherfolio.Game;

public sealed partial class LocalGameData
{
    private AchievementProgressHook? achievementProgressHook;
    private readonly ConcurrentQueue<AchievementProgressSample> achievementProgressReplies = new();

    public unsafe bool TryStartAchievementProgressHook(Action<uint, uint, uint> receive)
    {
        if (!framework.IsInFrameworkUpdateThread || !IsNativeAchievementProgressCompatible || achievementProgressHook is not null
            || NativeAchievement.MemberFunctionPointers.ReceiveAchievementProgress == null)
            return achievementProgressHook is not null;
        var address = (nint)NativeAchievement.MemberFunctionPointers.ReceiveAchievementProgress;
        if (!NotebookAgentReader.Executable(address))
            return false;
        try
        {
            achievementProgressHook = new(interop, address, (id, current, maximum) => receive(id, current, maximum));
            return true;
        }
        catch
        {
            achievementProgressHook?.Dispose();
            achievementProgressHook = null;
            return false;
        }
    }

    public void StopAchievementProgressHook()
    {
        achievementProgressHook?.Dispose();
        achievementProgressHook = null;
        while (achievementProgressReplies.TryDequeue(out _))
        {
        }
    }

    public bool TryDequeueAchievementProgress(out AchievementProgressSample sample)
        => achievementProgressReplies.TryDequeue(out sample);

    public void EnqueueAchievementProgress(uint id, uint current, uint maximum)
        => achievementProgressReplies.Enqueue(new(AchievementProgressState.Loaded, id, current, maximum));

    public IReadOnlyList<AchievementEntry> ReadAchievementCatalog(CancellationToken token)
        => AchievementCatalogReader.Read(data.Excel, token);

    public unsafe AchievementCompletionLoadResult EnsureAchievementCompletionLoaded(bool requestIfMissing)
    {
        if (!framework.IsInFrameworkUpdateThread)
            return AchievementCompletionLoadResult.WrongThread;
        if (!IsCompatible)
            return AchievementCompletionLoadResult.Incompatible;
        if (!IsLoggedIn || !IsRuntimeReady || player.ContentId == 0)
            return AchievementCompletionLoadResult.RuntimeUnavailable;
        // 已加载完成列表使用Dalamud公开服务，不依赖FFCS完成函数或其他原生布局。
        if (unlocks.IsAchievementListLoaded)
            return AchievementCompletionLoadResult.Ready;
        if (!IsNativeAchievementListRequestCompatible)
            return AchievementCompletionLoadResult.Incompatible;
        var owner = player.ContentId;
        var instance = (nint)NativeAchievement.StaticAddressPointers.pInstance;
        var playerState = (nint)NativePlayerState.StaticAddressPointers.pInstance;
        if (!AchievementProgressReader.IsPlayerLoaded(playerState))
            return AchievementCompletionLoadResult.PlayerUnavailable;
        if (!AchievementProgressReader.TryReadListState(instance, out var before))
            return AchievementCompletionLoadResult.ListUnreadable;
        if (before == AchievementProgressState.Loaded)
            return unlocks.IsAchievementListLoaded ? AchievementCompletionLoadResult.Ready : AchievementCompletionLoadResult.CompletionUnavailable;
        if (before == AchievementProgressState.Requested)
            return AchievementCompletionLoadResult.WaitingForReply;
        if (!requestIfMissing)
            return AchievementCompletionLoadResult.NotRequested;
        var function = (nint)NativeAchievement.MemberFunctionPointers.RequestCompletedAchievements;
        if (!NotebookAgentReader.Executable(function))
            return AchievementCompletionLoadResult.RequestUnavailable;
        // 不写State，不碰单条计数槽；调用前重新核对会话、地址、函数页和Invalid状态。
        if (!IsLoggedIn || !IsRuntimeReady || player.ContentId != owner
            || (nint)NativeAchievement.StaticAddressPointers.pInstance != instance
            || (nint)NativePlayerState.StaticAddressPointers.pInstance != playerState
            || (nint)NativeAchievement.MemberFunctionPointers.RequestCompletedAchievements != function
            || !AchievementProgressReader.IsPlayerLoaded(playerState) || !NotebookAgentReader.Executable(function)
            || !AchievementProgressReader.TryReadListState(instance, out var check) || check != before)
            return AchievementCompletionLoadResult.SessionChanged;
        ((NativeAchievement*)instance)->RequestCompletedAchievements();
        return AchievementCompletionLoadResult.RequestSent;
    }

    public unsafe AchievementCompletionReadResult TryReadAchievementCompletion(
        IReadOnlyList<uint> ids,
        out IReadOnlyDictionary<uint, AchievementCompletion> states)
    {
        states = new Dictionary<uint, AchievementCompletion>();
        if (!framework.IsInFrameworkUpdateThread)
            return AchievementCompletionReadResult.WrongThread;
        if (!IsCompatible)
            return AchievementCompletionReadResult.Incompatible;
        if (!client.IsLoggedIn || !IsRuntimeReady || player.ContentId == 0)
            return AchievementCompletionReadResult.RuntimeUnavailable;
        if (!player.IsLoaded)
            return AchievementCompletionReadResult.PlayerUnavailable;
        if (ids.Count is 0 or > 128)
            return AchievementCompletionReadResult.InvalidBatch;
        if (!unlocks.IsAchievementListLoaded)
            return AchievementCompletionReadResult.ListUnavailable;

        var owner = player.ContentId;
        var values = new Dictionary<uint, AchievementCompletion>();
        var sheet = data.GetExcelSheet<AchievementSheet>();
        foreach (var id in ids)
        {
            // 主完成位图仅有4078位；更高的新表ID不能送入旧客户端函数。
            // 静默跳过会让调用方把不完整分片误当成完整位图。
            if (id >= 4078 || !sheet.TryGetRow(id, out var row) || row.RowId != id)
                return AchievementCompletionReadResult.InvalidAchievementId;
            values.Add(id, unlocks.IsAchievementComplete(row) ? AchievementCompletion.Complete : AchievementCompletion.Incomplete);
        }
        // IUnlockState.IsAchievementComplete uses Dalamud's own loaded-player guard.
        // Rechecking that public state avoids a second, independent raw PlayerState read.
        if (!client.IsLoggedIn || !player.IsLoaded || player.ContentId != owner || !IsRuntimeReady)
            return AchievementCompletionReadResult.SessionChanged;
        if (!unlocks.IsAchievementListLoaded)
            return AchievementCompletionReadResult.ListUnavailable;
        states = values;
        return AchievementCompletionReadResult.Ready;
    }

    public unsafe bool TryReadAchievementProgress(out AchievementProgressSample sample)
    {
        sample = default;
        if (!framework.IsInFrameworkUpdateThread || !IsNativeAchievementProgressCompatible || !IsLoggedIn || !IsRuntimeReady
            || NativeAchievement.StaticAddressPointers.pInstance == null
            || !AchievementProgressReader.IsPlayerLoaded((nint)NativePlayerState.StaticAddressPointers.pInstance))
            return false;
        var owner = player.ContentId;
        if (!AchievementProgressReader.TryReadSlot((nint)NativeAchievement.StaticAddressPointers.pInstance, out sample))
            return false;
        if (IsLoggedIn && player.ContentId == owner && IsRuntimeReady)
            return true;
        sample = default;
        return false;
    }

    public unsafe AchievementProgressDispatch RequestAchievementProgress(uint id, out AchievementProgressSample? after, bool allowRequestedSlot = false)
    {
        // 保留旧调用签名，但不允许任何调用覆盖游戏正在处理的请求。
        _ = allowRequestedSlot;
        after = null;
        // 只接受Framework显式单项调用；宿主指纹、实际表ID、已加载角色及函数页均需通过。
        if (!framework.IsInFrameworkUpdateThread || !IsNativeAchievementProgressCompatible || !IsLoggedIn || !IsRuntimeReady)
            return AchievementProgressDispatch.Unavailable;
        if (id == 0 || !data.GetExcelSheet<AchievementSheet>().TryGetRow(id, out _))
            return AchievementProgressDispatch.MissingRow;
        var owner = player.ContentId;
        var instance = (nint)NativeAchievement.StaticAddressPointers.pInstance;
        var playerState = (nint)NativePlayerState.StaticAddressPointers.pInstance;
        var function = (nint)NativeAchievement.MemberFunctionPointers.RequestAchievementProgress;
        if (owner == 0 || !AchievementProgressReader.IsPlayerLoaded(playerState)
            || instance == 0 || !NotebookAgentReader.Executable(function))
            return AchievementProgressDispatch.Unavailable;
        if (!AchievementProgressReader.TryReadSlot(instance, out var before))
            return AchievementProgressDispatch.UnstableSlot;
        if (before.State == AchievementProgressState.Requested)
            return AchievementProgressDispatch.Busy;
        // 不跨帧保留指针。调用前核对同一角色、实例、函数与共享槽，已有请求不覆盖。
        if (!IsLoggedIn || !IsRuntimeReady || player.ContentId != owner
            || (nint)NativeAchievement.StaticAddressPointers.pInstance != instance
            || (nint)NativePlayerState.StaticAddressPointers.pInstance != playerState
            || (nint)NativeAchievement.MemberFunctionPointers.RequestAchievementProgress != function
            || !AchievementProgressReader.IsPlayerLoaded(playerState) || !NotebookAgentReader.Executable(function))
            return AchievementProgressDispatch.Unavailable;
        if (!AchievementProgressReader.TryReadSlot(instance, out var check) || check != before)
            return AchievementProgressDispatch.UnstableSlot;
        achievementProgressReplies.Clear();
        ((NativeAchievement*)instance)->RequestAchievementProgress(id);
        // 尽早见证Requested转换；没有看到转换时不能把旧Loaded当成新回包。
        if (IsLoggedIn && IsRuntimeReady && player.ContentId == owner
            && (nint)NativeAchievement.StaticAddressPointers.pInstance == instance
            && AchievementProgressReader.TryReadSlot(instance, out var observed))
            after = observed;
        return AchievementProgressDispatch.Sent;
    }
}
