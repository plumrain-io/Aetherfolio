using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

namespace Aetherfolio.Infrastructure
{
    public sealed partial class Workspace
    {
        public void SwitchOptimizationTagRoleForTests(string root, ulong owner, bool personalAvailable = true)
        {
            FlushOptimizationTags();
            ReleaseOptimizationTags();
            session.Observe(owner != 0, owner != 0, owner);
            PersonalScopeRevision++;
            partitions = new(root);
            Personal = owner == 0 || !personalAvailable ? new() : partitions.OpenCurrent(owner).Load().Data;
            CanSave = owner != 0 && personalAvailable;
            LoadOptimizationTags(owner);
        }

        public bool OptimizationTagsRetainStoreForTests => optimizationTagStore is not null;
        public void CaptureOptimizationTagsForTests() => CaptureOptimizationTags();
        public void ChangeOptimizationTagOwnerForTests(ulong owner) => session.Observe(owner != 0, owner != 0, owner);
        public void StopOptimizationTagTests() => background.Stop(TimeSpan.FromSeconds(2));
    }
}

static class OptimizationTagSelectionBoundaryTests
{
    private static void Check(bool value)
    {
        if (!value)
        {
            throw new Exception("Optimization tag selection boundary assertion failed.");
        }
    }

    private static void WithState(Action<Workspace, CharacterDataPartition, string> run)
    {
        var root = Path.Combine(Path.GetTempPath(), "af-optimization-tag-boundary-" + Guid.NewGuid().ToString("N"));
        var state = new Workspace();
        try
        {
            run(state, new(root), root);
        }
        finally
        {
            state.StopOptimizationTagTests();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    public static void Register(Action<string, Action> test)
    {
        test("Optimization tag restoration follows stable IDs after rename and drops deleted IDs without reading inventory", () =>
            WithState((state, parts, root) =>
            {
                var kept = Guid.NewGuid();
                var removed = Guid.NewGuid();
                parts.OpenCurrent(1).Save(new()
                {
                    TagDefinitions = [new(kept, "保留鱼王")]
                });
                parts.OpenOptimizationTags(1).Save(new HashSet<Guid> { kept, removed });
                state.SwitchOptimizationTagRoleForTests(root, 1);
                Check(state.OptimizationQuery.ExcludedTagIds!.SetEquals(new[] { kept }) && !state.OptimizationBusy);
                state.FlushOptimizationTags();
                Check(parts.OpenOptimizationTags(1).Load().TagIds.SetEquals(new[] { kept }));
                state.OptimizationQuery = state.OptimizationQuery with
                {
                    ExcludedTagIds = new HashSet<Guid>()
                };
                state.AnalyzeInventory();
                state.SwitchOptimizationTagRoleForTests(root, 1);
                Check(state.OptimizationQuery.ExcludedTagIds is null);
            }));

        test("Optimization tag edits are frozen and flush only to their owning role through switch and logout", () =>
            WithState((state, parts, root) =>
            {
                var first = Guid.NewGuid();
                var second = Guid.NewGuid();
                parts.OpenCurrent(1).Save(new()
                {
                    TagDefinitions = [new(first, "鱼王")]
                });
                parts.OpenCurrent(2).Save(new()
                {
                    TagDefinitions = [new(second, "绝版HQ")]
                });
                state.SwitchOptimizationTagRoleForTests(root, 1);
                var selected = new HashSet<Guid> { first };
                state.OptimizationQuery = new(ExcludedTagIds: selected);
                state.AnalyzeInventory();
                selected.Clear();
                state.SwitchOptimizationTagRoleForTests(root, 2);
                Check(state.OptimizationQuery.ExcludedTagIds is null
                    && parts.OpenOptimizationTags(1).Load().TagIds.Contains(first));
                state.OptimizationQuery = new(ExcludedTagIds: new HashSet<Guid> { second });
                state.AnalyzeInventory();
                state.SwitchOptimizationTagRoleForTests(root, 0);
                Check(!state.OptimizationTagsRetainStoreForTests && state.OptimizationQuery.ExcludedTagIds is null
                    && parts.OpenOptimizationTags(2).Load().TagIds.SetEquals(new[] { second }));
                state.SwitchOptimizationTagRoleForTests(root, 1);
                Check(state.OptimizationQuery.ExcludedTagIds!.SetEquals(new[] { first }));
            }));

        test("Optimization tags reject late edits from changed scope or owner before the role loader runs", () =>
            WithState((state, parts, root) =>
            {
                var id = Guid.NewGuid();
                parts.OpenCurrent(1).Save(new()
                {
                    TagDefinitions = [new(id, "保留")]
                });
                state.SwitchOptimizationTagRoleForTests(root, 1);
                state.OptimizationQuery = new(ExcludedTagIds: new HashSet<Guid> { id });
                state.AnalyzeInventory();
                state.OptimizationQuery = new();
                state.PersonalScopeRevision++;
                state.CaptureOptimizationTagsForTests();
                state.PersonalScopeRevision--;
                state.ChangeOptimizationTagOwnerForTests(2);
                state.CaptureOptimizationTagsForTests();
                state.FlushOptimizationTags();
                Check(parts.OpenOptimizationTags(1).Load().TagIds.Contains(id)
                    && parts.OpenOptimizationTags(2).Load().TagIds.Count == 0);
            }));

        test("Optimization tag future files do not block personal data or accept overwrites", () =>
            WithState((state, parts, root) =>
            {
                var id = Guid.NewGuid();
                parts.OpenCurrent(1).Save(new()
                {
                    TagDefinitions = [new(id, "保留")]
                });
                var store = parts.OpenOptimizationTags(1);
                store.Save(new HashSet<Guid> { id });
                var future = File.ReadAllText(store.FilePath).Replace("\"schemaVersion\":1", "\"schemaVersion\":2");
                File.WriteAllText(store.FilePath, future);
                state.SwitchOptimizationTagRoleForTests(root, 1);
                Check(!state.OptimizationTagsRetainStoreForTests && state.Personal.TagDefinitions.Single().Id == id);
                state.OptimizationQuery = new(ExcludedTagIds: new HashSet<Guid> { id });
                state.AnalyzeInventory();
                state.FlushOptimizationTags();
                Check(File.ReadAllText(store.FilePath) == future);
            }));

        test("Unavailable personal data cannot erase saved optimization tags and recovery restores the selection", () =>
            WithState((state, parts, root) =>
            {
                var id = Guid.NewGuid();
                var personal = parts.OpenCurrent(1);
                personal.Save(new()
                {
                    TagDefinitions = [new(id, "保留")]
                });
                var store = parts.OpenOptimizationTags(1);
                store.Save(new HashSet<Guid> { id });
                var original = File.ReadAllText(store.FilePath);

                state.SwitchOptimizationTagRoleForTests(root, 1, personalAvailable: false);
                Check(!state.CanSave && !state.OptimizationTagsRetainStoreForTests);
                state.AnalyzeInventory();
                state.FlushOptimizationTags();
                Check(File.ReadAllText(store.FilePath) == original);

                state.SwitchOptimizationTagRoleForTests(root, 1);
                Check(state.CanSave && state.OptimizationQuery.ExcludedTagIds!.SetEquals(new[] { id }));
            }));
    }
}
