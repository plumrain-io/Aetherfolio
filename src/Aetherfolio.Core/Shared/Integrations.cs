namespace Aetherfolio.Core;

public enum IntegrationState
{
    NotInstalled, DisabledOrUnavailable, Ready, Incompatible, Error, Unknown
}
public enum ExecutionState
{
    Draft, Submitted, Running, Completed, Failed, Unknown
}

public sealed record IntegrationStatus(string Name, IntegrationState State, string? Version,
    IReadOnlyList<string> Capabilities, DateTimeOffset CheckedAt, string? DetailKey = null);
public sealed record IntegrationCallResult(bool Accepted, string MessageKey);

public interface IIntegrationAdapter
{
    string Name
    {
        get;
    }
    Task<IntegrationStatus> ProbeAsync(CancellationToken cancellationToken);
    Task<IntegrationCallResult> ExecuteAsync(string capability, string payload, CancellationToken cancellationToken);
}

public sealed class IntegrationGateway
{
    private readonly IIntegrationAdapter adapter;
    private readonly TimeSpan timeout;
    public IntegrationStatus Status
    {
        get; private set;
    }
    public ExecutionState Execution { get; private set; } = ExecutionState.Draft;

    public IntegrationGateway(IIntegrationAdapter adapter, TimeSpan? timeout = null)
    {
        this.adapter = adapter;
        this.timeout = timeout ?? TimeSpan.FromSeconds(3);
        Status = new(adapter.Name, IntegrationState.Unknown, null, [], DateTimeOffset.UtcNow);
    }

    public async Task<IntegrationStatus> CheckAsync(CancellationToken cancellationToken = default)
    {
        CoreTrace.Verbose(5000, "integration.probe.begin");
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            var discovered = await adapter.ProbeAsync(deadline.Token).WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            if (discovered is null || discovered.Capabilities is null || !Enum.IsDefined(discovered.State))
                throw new InvalidDataException("Invalid integration capability response.");
            Status = discovered;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            CoreTrace.Verbose(5004, "integration.probe.canceled");
            throw;
        }
        catch (Exception ex)
        {
            CoreTrace.Failure(5099, "integration.probe.failed", ex);
            Status = new(adapter.Name, IntegrationState.Error, null, [], DateTimeOffset.UtcNow, TextKeys.IntegrationProbeFailed);
        }
        if (Status.State != IntegrationState.Ready && Execution is ExecutionState.Submitted or ExecutionState.Running)
            Execution = ExecutionState.Unknown;
        CoreTrace.Verbose(5001, $"integration.probe.complete; state={Status.State}; capabilities={Status.Capabilities.Count}; execution={Execution}");
        return Status;
    }

    public async Task<IntegrationCallResult> ExecuteAsync(string capability, string payload, CancellationToken cancellationToken = default)
    {
        CoreTrace.Verbose(5100, "integration.execute.begin");
        await CheckAsync(cancellationToken).ConfigureAwait(false);
        if (Status.State != IntegrationState.Ready)
        {
            CoreTrace.Verbose(5102, $"integration.execute.blocked; state={Status.State}");
            return new(false, TextKeys.IntegrationUnavailable);
        }
        if (!Status.Capabilities.Contains(capability, StringComparer.Ordinal))
        {
            CoreTrace.Verbose(5102, "integration.execute.blocked; reason=unsupportedCapability");
            return new(false, TextKeys.IntegrationUnsupported);
        }
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(timeout);
            var result = await adapter.ExecuteAsync(capability, payload, deadline.Token).WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
            if (result is null)
                throw new InvalidDataException("Invalid integration execution response.");
            // IPC 接受请求不代表游戏已完成；只能由权威回读另行确认完成。
            if (result.Accepted)
                Execution = ExecutionState.Submitted;
            CoreTrace.Verbose(5101, $"integration.execute.returned; accepted={result.Accepted}; execution={Execution}");
            return result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Execution = ExecutionState.Unknown;
            CoreTrace.Verbose(5103, "integration.execute.canceled; execution=Unknown");
            throw;
        }
        catch (Exception ex)
        {
            CoreTrace.Failure(5199, "integration.execute.failed", ex);
            Execution = ExecutionState.Unknown;
            Status = Status with
            {
                State = IntegrationState.Error,
                DetailKey = TextKeys.IntegrationCallFailed,
                CheckedAt = DateTimeOffset.UtcNow
            };
            return new(false, TextKeys.IntegrationCallFailed);
        }
    }

    public void ObserveAuthoritativeCompletion(bool? completed)
    {
        Execution = completed switch
        {
            true => ExecutionState.Completed,
            false => ExecutionState.Running,
            null => ExecutionState.Unknown
        };
        CoreTrace.Verbose(5200, $"integration.execution.observed; execution={Execution}");
    }
}

/// <summary>仅供离线演示与故障验证；不是任一真实插件的 IPC 实现。</summary>
public sealed class MockIntegrationAdapter(string name = "Mock crafting adapter") : IIntegrationAdapter
{
    public string Name { get; } = name;
    public IntegrationState State { get; set; } = IntegrationState.NotInstalled;
    public string? Version
    {
        get; set;
    }
    public IReadOnlyList<string> Capabilities { get; set; } = ["craft.submit"];
    public bool ThrowOnProbe
    {
        get; set;
    }
    public bool ThrowOnExecute
    {
        get; set;
    }
    public bool AcceptExecution { get; set; } = true;
    public TimeSpan Delay
    {
        get; set;
    }
    public int ExecuteCount
    {
        get; private set;
    }

    public async Task<IntegrationStatus> ProbeAsync(CancellationToken cancellationToken)
    {
        if (Delay > TimeSpan.Zero)
            await Task.Delay(Delay, cancellationToken);
        if (ThrowOnProbe)
            throw new InvalidOperationException("Simulated probe failure.");
        return new(Name, State, Version, State == IntegrationState.Ready ? Capabilities : [], DateTimeOffset.UtcNow);
    }

    public async Task<IntegrationCallResult> ExecuteAsync(string capability, string payload, CancellationToken cancellationToken)
    {
        ExecuteCount++;
        if (Delay > TimeSpan.Zero)
            await Task.Delay(Delay, cancellationToken);
        if (ThrowOnExecute)
            throw new InvalidOperationException("Simulated execution failure.");
        return new(AcceptExecution, AcceptExecution ? TextKeys.IntegrationSubmitted : TextKeys.IntegrationRejected);
    }
}
