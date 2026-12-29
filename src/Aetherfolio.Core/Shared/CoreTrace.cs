using System.Diagnostics;

namespace Aetherfolio.Core;

public static class CoreTrace
{
    // Core 默认输出的是诊断事件；宿主日志由 DiagnosticTrace 决定最终级别。
    public static TraceSource Source { get; } = new("Aetherfolio.Core", SourceLevels.Verbose);

    internal static void Verbose(int eventId, string message)
        => Write(TraceEventType.Verbose, eventId, message);

    internal static void Information(int eventId, string message) => Write(TraceEventType.Information, eventId, message);

    internal static void Warning(int eventId, string message) => Write(TraceEventType.Warning, eventId, message);

    internal static void Failure(int eventId, string operation, Exception exception)
        => Write(TraceEventType.Error, eventId, $"{operation}; exception={exception.GetType().Name}");

    private static void Write(TraceEventType severity, int eventId, string message)
    {
        // 日志接收端属于可选宿主设施；监听器异常不得改变计算、保存或状态隔离的结果。
        // 只发送计数、静态数据身份与状态，不包含角色身份、个人备注、路径或 IPC 载荷。
        try
        {
            Source.TraceEvent(severity, eventId, message);
        }
        catch (Exception) { }
    }
}
