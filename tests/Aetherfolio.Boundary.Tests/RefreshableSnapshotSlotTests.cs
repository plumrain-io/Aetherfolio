using Aetherfolio.Infrastructure;

static class RefreshableSnapshotSlotTests
{
    private sealed class Reader
    {
        public List<(TaskCompletionSource<object> Result, CancellationToken Token)> Calls { get; } = [];
        public List<Exception> Failures { get; } = [];
        public RefreshableSnapshotSlot<object> Slot
        {
            get;
        }
        public Reader()
        {
            Slot = new(token =>
            {
                var source = new TaskCompletionSource<object>();
                Calls.Add((source, token));
                return source.Task; // 故意不响应取消，覆盖慢读取器的晚结果。
            }, Failures.Add);
        }
        public object Complete(int index)
        {
            var value = new object();
            Calls[index].Result.SetResult(value);
            return value;
        }
    }

    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Refreshable snapshot slot assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("Tooltip static slot remains warm without hover or a time-to-live", () =>
        {
            var reader = new Reader();
            using var slot = reader.Slot;
            slot.Update(true, true);
            var value = reader.Complete(0);
            // Framework tick次数、Hover、库存刷新和墙钟不参与索引寿命。
            for (var tick = 0; tick < 100_000; tick++)
                slot.Update(true, true);
            Check(reader.Calls.Count == 1 && ReferenceEquals(value, slot.Value) && !slot.IsBusy);
        });
        test("Static slot refresh keeps the old value until replacement is ready", () =>
        {
            var reader = new Reader();
            using var slot = reader.Slot;
            slot.Update(true, true);
            var old = reader.Complete(0);
            slot.Update(true, true);
            slot.Update(true, true, requestRefresh: true);
            Check(slot.IsBusy && ReferenceEquals(old, slot.Value) && reader.Calls.Count == 2);
            var replacement = reader.Complete(1);
            slot.Update(true, true);
            Check(ReferenceEquals(replacement, slot.Value) && !slot.IsBusy);
        });
        test("Repeated refreshes merge without concurrent scans or accepting stale results", () =>
        {
            var reader = new Reader();
            using var slot = reader.Slot;
            slot.Update(true, true);
            var old = reader.Complete(0);
            slot.Update(true, true);
            slot.Update(true, true, requestRefresh: true);
            for (var i = 0; i < 50; i++)
                slot.Update(true, true, requestRefresh: true);
            Check(reader.Calls.Count == 2 && reader.Calls[1].Token.IsCancellationRequested && slot.RefreshPending);
            reader.Complete(1);
            slot.Update(true, true);
            Check(reader.Calls.Count == 3 && ReferenceEquals(old, slot.Value));
            var replacement = reader.Complete(2);
            slot.Update(true, true);
            Check(ReferenceEquals(replacement, slot.Value) && !slot.RefreshPending);
        });
        test("Disable clears the static value and reenable rejects the prior task", () =>
        {
            var reader = new Reader();
            using var slot = reader.Slot;
            slot.Update(true, true);
            reader.Complete(0);
            slot.Update(true, true);
            slot.Update(true, true, requestRefresh: true);
            slot.Update(false, true);
            Check(slot.Value is null && reader.Calls[1].Token.IsCancellationRequested);
            slot.Update(true, true);
            Check(reader.Calls.Count == 2 && slot.Value is null);
            reader.Complete(1);
            slot.Update(true, true);
            Check(reader.Calls.Count == 3 && slot.Value is null);
            var replacement = reader.Complete(2);
            slot.Update(true, true);
            Check(ReferenceEquals(replacement, slot.Value));
        });
        test("Static slot failure preserves old results and retries only on explicit request", () =>
        {
            var reader = new Reader();
            using var slot = reader.Slot;
            slot.Update(true, true);
            var old = reader.Complete(0);
            slot.Update(true, true);
            slot.Update(true, true, requestRefresh: true);
            reader.Calls[1].Result.SetException(new IOException("synthetic"));
            for (var i = 0; i < 100; i++)
                slot.Update(true, true);
            Check(slot.Failed && ReferenceEquals(old, slot.Value) && reader.Calls.Count == 2
                && reader.Failures.Count == 1);
            slot.Update(true, true, requestRefresh: true);
            var replacement = reader.Complete(2);
            slot.Update(true, true);
            Check(!slot.Failed && ReferenceEquals(replacement, slot.Value));
        });
        test("Activity postpones a requested scan without clearing usable static results", () =>
        {
            var reader = new Reader();
            using var slot = reader.Slot;
            slot.Update(true, false);
            Check(reader.Calls.Count == 0 && slot.RefreshPending);
            slot.Update(true, true);
            var old = reader.Complete(0);
            slot.Update(true, true);
            for (var i = 0; i < 100; i++)
                slot.Update(true, false);
            slot.Update(true, false, requestRefresh: true);
            Check(ReferenceEquals(old, slot.Value) && reader.Calls.Count == 1 && slot.RefreshPending);
            slot.Update(true, true);
            Check(reader.Calls.Count == 2 && ReferenceEquals(old, slot.Value));
        });
        test("Unload cancels the static slot and never accepts late completion or requests", () =>
        {
            var reader = new Reader();
            var slot = reader.Slot;
            slot.Update(true, true);
            slot.Dispose();
            Check(reader.Calls[0].Token.IsCancellationRequested);
            reader.Complete(0);
            slot.Update(true, true, requestRefresh: true);
            slot.Dispose();
            Check(slot.Value is null && !slot.IsBusy && !slot.RefreshPending && reader.Calls.Count == 1);
        });
        test("Superseded static scan failures are observed without poisoning the current revision", () =>
        {
            var reader = new Reader();
            using var slot = reader.Slot;
            slot.Update(true, true);
            slot.Update(true, true, requestRefresh: true);
            reader.Calls[0].Result.SetException(new IOException("late synthetic"));
            slot.Update(true, true);
            Check(reader.Calls.Count == 2 && reader.Failures.Count == 0 && !slot.Failed);
            reader.Complete(1);
            slot.Update(true, true);
            Check(slot.Value is not null);
        });
        test("Synchronous start and diagnostic failures stay within the static slot boundary", () =>
        {
            var calls = 0;
            using var slot = new RefreshableSnapshotSlot<object>(
                _ =>
{
    calls++;
    throw new IOException("synthetic");
},
                _ => throw new InvalidOperationException("diagnostic"));
            for (var i = 0; i < 100; i++)
                slot.Update(true, true);
            Check(slot.Failed && calls == 1 && !slot.IsBusy);
            slot.Update(true, true, requestRefresh: true);
            Check(calls == 2 && slot.Failed);
        });
    }
}
