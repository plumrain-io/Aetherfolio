using Aetherfolio.Infrastructure;

static class BackgroundWorkTests
{
    public static void Register(Action<string, Action> test)
    {
        void Check(bool value)
        {
            if (!value)
                throw new Exception("Background lifetime assertion failed.");
        }
        test("Unload cancels running work drains it and rejects new work", () =>
        {
            var scope = new BackgroundWorkScope();
            using var started = new ManualResetEventSlim();
            var task = scope.Run(token =>
            {
                started.Set();
                while (!token.IsCancellationRequested)
                    Thread.Yield();
                token.ThrowIfCancellationRequested();
                return 1;
            });
            Check(started.Wait(TimeSpan.FromSeconds(5)));
            Check(scope.Stop(TimeSpan.FromSeconds(2)) && task.IsCanceled);
            try
            {
                scope.Run(_ => 2);
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            throw new Exception("Work was scheduled after unload.");
        });
        test("Unload timeout does not wait indefinitely for a blocked reader", () =>
        {
            var scope = new BackgroundWorkScope();
            using var started = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var task = scope.Run(token =>
            {
                started.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException();
                token.ThrowIfCancellationRequested();
                return 1;
            });
            try
            {
                Check(started.Wait(TimeSpan.FromSeconds(5)));
                Check(!scope.Stop(TimeSpan.Zero));
            }
            finally
            {
                release.Set();
            }
            try
            {
                task.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            throw new Exception("Late task was not canceled.");
        });
        test("A throwing cancellation callback does not strand late work or reopen the scope", () =>
        {
            var scope = new BackgroundWorkScope();
            using var started = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var task = scope.RunCancelable(out _, token =>
            {
                using var registration = token.Register(() => throw new InvalidOperationException("synthetic"));
                started.Set();
                if (!release.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException();
                return token.IsCancellationRequested;
            });
            try
            {
                Check(started.Wait(TimeSpan.FromSeconds(5)));
                try
                {
                    scope.Stop(TimeSpan.Zero);
                    throw new InvalidOperationException("Expected cancellation failure.");
                }
                catch (AggregateException error)
                {
                    Check(error.Flatten().InnerExceptions.Single() is InvalidOperationException);
                }
                Check(!scope.Stop(TimeSpan.Zero));
            }
            finally
            {
                release.Set();
            }
            Check(task.GetAwaiter().GetResult());
            Check(SpinWait.SpinUntil(() => scope.Stop(TimeSpan.Zero), TimeSpan.FromSeconds(2)));
        });
        test("Faulted work does not escape the unload boundary", () =>
        {
            var scope = new BackgroundWorkScope();
            var task = scope.Run<int>(_ => throw new IOException("synthetic"));
            try
            {
                task.GetAwaiter().GetResult();
            }
            catch (IOException) { }
            Check(scope.Stop(TimeSpan.FromSeconds(1)));
        });
        test("One query can be canceled without stopping the shared work scope", () =>
        {
            var scope = new BackgroundWorkScope();
            using var operation = new CancellationTokenSource();
            using var started = new ManualResetEventSlim();
            var task = scope.Run(token =>
            {
                started.Set();
                token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5));
                token.ThrowIfCancellationRequested();
                return 1;
            }, operation.Token);
            Check(started.Wait(TimeSpan.FromSeconds(5)));
            operation.Cancel();
            try
            {
                task.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) { }
            Check(task.IsCanceled && scope.Run(_ => 2).GetAwaiter().GetResult() == 2);
            Check(scope.Stop(TimeSpan.FromSeconds(1)));
        });
        test("Query cancellation and task completion can race without touching a disposed source", () =>
        {
            for (var iteration = 0; iteration < 500; iteration++)
            {
                var operation = new BackgroundOperationCancellation();
                _ = operation.Token;
                Parallel.Invoke(() => operation.Cancel(), operation.Dispose);
                Check(!operation.Cancel());
            }

            var completed = new BackgroundOperationCancellation();
            completed.Dispose();
            Check(!completed.Cancel());
        });
    }
}
