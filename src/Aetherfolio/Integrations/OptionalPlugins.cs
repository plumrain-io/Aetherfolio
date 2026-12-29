using Aetherfolio.Infrastructure;

namespace Aetherfolio.Integrations;

public sealed class OptionalPlugins(RetainerAutomationInterlock interlock, DiagnosticTrace trace)
{
    public IReadOnlyList<OptionalPluginStatus> Statuses { get; private set; } = [];
    public DateTimeOffset? CheckedAt
    {
        get; private set;
    }

    public void Refresh()
    {
        using var operation = trace.Start("ipc.refresh");
        Statuses = interlock.ReadPanel();
        CheckedAt = DateTimeOffset.UtcNow;
        foreach (var status in Statuses)
            trace.Event("ipc.probe", $"plugin={status.Name};state={status.State};busy={status.Busy};reason={status.Detail}");
        operation.Success($"rows={Statuses.Count}");
    }
}
