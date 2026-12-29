namespace Aetherfolio.Core;

public enum MapOpenBlockReason
{
    None,
    Disposed,
    UpdatesPaused,
    SessionUnavailable,
    GameIncompatible,
    RuntimeNotReady,
    MapRejected,
}

public readonly record struct MapOpenAttempt(MapOpenBlockReason Reason)
{
    public bool Opened => Reason == MapOpenBlockReason.None;

    public static MapOpenAttempt Execute(
        Func<MapOpenBlockReason> getBlockReason,
        Func<bool> openMap)
    {
        ArgumentNullException.ThrowIfNull(getBlockReason);
        ArgumentNullException.ThrowIfNull(openMap);

        var blockReason = getBlockReason();
        if (blockReason != MapOpenBlockReason.None)
            return new(blockReason);

        return openMap()
            ? new(MapOpenBlockReason.None)
            : new(MapOpenBlockReason.MapRejected);
    }
}
