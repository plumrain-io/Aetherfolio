using Aetherfolio.Core;

static class RetainerAutomationTests
{
    private static void Check(bool value)
    {
        if (!value)
            throw new Exception("Retainer automation assertion failed.");
    }

    public static void Register(Action<string, Action> test)
    {
        test("A retainer failure retains its original phase until a valid new run starts", () =>
        {
            var at = DateTimeOffset.UnixEpoch;
            var run = new RetainerRefreshRun();
            Check(run.Start(1, [55], at));
            run.Sent(RetainerRefreshAction.Select, at, 0);
            run.Sent(RetainerRefreshAction.OpenInventory, at, 0);
            run.Next(View(inventory: true, token: 55), at.AddSeconds(1));
            run.Next(View(inventory: true, token: 55), at.AddSeconds(32));
            Check(run.Phase == RetainerRefreshPhase.Failed && run.FailurePhase == RetainerRefreshPhase.Reading);
            Check(!run.Start(1, [], at.AddSeconds(33)) && run.FailurePhase == RetainerRefreshPhase.Reading);
            Check(run.Start(1, [55], at.AddSeconds(34)) && run.FailurePhase is null && run.FailureKey is null);
            run.Fail("retainer.refresh.interrupted");
            run.Reset();
            Check(run.FailurePhase is null && run.FailureKey is null);
        });
        test("Retainer refresh freezes ordered identities and waits for a new mapped receipt before leaving", () =>
        {
            var at = DateTimeOffset.UnixEpoch;
            var run = new RetainerRefreshRun();
            ulong[] targets = [55, 56];
            Check(run.Start(1, targets, at));
            targets[0] = 99;
            Check(run.Target == 55);
            var view = View(list: true);
            Check(run.Next(view, at.AddMilliseconds(299)) is null);
            Check(run.Next(view, at.AddMilliseconds(300)) == RetainerRefreshAction.Select);
            run.Sent(RetainerRefreshAction.Select, at.AddMilliseconds(300), 9);
            Check(run.Next(view, at.AddSeconds(1)) is null);
            view = View(menu: true, token: 55);
            Check(run.Next(view, at.AddSeconds(1)) == RetainerRefreshAction.OpenInventory);
            run.Sent(RetainerRefreshAction.OpenInventory, at.AddSeconds(1), 9);
            view = View(inventory: true, token: 55);
            run.Next(view, at.AddSeconds(2));
            Check(run.Phase == RetainerRefreshPhase.Reading);
            foreach (var receipt in new[] { new RetainerPositionReceipt(55, 9, at.AddSeconds(4), true),
                new(55, 10, at, true), new(55, 10, at.AddSeconds(4), false), new(56, 10, at.AddSeconds(4), true) })
            {
                run.Next(view with
                {
                    Receipt = receipt
                }, at.AddSeconds(4));
                Check(run.Completed == 0);
            }
            view = view with
            {
                Receipt = new(55, 10, at.AddSeconds(4), true)
            };
            run.Next(view, at.AddSeconds(4), readingComplete: false);
            Check(run.Completed == 0);
            run.Next(view, at.AddSeconds(4));
            Check(run.Completed == 1 && run.Phase == RetainerRefreshPhase.Closing);
            Check(run.Next(view, at.AddSeconds(5)) == RetainerRefreshAction.CloseInventory);
            run.Sent(RetainerRefreshAction.CloseInventory, at.AddSeconds(5), 10);
            Check(run.Next(view, at.AddSeconds(6)) is null);
            view = View(menu: true, token: 55);
            Check(run.Next(view, at.AddSeconds(6)) == RetainerRefreshAction.Leave);
            run.Sent(RetainerRefreshAction.Leave, at.AddSeconds(6), 10);
            Check(run.Next(view, at.AddSeconds(7)) is null);
            run.Next(View(list: true), at.AddSeconds(7));
            Check(run.Phase == RetainerRefreshPhase.Selecting && run.Target == 56 && run.Completed == 1);
        });
        test("Retainer refresh cancels safely on foreign selection session change unsafe context or timeout", () =>
        {
            var at = DateTimeOffset.UnixEpoch;
            foreach (var view in new[] { View(token: 56), View() with { Owner = 2 }, View() with { Safe = false } })
            {
                var run = new RetainerRefreshRun();
                run.Start(1, [55], at);
                run.Next(view, at.AddSeconds(1));
                Check(run.Phase == RetainerRefreshPhase.Failed);
                Check(run.Next(View(list: true), at.AddSeconds(2)) is null);
            }
            var timed = new RetainerRefreshRun();
            timed.Start(1, [55], at);
            timed.Next(View(), at.AddSeconds(30));
            Check(timed.FailureKey == "retainer.refresh.timeout");
            timed.Reset();
            timed.Start(1, [55], at);
            timed.Cancel();
            Check(timed.Phase == RetainerRefreshPhase.Cancelled && timed.Next(View(list: true), at.AddSeconds(1)) is null);
        });
        test("Retainer refresh needs actual cache writer completion and rejects failed writes", () =>
        {
            foreach (var failed in new[] { true, false })
            {
                var at = DateTimeOffset.UnixEpoch;
                var run = new RetainerRefreshRun();
                run.Start(1, [55], at);
                run.Sent(RetainerRefreshAction.Select, at, 0);
                run.Sent(RetainerRefreshAction.OpenInventory, at, 0);
                run.Next(View(inventory: true, token: 55), at.AddSeconds(1));
                run.Next(View(inventory: true, token: 55) with
                {
                    Receipt = new(55, 1, at.AddSeconds(2), true)
                }, at.AddSeconds(2));
                run.Sent(RetainerRefreshAction.CloseInventory, at.AddSeconds(3), 1);
                run.Sent(RetainerRefreshAction.Leave, at.AddSeconds(4), 1);
                run.Next(View(list: true), at.AddSeconds(5));
                Check(run.Phase == RetainerRefreshPhase.Saving);
                run.Next(View(list: true) with
                {
                    SavePending = true
                }, at.AddSeconds(6));
                Check(run.Active);
                run.Next(View(list: true) with
                {
                    SaveFailed = failed
                }, at.AddSeconds(7));
                Check(run.Phase == (failed ? RetainerRefreshPhase.Failed : RetainerRefreshPhase.Completed));
            }
        });
        test("Retainer withdrawal clamps quantities by remaining request stack and bag capacity with exact quality", () =>
        {
            var run = new RetainerWithdrawal([new(100, 10), new(100, 3, true)]);
            var nq = new ItemKey(100);
            var hq = new ItemKey(100, true);
            RetainerWithdrawalSlot[] slots = [new(hq, 10000, 0, 2), new(nq, 10000, 1, 50)];
            var bag = new Dictionary<ItemKey, long> { [nq] = 2, [hq] = 5 };
            var transfer = run.Prepare(slots, bag, _ => 8)!;
            Check(transfer.Source.Item == hq && transfer.Quantity == 2 && transfer.BagBefore == 5);
            Check(!run.Confirm(6, 1) && !run.Confirm(7, 1));
            Check(run.Remaining[hq] == 3 && run.Pending == transfer);
            Check(run.Confirm(7, 0) && run.Remaining[hq] == 1 && run.Retrieved == 2);
            transfer = run.Prepare(slots.Skip(1), bag, _ => 8)!;
            Check(transfer.Quantity == 8 && transfer.RetainerBefore == 50);
            Check(!run.Confirm(11, 41));
            Check(run.Confirm(10, 42) && run.Remaining[nq] == 2 && !run.Complete);
        });
        test("Retainer withdrawal never decrements requests for an unconfirmed or ambiguous transfer", () =>
        {
            var run = new RetainerWithdrawal([new(100, 3)]);
            var transfer = run.Prepare([new(new(100), 10000, 0, 3)], new Dictionary<ItemKey, long>(), _ => 99);
            Check(transfer is not null);
            Check(!run.Confirm(0, 3) && !run.Confirm(3, 3) && !run.Confirm(0, 0) && !run.Confirm(4, 0));
            Check(run.Remaining[new(100)] == 3 && run.Retrieved == 0);
            Check(run.Confirm(3, 0) && run.Complete && run.Retrieved == 3);
            Check(!run.Confirm(3, 0));
        });
        test("Retainer withdrawal input rejects unknown fields duplicates invalid ranges and excess entries", () =>
        {
            foreach (var json in new[] { "[]", "null", "[null]", "[{}]", "[{\"ItemId\":100,\"Quantity\":0}]",
                "[{\"ItemId\":100,\"Quantity\":1,\"QUANTITY\":2}]",
                "[{\"ItemId\":100,\"Quantity\":1,\"Wrong\":2}]",
                "[{\"ItemId\":100,\"Quantity\":1},{\"ItemId\":100,\"Quantity\":2}]" })
            {
                var rejected = false;
                try
                {
                    RetainerWithdrawal.Parse(json);
                }
                catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException) { rejected = true; }
                Check(rejected);
            }
            var valid = RetainerWithdrawal.Parse("[{\"itemId\":100,\"quantity\":1,\"hq\":true}]");
            Check(valid.Remaining[new(100, true)] == 1);
            Check(valid.Prepare([new(new(100, true), 10000, 0, 1)], new Dictionary<ItemKey, long>(), _ => 0) is null);
            var roundTrip = System.Text.Json.JsonSerializer.Serialize(new[] { new RetainerWithdrawalItem(100, 2, true) });
            Check(!roundTrip.Contains("Key") && RetainerWithdrawal.Parse(roundTrip).Remaining[new(100, true)] == 2);
            foreach (var size in new[] { 200, 201 })
            {
                var accepted = true;
                try
                {
                    _ = new RetainerWithdrawal(Enumerable.Range(100, size).Select(x => new RetainerWithdrawalItem((uint)x, 1)));
                }
                catch (ArgumentException) { accepted = false; }
                Check(accepted == (size == 200));
            }
        });
        test("Retainer withdrawal uses quantity dialog for crystals and partial stacks only", () =>
        {
            Check(new RetainerWithdrawalTransfer(new(new(2), 12001, 0, 10), 10, 0, 10).RequiresQuantityInput);
            Check(new RetainerWithdrawalTransfer(new(new(100), 10000, 0, 10), 3, 0, 10).RequiresQuantityInput);
            Check(!new RetainerWithdrawalTransfer(new(new(100), 10000, 0, 10), 10, 0, 10).RequiresQuantityInput);
            Check(!new RetainerWithdrawalTransfer(new(new(100), 10000, 0, 1), 1, 0, 1).RequiresQuantityInput);
        });
        test("Retainer dialogue advances only during menu transitions and respects action throttle", () =>
        {
            var at = DateTimeOffset.UnixEpoch;
            var run = new RetainerRefreshRun();
            run.Start(1, [55], at);
            var talk = View(token: 55) with
            {
                TalkOpen = true
            };
            Check(run.Next(talk, at.AddSeconds(1)) is null);
            run.Sent(RetainerRefreshAction.Select, at.AddSeconds(1), 0);
            Check(run.Next(talk, at.AddSeconds(2)) == RetainerRefreshAction.AdvanceTalk);
            run.Sent(RetainerRefreshAction.AdvanceTalk, at.AddSeconds(2), 0);
            Check(run.Next(talk, at.AddMilliseconds(2499)) is null);
            Check(run.Next(talk, at.AddMilliseconds(2500)) == RetainerRefreshAction.AdvanceTalk);
            run.Cancel();
            Check(run.Next(talk, at.AddSeconds(3)) is null);
        });
        test("Inventory production sampling obeys exact thirty second boundaries manual reset and brief gaps", () =>
        {
            var at = DateTimeOffset.UnixEpoch;
            var gate = new InventoryRefreshGate();
            gate.Take(at);
            gate.SetActivity(at, true);
            gate.Signal(at.AddSeconds(29));
            Check(!gate.Take(at.AddMilliseconds(29999)) && gate.Take(at.AddSeconds(30)));
            gate.SetActivity(at.AddSeconds(31), false);
            gate.SetActivity(at.AddSeconds(32), true);
            Check(gate.Take(at.AddSeconds(40), true));
            Check(!gate.Take(at.AddSeconds(60)) && !gate.Take(at.AddMilliseconds(69999)) && gate.Take(at.AddSeconds(70)));
            gate.Reset();
            Check(gate.NextActivityRefresh is null && !gate.Deferred);
        });
    }

    private static RetainerRefreshObservation View(bool list = false, bool menu = false, bool inventory = false, ulong token = 0)
        => new(1, true, list, menu, inventory, token, null, false, false);
}
