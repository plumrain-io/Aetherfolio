namespace Aetherfolio.Core;

// 客户端单个共享请求槽的托管值，不带角色或请求序号；Requested不能证明请求属于AF。
public enum AchievementProgressState
{
    Invalid, Requested, Loaded
}
public readonly record struct AchievementProgressSample(AchievementProgressState State, uint Id, uint Current, uint Maximum)
{
    public bool HasValidCounter => State == AchievementProgressState.Loaded && Id != 0 && Maximum > 0 && Current <= Maximum;
}
public enum AchievementProgressDispatch
{
    Unavailable, Busy, Sent, MissingRow, UnstableSlot
}

// 整份完成位图与单条计数是独立请求；这里只传递门禁结果，不持有原生地址。
public enum AchievementCompletionLoadResult
{
    WrongThread, Incompatible, RuntimeUnavailable, PlayerUnavailable, ListUnreadable,
    RequestUnavailable, CompletionUnavailable, SessionChanged, NotRequested, WaitingForReply, RequestSent, Ready
}

public enum AchievementCompletionReadResult
{
    Ready,
    WrongThread,
    Incompatible,
    RuntimeUnavailable,
    PlayerUnavailable,
    ListUnavailable,
    ReadUnavailable,
    FunctionUnavailable,
    InstanceUnavailable,
    InvalidBatch,
    InvalidAchievementId,
    SessionChanged
}
