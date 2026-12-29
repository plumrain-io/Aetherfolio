using System.Diagnostics;

using Aetherfolio.Core;

using Dalamud.Plugin.Services;

namespace Aetherfolio.Infrastructure;

/// <summary>
/// 记录插件诊断操作链；普通事件默认使用 Verbose，日志自身失败不能影响插件业务。
/// </summary>
public sealed class DiagnosticTrace : IDisposable
{
    private readonly IPluginLog log;
    private readonly TraceListener coreListener;
    private long sequence;

    public string SessionId { get; } = Guid.NewGuid().ToString("N")[..12];
    public long Sequence => Interlocked.Read(ref sequence);

    public DiagnosticTrace(IPluginLog log)
    {
        this.log = log;
        coreListener = new CoreListener(this);
        try
        {
            CoreTrace.Source.Listeners.Add(coreListener);
        }
        catch { }
    }

    public void Event(string operation, string details = "")
    {
        Write(
            Interlocked.Increment(ref sequence),
            operation,
            "event",
            details);
    }

    public void Info(string operation, string details = "")
    {
        Write(
            Interlocked.Increment(ref sequence),
            operation,
            "info",
            details,
            important: true);
    }

    public void Warning(string operation, string details = "")
    {
        try
        {
            log.Warning(
                "[AFTrace {Session}/{OperationId}] {Operation} {Phase} {Details}",
                SessionId,
                Interlocked.Increment(ref sequence),
                operation,
                "warning",
                details);
        }
        catch
        {
        }
    }

    public void Error(string operation, string details = "")
    {
        try
        {
            log.Error(
                "[AFTrace {Session}/{OperationId}] {Operation} {Phase} {Details}",
                SessionId,
                Interlocked.Increment(ref sequence),
                operation,
                "error",
                details);
        }
        catch
        {
        }
    }

    public Operation Start(string operation, string details = "")
        => new(this, Interlocked.Increment(ref sequence), operation, details);

    private void Write(long id, string operation, string phase, string details)
        => Write(id, operation, phase, details, important: false);

    private void Write(long id, string operation, string phase, string details, bool important)
    {
        try
        {
            if (important)
            {
                log.Information(
                    "[AFTrace {Session}/{OperationId}] {Operation} {Phase} {Details}",
                    SessionId,
                    id,
                    operation,
                    phase,
                    details);
            }
            else
            {
                log.Verbose(
                    "[AFTrace {Session}/{OperationId}] {Operation} {Phase} {Details}",
                    SessionId,
                    id,
                    operation,
                    phase,
                    details);
            }
        }
        catch
        {
            // 诊断出口也必须隔离，不能把日志系统异常送回 Framework。
        }
    }

    public void Fault(string operation, Exception exception, string details = "")
    {
        try
        {
            log.Error(
                "[AFTrace {Session}/{OperationId}] {Operation} failed code={Code} {Details} stack={Stack}",
                SessionId,
                Interlocked.Increment(ref sequence),
                operation,
                exception.GetType().Name,
                details,
                exception.StackTrace ?? "none");
        }
        catch { }
    }

    public void Dispose()
    {
        try
        {
            CoreTrace.Source.Listeners.Remove(coreListener);
            coreListener.Dispose();
        }
        catch { }
    }

    public sealed class Operation : IDisposable
    {
        private readonly DiagnosticTrace owner;
        private readonly long id;
        private readonly string operation;
        private readonly long started = Stopwatch.GetTimestamp();
        private string outcome = "incomplete";
        private string details = "";
        private bool disposed;

        internal Operation(DiagnosticTrace owner, long id, string operation, string details)
        {
            this.owner = owner;
            this.id = id;
            this.operation = operation;
            owner.Write(id, operation, "begin", details);
        }

        public void Success(string result = "")
        {
            outcome = "success";
            details = result;
        }

        public void Fail(Exception exception, string result = "")
        {
            outcome = "failed";
            details = $"code={exception.GetType().Name} {result}";
            owner.Fault(operation, exception, $"parent={id} {result}");
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            owner.Write(
                id,
                operation,
                "end",
                $"outcome={outcome} elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F2} {details}");
        }
    }

    private sealed class CoreListener(DiagnosticTrace owner) : TraceListener
    {
        public override void Write(string? message)
            => owner.Event("core", message ?? "");

        public override void WriteLine(string? message) => Write(message);

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
        {
            var details = $"event={id} level={eventType} {message}";
            switch (eventType)
            {
                case TraceEventType.Error:
                case TraceEventType.Critical:
                    owner.Error("core", details);
                    break;
                case TraceEventType.Warning:
                    owner.Warning("core", details);
                    break;
                case TraceEventType.Information:
                    owner.Info("core", details);
                    break;
                default:
                    owner.Event("core", details);
                    break;
            }
        }
    }
}
