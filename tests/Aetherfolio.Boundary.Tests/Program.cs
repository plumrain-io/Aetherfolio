using Aetherfolio.Infrastructure;
using Aetherfolio.UI;

var tests = new List<(string Name, Action Run)>();
InventoryExportBoundaryTests.Register((name, run) => tests.Add((name, run)));
CraftingListBoundaryTests.Register((name, run) => tests.Add((name, run)));
RetainerWithdrawalListBoundaryTests.Register((name, run) => tests.Add((name, run)));
ItemContextMenuTests.Register((name, run) => tests.Add((name, run)));
VendorLocationRowsTests.Register((name, run) => tests.Add((name, run)));
RelatedRecipeBoundaryTests.Register((name, run) => tests.Add((name, run)));
RecipeOutputLookupTests.Register((name, run) => tests.Add((name, run)));
RecipeProgressBoundaryTests.Register((name, run) => tests.Add((name, run)));
RetainerSourceTests.Register((name, run) => tests.Add((name, run)));
RetainerMarketSourceTests.Register((name, run) => tests.Add((name, run)));
RetainerEquipmentSourceTests.Register((name, run) => tests.Add((name, run)));
FloatingLauncherTests.Register((name, run) => tests.Add((name, run)));
SaddlebagSourceTests.Register((name, run) => tests.Add((name, run)));
CharacterInventorySourceTests.Register((name, run) => tests.Add((name, run)));
CacheMaintenanceTests.Register((name, run) => tests.Add((name, run)));
ShortcutCommandTests.Register((name, run) => tests.Add((name, run)));
IntegerRangeDraftTests.Register((name, run) => tests.Add((name, run)));
void Test(string name, Action run) => tests.Add((name, run));
void True(bool condition)
{
    if (!condition)
        throw new Exception("Expected true.");
}
void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
        throw new Exception($"Expected {expected}; actual {actual}.");
}

