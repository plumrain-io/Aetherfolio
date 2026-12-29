using Aetherfolio.Core;

namespace Aetherfolio.Game;

/// <summary>单个NPC的静态入口图；只保存托管键/条件引用，读取结束即释放。</summary>
internal sealed class VendorEntryGraph<T> where T : notnull
{
    internal const int MaximumNodes = 256;
    internal const int MaximumEdges = 2048;
    internal const int MaximumVisits = 2048;
    private readonly Dictionary<T, Node> nodes = [];
    private int edgeCount;
    private bool incomplete;

    private sealed class Node
    {
        public bool Root;
        public VendorConditionReference? Requirement;
        public List<T> Targets { get; } = [];
    }

    // 返回新节点才排队；已知节点仍记录新边，避免第一次访问决定全部入口条件。
    public bool AddRoot(T key)
    {
        var added = AddNode(key);
        if (nodes.TryGetValue(key, out var node))
            node.Root = true;
        return added;
    }

    public bool AddLink(T source, T target)
    {
        if (!nodes.TryGetValue(source, out var parent))
            throw new InvalidOperationException("Missing vendor entry source.");
        if (parent.Targets.Contains(target))
            return false;
        if (edgeCount == MaximumEdges)
        {
            incomplete = true;
            return false;
        }
        var added = AddNode(target);
        if (!nodes.ContainsKey(target))
            return false;
        parent.Targets.Add(target);
        edgeCount++;
        return added;
    }

    public void SetQuest(T key, VendorConditionReference? quest) => SetRequirement(key, quest);

    public void SetRequirement(T key, VendorConditionReference? requirement)
    {
        if (requirement is not null && (requirement.Kind is not (VendorConditionKind.EntryQuest or VendorConditionKind.ClassJobCategory)
            || requirement.Id == 0 || requirement.Name is null))
            throw new InvalidDataException("Invalid vendor entry requirement.");
        nodes[key].Requirement = requirement;
    }

    private bool AddNode(T key)
    {
        if (nodes.ContainsKey(key))
            return false;
        if (nodes.Count == MaximumNodes)
        {
            incomplete = true;
            return false;
        }
        nodes.Add(key, new());
        return true;
    }

    public IReadOnlyDictionary<T, VendorEntryRoutes> Resolve(CancellationToken cancellationToken)
    {
        var paths = new Dictionary<T, List<VendorEntryPath>>();
        var ancestors = new HashSet<T>();
        var requirements = new List<VendorConditionReference>(VendorEntryPath.MaximumRequirements);
        var visits = 0;
        foreach (var root in nodes.Where(x => x.Value.Root))
        {
            if (visits == MaximumVisits)
            {
                incomplete = true;
                break;
            }
            Visit(root.Key);
        }
        // 所有结果带同一保守缺失标记；截断不能悄悄变成“无条件”。
        return nodes.Keys.ToDictionary(key => key, key =>
            !incomplete && paths.TryGetValue(key, out var empty) && empty.All(x => x.Requirements.Count == 0)
                ? VendorEntryRoutes.Empty
                : new VendorEntryRoutes(paths.TryGetValue(key, out var found) ? found.AsReadOnly() : [], incomplete));

        void Visit(T key)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ancestors.Contains(key))
                return; // 回到祖先的循环不构成新的入口。
            if (visits == MaximumVisits)
            {
                incomplete = true;
                return;
            }
            visits++;
            var node = nodes[key];
            var appended = node.Requirement is { } requirement && !requirements.Contains(requirement);
            if (appended)
            {
                if (requirements.Count == VendorEntryPath.MaximumRequirements)
                {
                    incomplete = true;
                    return;
                }
                requirements.Add(node.Requirement!);
            }
            ancestors.Add(key);
            if (!paths.TryGetValue(key, out var routes))
                paths[key] = routes = [];
            if (!routes.Any(path => path.Requirements.Count == requirements.Count && path.Requirements.All(requirements.Contains)))
            {
                if (routes.Count < VendorEntryRoutes.MaximumPaths)
                    routes.Add(new(Array.AsReadOnly(requirements.OrderBy(x => x.Kind).ThenBy(x => x.Id).ToArray())));
                else
                    incomplete = true;
            }
            foreach (var target in node.Targets)
            {
                Visit(target);
                if (visits == MaximumVisits)
                {
                    incomplete = true;
                    break;
                }
            }
            ancestors.Remove(key);
            if (appended)
                requirements.RemoveAt(requirements.Count - 1);
        }
    }
}
