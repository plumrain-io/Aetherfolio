using System.Diagnostics;
using System.Reflection;

using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

using Dalamud.Plugin.Services;

static class DiagnosticTraceTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Diagnostic trace keeps routine events verbose and explicit information events informational", () =>
        {
            CapturingPluginLog.Reset();
            var log = DispatchProxy.Create<IPluginLog, CapturingPluginLog>();
            using (var trace = new DiagnosticTrace(log))
            {
                trace.Event("routine.event");
                using (var operation = trace.Start("routine.operation"))
                {
                    operation.Success("done");
                }
                trace.Info("important.event");
                CoreTrace.Source.TraceEvent(TraceEventType.Verbose, 1, "core.routine");
                CoreTrace.Source.TraceEvent(TraceEventType.Information, 2, "core.important");
                CoreTrace.Source.TraceEvent(TraceEventType.Warning, 3, "core.warning");
                CoreTrace.Source.TraceEvent(TraceEventType.Error, 4, "core.failure");
            }

            Check(CoreTrace.Source.Switch.Level == SourceLevels.Verbose);
            Check(CapturingPluginLog.Events.Count(x => x == nameof(IPluginLog.Verbose)) == 4);
            Check(CapturingPluginLog.Events.Count(x => x == nameof(IPluginLog.Information)) == 2);
            Check(CapturingPluginLog.Events.Count(x => x == nameof(IPluginLog.Warning)) == 1);
            Check(CapturingPluginLog.Events.Count(x => x == nameof(IPluginLog.Error)) == 1);
        });
    }

    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Diagnostic trace level assertion failed.");
    }

}

public class CapturingPluginLog : DispatchProxy
{
    public static List<string> Events { get; } = [];

    public static void Reset()
    {
        Events.Clear();
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is null)
            return null;

        Events.Add(targetMethod.Name);

        if (targetMethod.ReturnType.IsValueType)
            return Activator.CreateInstance(targetMethod.ReturnType);

        return null;
    }
}
