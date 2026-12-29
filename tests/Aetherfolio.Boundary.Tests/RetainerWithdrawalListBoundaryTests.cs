using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public bool RetainerAutomationBusy
        {
            get; set;
        }
        public void SwitchWithdrawalListRoleForTests(string root, ulong owner)
        {
            ReleaseRetainerWithdrawalList();
            session.Observe(owner != 0, owner != 0, owner);
            PersonalScopeRevision++;
            partitions = new(root);
            CanSave = owner != 0;
            LoadRetainerWithdrawalList(owner);
        }
        public void StopWithdrawalListTests() => background.Stop(TimeSpan.FromSeconds(2));
    }
}

static class RetainerWithdrawalListBoundaryTests
{
    private static void Check(bool condition)
    {
        if (!condition)
            throw new Exception("Withdrawal list boundary assertion failed.");
    }

    private static void WithState(Action<Workspace, CharacterDataPartition, string> test)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-withdrawal-boundary-" + Guid.NewGuid().ToString("N"));
        var state = new Workspace();
        try
        {
            state.SwitchWithdrawalListRoleForTests(root, 1);
            test(state, new(root), root);
        }
        finally
        {
            state.StopWithdrawalListTests();
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    public static void Register(Action<string, Action> test)
    {
        test("Withdrawal list additions edits removal clear and reload use the actual Workspace save path", () => WithState((state, parts, root) =>
        {
            Check(state.AddRetainerWithdrawalItem(new(10), 2));
            Check(state.AddRetainerWithdrawalItem(new(10), 3));
            Check(state.AddRetainerWithdrawalItem(new(10, true), 4));
            Check(state.RetainerWithdrawalItems.SequenceEqual([new RetainerWithdrawalItem(10, 5), new(10, 4, true)]));
            Check(state.SetRetainerWithdrawalQuantity(new(10), 9));
            state.SwitchWithdrawalListRoleForTests(root, 2);
            Check(state.RetainerWithdrawalItems.Count == 0);
            Check(state.AddRetainerWithdrawalItem(new(20), 7));
            state.SwitchWithdrawalListRoleForTests(root, 1);
            Check(state.RetainerWithdrawalItems.Single(x => !x.Hq).Quantity == 9);
            Check(state.RemoveRetainerWithdrawalItem(new(10, true)));
            Check(state.SaveRetainerWithdrawalItems([]));
            Check(parts.OpenRetainerWithdrawalList(1).Load().Items.Count == 0);
            Check(parts.OpenRetainerWithdrawalList(2).Load().Items.Single().Quantity == 7);
        }));
        test("Withdrawal list invalid imports and blocked edits preserve published data and files", () => WithState((state, parts, root) =>
        {
            Check(state.AddRetainerWithdrawalItem(new(10), 3));
            var original = state.RetainerWithdrawalItems;
            var path = parts.OpenRetainerWithdrawalList(1).FilePath;
            var before = File.ReadAllText(path);
            Check(!state.SaveRetainerWithdrawalItems([new(999, 4)]));
            Check(state.RetainerWithdrawalListError is not null);
            Check(state.SaveRetainerWithdrawalItems(original) && state.RetainerWithdrawalListError is null);
            Check(!state.SaveRetainerWithdrawalItems([new(20, 4, true)]));
            Check(!state.SaveRetainerWithdrawalItems([new(10, 999999)], merge: true));
            state.RetainerAutomationBusy = true;
            Check(!state.SaveRetainerWithdrawalItems([]));
            state.RetainerAutomationBusy = false;
            Check(ReferenceEquals(original, state.RetainerWithdrawalItems) && File.ReadAllText(path) == before);
            using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Check(!state.SetRetainerWithdrawalQuantity(new(10), 4));
            Check(ReferenceEquals(original, state.RetainerWithdrawalItems) && File.ReadAllText(path) == before);
            Check(state.SetRetainerWithdrawalQuantity(new(10), 4));
            state.SwitchWithdrawalListRoleForTests(root, 0);
            Check(state.RetainerWithdrawalItems.Count == 0 && !state.CanEditRetainerWithdrawalList);
        }));
        test("Withdrawal list future data cannot be replaced after a failed load", () => WithState((state, parts, root) =>
        {
            Check(state.AddRetainerWithdrawalItem(new(10), 3));
            var path = parts.OpenRetainerWithdrawalList(1).FilePath;
            var future = File.ReadAllText(path).Replace("\"schemaVersion\":1", "\"schemaVersion\":99");
            File.WriteAllText(path, future);
            state.SwitchWithdrawalListRoleForTests(root, 1);
            Check(state.RetainerWithdrawalListError is not null && !state.CanEditRetainerWithdrawalList);
            Check(!state.AddRetainerWithdrawalItem(new(10)) && File.ReadAllText(path) == future);
        }));
    }
}