Test("Successful operation runs once without reporting or recovery", () =>
{
    var calls = 0;
    True(ExceptionBoundary.Run("operation.success", () => calls++, (_, _) => throw new Exception("Must not report"), () => throw new Exception("Must not recover")));
    Equal(1, calls);
});
Test("Operation failure reports original exception and runs recovery", () =>
{
    var original = new InvalidOperationException("sink decides whether this message is logged");
    Exception? reported = null;
    string? operation = null;
    var recoveryCalls = 0;
    True(!ExceptionBoundary.Run("operation.failure", () => throw original, (name, exception) =>
{
    operation = name;
    reported = exception;
}, () => recoveryCalls++));
    True(ReferenceEquals(original, reported));
    Equal("operation.failure", operation);
    Equal(1, recoveryCalls);
});
Test("Logger failure cannot prevent recovery or escape", () =>
{
    var reports = 0;
    var recoveryCalls = 0;
    True(!ExceptionBoundary.Run("logger.failure", () => throw new Exception("operation"), (_, _) =>
{
    reports++;
    throw new Exception("logger");
}, () => recoveryCalls++));
    Equal(1, reports);
    Equal(1, recoveryCalls);
});
Test("Recovery failure is independently reported without escaping", () =>
{
    var reports = new List<string>();
    True(!ExceptionBoundary.Run("recovery.failure", () => throw new Exception("operation"), (name, _) => reports.Add(name), () => throw new Exception("recovery")));
    True(reports.SequenceEqual(["recovery.failure", "recovery.failure.onFailure"]));
});
Test("Both logger and recovery may fail without recursive retries", () =>
{
    var reports = 0;
    var recoveryCalls = 0;
    True(!ExceptionBoundary.Run("all.fail", () => throw new Exception("operation"), (_, _) =>
{
    reports++;
    throw new Exception("logger");
}, () =>
{
    recoveryCalls++;
    throw new Exception("recovery");
}));
    Equal(2, reports);
    Equal(1, recoveryCalls);
});
Test("Independent cleanup operation still runs after previous operation fails", () =>
{
    var completed = false;
    True(!ExceptionBoundary.Run("cleanup.first", () => throw new Exception("first cleanup"), (_, _) => { }));
    True(ExceptionBoundary.Run("cleanup.second", () => completed = true, (_, _) => { }));
    True(completed);
});
Test("Drawing circuit closes failed window only once and allows explicit retry", () =>
{
    var breaker = new ExceptionCircuitBreaker();
    var draws = 0;
    var closes = 0;
    var reports = 0;
    Action draw = () =>
{
    draws++;
    throw new Exception("draw failure");
};
    Action close = () => closes++;
    True(!breaker.Run("ui.draw", draw, (_, _) => reports++, close));
    True(breaker.IsOpen);
    True(!breaker.Run("ui.draw", draw, (_, _) => reports++, close));
    Equal(1, draws);
    Equal(1, closes);
    Equal(1, reports);
    breaker.Reset();
    True(breaker.Run("ui.draw", () => draws++, (_, _) => reports++, close));
    True(!breaker.IsOpen);
    Equal(2, draws);
    Equal(1, closes);
});
Test("Circuit is already open when reporting attempts reentrant drawing", () =>
{
    var breaker = new ExceptionCircuitBreaker();
    var nestedDraws = 0;
    var closes = 0;
    True(!breaker.Run("ui.draw", () => throw new Exception("draw failure"), (_, _) =>
    {
        True(breaker.IsOpen);
        True(!breaker.Run("ui.draw.reentrant", () => nestedDraws++, (_, _) => { }, () => closes++));
    }, () => closes++));
    Equal(0, nestedDraws);
    Equal(1, closes);
});
Test("Faulted logger and close callback cannot reset a drawing circuit", () =>
{
    var breaker = new ExceptionCircuitBreaker();
    var closes = 0;
    True(!breaker.Run("ui.draw", () => throw new Exception("draw failure"), (_, _) => throw new Exception("logger"), () =>
{
    closes++;
    throw new Exception("close");
}));
    True(breaker.IsOpen);
    True(!breaker.Run("ui.draw", () => throw new Exception("must not run"), (_, _) => { }, () => closes++));
    Equal(1, closes);
});

Test("Policy quantity retains exact Int64 values beyond Int32", () =>
{
    foreach (var expected in new long[] { 0, 2147483648L, long.MaxValue })
    {
        True(PolicyQuantityInput.TryParse(" " + expected.ToString(System.Globalization.CultureInfo.InvariantCulture) + " ", out var actual));
        Equal(expected, actual);
    }
});
Test("Policy quantity rejects invalid input and overflow", () =>
{
    foreach (var invalid in new[] { "", " ", "-1", "1.5", "1e3", "9223372036854775808", "2,000" })
        True(!PolicyQuantityInput.TryParse(invalid, out _));
});

Test("Policy quantity editing uses a game-sized limit and preserves only unchanged oversized legacy values", () =>
{
    True(PolicyQuantityInput.TryParseEdit("999999999", null, out var maximum));
    Equal(Aetherfolio.Core.UserInputLimits.InventoryQuantity, maximum);
    True(!PolicyQuantityInput.TryParseEdit("1000000000", null, out _));
    True(PolicyQuantityInput.TryParseEdit(long.MaxValue.ToString(), long.MaxValue, out var legacy));
    Equal(long.MaxValue, legacy);
    True(!PolicyQuantityInput.TryParseEdit("9223372036854775806", long.MaxValue, out _));
    True(PolicyQuantityInput.TryParseEdit("100", long.MaxValue, out var reduced));
    Equal(100L, reduced);
});

