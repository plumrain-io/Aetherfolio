using Aetherfolio.Core;

using Dalamud.Plugin;
using Dalamud.Plugin.Ipc.Exceptions;

namespace Aetherfolio.Integrations;

public sealed record OptionalPluginStatus(string Name, string PurposeKey, IntegrationState State,
    string? Version, bool? Busy, string? Detail)
{
    public string? ReadOnlyStatus => Busy switch { true => "boolean.true", false => "boolean.false", _ => null };
    public string? BlockKey => State switch
    {
        IntegrationState.NotInstalled or IntegrationState.DisabledOrUnavailable => null,
        IntegrationState.Ready when Busy == false => null,
        IntegrationState.Ready when Busy == true => "retainer.refresh.otherPlugin",
        _ => "retainer.refresh.ipcUnavailable"
    };
}

/// <summary>面板与动作共用只读契约，不共用检查结果。缺席与已加载但状态未知须区别处理。</summary>
public sealed class RetainerAutomationInterlock
{
    internal readonly record struct Installation(bool Loaded, string Version);
    private readonly record struct Target(string Name, string Purpose, string Channel);
    private static readonly Target[] Targets =
    [
        new("Artisan", "integration.purpose.crafting", "Artisan.IsBusy"),
        new("AutoRetainer", "integration.purpose.retainers", "AutoRetainer.PluginState.IsBusy")
    ];
    private readonly Func<string, Installation?> find;
    private readonly Func<string, object?> readBusy;

    public RetainerAutomationInterlock(IDalamudPluginInterface pluginInterface)
        : this(name =>
        {
            var installed = pluginInterface.InstalledPlugins.SingleOrDefault(x =>
                x.InternalName.Equals(name, StringComparison.OrdinalIgnoreCase));
            return installed is null ? null : new Installation(installed.IsLoaded, installed.Version.ToString());
        },
        // Dalamud 会尝试将返回值转为订阅类型。先保留原始标量，避免把 0、"false" 等误判为空闲。
        channel => pluginInterface.GetIpcSubscriber<object>(channel).InvokeFunc())
    {
    }

    internal RetainerAutomationInterlock(Func<string, Installation?> find, Func<string, object?> readBusy)
    {
        this.find = find;
        this.readBusy = readBusy;
    }

    internal OptionalPluginStatus[] ReadPanel() => Targets.Select(Probe).ToArray();

    public string? Check()
    {
        foreach (var target in Targets)
            if (Probe(target).BlockKey is { } reason)
                return reason;
        return null;
    }

    private OptionalPluginStatus Probe(Target target)
    {
        string? version = null;
        OptionalPluginStatus Result(IntegrationState state, bool? busy = null, string? detail = null)
            => new(target.Name, target.Purpose, state, version, busy, detail);
        try
        {
            if (find(target.Name) is not { } installed)
                return Result(IntegrationState.NotInstalled);
            version = installed.Version;
            if (!installed.Loaded)
                return Result(IntegrationState.DisabledOrUnavailable);
            return readBusy(target.Channel) is bool busy
                ? Result(IntegrationState.Ready, busy)
                : Result(IntegrationState.Incompatible, detail: "abi.typeMismatch");
        }
        catch (IpcNotReadyError)
        {
            return Result(IntegrationState.Unknown, detail: "abi.unavailable");
        }
        catch (IpcTypeMismatchError)
        {
            return Result(IntegrationState.Incompatible, detail: "abi.typeMismatch");
        }
        catch (Exception ex)
        {
            return Result(IntegrationState.Error, detail: ex.GetType().Name);
        }
    }
}
