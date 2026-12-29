namespace Aetherfolio.Infrastructure;

/// <summary>隔离托管业务异常；日志内容由调用方的 sink 决定，不承诺隔离进程级或非托管崩溃。</summary>
public static class ExceptionBoundary
{
    public static bool Run(string operation, Action action, Action<string, Exception> report, Action? onFailure = null)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception exception) when (exception is not StackOverflowException)
        {
            TryReport(operation, exception, report);
            if (onFailure is not null)
            {
                try
                {
                    onFailure();
                }
                catch (Exception recoveryException) when (recoveryException is not StackOverflowException)
                {
                    // 恢复步骤也可能失败；独立报告一次，不递归调用失败的日志或恢复回调。
                    TryReport(operation + ".onFailure", recoveryException, report);
                }
            }
            return false;
        }
    }

    private static void TryReport(string operation, Exception exception, Action<string, Exception> report)
    {
        try
        {
            report(operation, exception);
        }
        catch (Exception reportException) when (reportException is not StackOverflowException) { }
    }
}

/// <summary>用于主线程绘制等重复回调：失败后暂停，只有显式 Reset 才重新尝试。</summary>
public sealed class ExceptionCircuitBreaker
{
    public bool IsOpen
    {
        get; private set;
    }

    public bool Run(string operation, Action action, Action<string, Exception> report, Action? onFailure = null)
    {
        if (IsOpen)
            return false;
        return ExceptionBoundary.Run(operation, () =>
        {
            try
            {
                action();
            }
            catch (Exception exception) when (exception is not StackOverflowException)
            {
                // 先打开熔断，再允许日志和关闭窗口回调运行，防止恢复过程重入重复绘制。
                IsOpen = true;
                throw;
            }
        }, report, onFailure);
    }

    public void Reset() => IsOpen = false;
}