ItemWorkspaceTests.Register(Test);
ItemNamesWorkspaceTests.Register(Test);
ItemDetailNavigationTests.Register(Test);
ItemDetailPresentationBoundaryTests.Register(Test);
ItemWindowCoordinatorTests.Register(Test);
WorkspaceNavigationTests.Register(Test);
ItemViewStateBoundaryTests.Register(Test);
NotebookViewStateBoundaryTests.Register(Test);
NotebookViewUiTests.Register(Test);
NotebookSelectionTests.Register(Test);
ItemSearchSubmissionTests.Register(Test);
OwnedSearchTests.Register(Test);
StoragePositionGridTests.Register(Test);
StorageIllustrativeGridTests.Register(Test);
StorageMatchNavigatorTests.Register(Test);
JobFilterSelectionTests.Register(Test);
DataPickerSelectionTests.Register(Test);
RecipeTreeModelTests.Register(Test);
ItemQueryDraftTests.Register(Test);
BackgroundWorkTests.Register(Test);
RefreshableSnapshotSlotTests.Register(Test);
TooltipLayoutTests.Register(Test);
InventoryOptimizationBoundaryTests.Register(Test);
OptimizationTagSelectionBoundaryTests.Register(Test);
ItemBatchChecklistBoundaryTests.Register(Test);
ItemTagBoundaryTests.Register(Test);
ItemDescriptionBoundaryTests.Register(Test);
PlanningSelectionBoundaryTests.Register(Test);
PluginPreferencesTests.Register(Test);
MaterialSourceTextTests.Register(Test);
AchievementBoundaryTests.Register(Test);
AchievementRequestTests.Register(Test);
AchievementTransitionTests.Register(Test);
NotebookBoundaryTests.Register(Test);

Test("Item link retains clicked HQ identity when the selection changes before Framework", () =>
{
    var state = new Workspace();
    state.RequestItemLink(new(10, true));
    state.Query = "20";
    state.Search();
    state.Pump();
    state.TickLinks();
    state.TickLinks();
    True(state.PrintedLinks.SequenceEqual([new Aetherfolio.Core.ItemKey(10, true)]));
    Equal("info.linkPrinted", state.NoticeKey);
});
Test("Item links discard old scope, logout, pause, and unload requests", () =>
{
    foreach (var mode in new[] { "scope", "logout", "pause", "dispose", "compatibility" })
    {
        var state = new Workspace();
        state.RequestItemLink(new(10));
        if (mode == "scope")
            state.PersonalScopeRevision++;
        if (mode == "logout")
            state.LogoutForLinks();
        if (mode == "pause")
            state.StopForLinks(false);
        if (mode == "dispose")
            state.StopForLinks(true);
        if (mode == "compatibility")
            state.Game.IsCompatible = false;
        state.TickLinks();
        True(state.PrintedLinks.Count == 0);
    }
});
Test("Item link rejects missing definitions and impossible HQ without emitting", () =>
{
    foreach (var key in new[] { new Aetherfolio.Core.ItemKey(0), new(999), new(20, true) })
    {
        var state = new Workspace();
        state.RequestItemLink(key);
        state.TickLinks();
        True(state.PrintedLinks.Count == 0);
        Equal("info.linkUnavailable", state.NoticeKey);
    }
});
Test("Item link sink failure stays local and an explicit retry succeeds", () =>
{
    var state = new Workspace { ThrowOnPrint = true };
    state.RequestItemLink(new(10));
    state.TickLinks();
    Equal("info.linkUnavailable", state.NoticeKey);
    True(state.Trace.Events.Contains("items.link.print"));
    state.ThrowOnPrint = false;
    state.TickLinks();
    True(state.PrintedLinks.Count == 0);
    state.RequestItemLink(new(20));
    state.TickLinks();
    True(state.PrintedLinks.SequenceEqual([new Aetherfolio.Core.ItemKey(20)]));
});

var failures = 0;
foreach (var test in tests)
{
    try
    {
        test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception exception)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {test.Name}: {exception}");
    }
}
Console.WriteLine($"{tests.Count - failures}/{tests.Count} passed.");
return failures == 0 ? 0 : 1;
