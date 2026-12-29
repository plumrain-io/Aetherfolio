namespace Aetherfolio.Game;

internal sealed class NativeItemTooltipSlowReportGate
{
    private const double ThresholdMilliseconds = 5;
    private readonly long reportIntervalTicks;
    private long lastReportTimestamp;

    public NativeItemTooltipSlowReportGate(long reportIntervalTicks)
    {
        if (reportIntervalTicks <= 0)
            throw new ArgumentOutOfRangeException(nameof(reportIntervalTicks));
        this.reportIntervalTicks = reportIntervalTicks;
    }

    public bool TryAcquire(double extensionMilliseconds, double originalMilliseconds, long timestamp)
    {
        if (!double.IsFinite(extensionMilliseconds)
            || !double.IsFinite(originalMilliseconds)
            || timestamp <= 0
            || Math.Max(extensionMilliseconds, originalMilliseconds) < ThresholdMilliseconds)
            return false;

        while (true)
        {
            var previous = Interlocked.Read(ref lastReportTimestamp);
            if (previous != 0 && (timestamp <= previous || timestamp - previous < reportIntervalTicks))
                return false;
            if (Interlocked.CompareExchange(ref lastReportTimestamp, timestamp, previous) == previous)
                return true;
        }
    }
}
