namespace Takt.Compiler.Analysis;

internal static class DependencyAnalysis
{
    public static void Run(DependencyGraph graph, CompilationOptions options, IReadOnlyDictionary<string, string>? display = null,
        IReadOnlySet<string>? ownCalls = null)
    {
        graph.CycleList.Clear();
        graph.DepthList.Clear();
        graph.Messages.Clear();
        graph.Depths.Clear();
        graph.IncompleteDepths.Clear();
        var outgoing = graph.Nodes.ToDictionary(node => node.Id, _ => new List<DependencyEdge>(), StringComparer.Ordinal);
        var incoming = graph.Nodes.ToDictionary(node => node.Id, _ => new List<DependencyEdge>(), StringComparer.Ordinal);
        foreach (var edge in graph.Edges.Where(edge => edge.Synchronous))
        {
            outgoing[edge.From].Add(edge);
            incoming[edge.To].Add(edge);
            if (graph.NodesById[edge.To].Opaque)
                graph.Messages.Add(new(SemanticErrors.DependencyOpaque.Create(edge.Source, graph.NodesById[edge.To].Name),
                    "incomplete", [edge.Id]));
        }

        var finished = new List<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in outgoing.Keys)
        {
            if (!visited.Add(root)) continue;
            var stack = new Stack<(string Node, int Next)>();
            stack.Push((root, 0));
            while (stack.TryPop(out var step))
            {
                var edges = outgoing[step.Node];
                if (step.Next == edges.Count)
                {
                    finished.Add(step.Node);
                    continue;
                }
                stack.Push((step.Node, step.Next + 1));
                var target = edges[step.Next].To;
                if (visited.Add(target)) stack.Push((target, 0));
            }
        }

        var reported = new Dictionary<(Takt.Syntax.Text.SourceSpan, string), Takt.Syntax.Diagnostics.Diagnostic>();
        visited.Clear();
        for (var i = finished.Count - 1; i >= 0; i--)
        {
            var root = finished[i];
            if (!visited.Add(root)) continue;
            var component = new HashSet<string>(StringComparer.Ordinal) { root };
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.TryPop(out var node))
                foreach (var edge in incoming[node])
                    if (visited.Add(edge.From))
                    {
                        component.Add(edge.From);
                        stack.Push(edge.From);
                    }

            var first = outgoing[root].FirstOrDefault(edge => component.Contains(edge.To));
            if (first is null) continue;

            var chain = new List<DependencyEdge>();
            var previous = new Dictionary<string, DependencyEdge>(StringComparer.Ordinal);
            var queue = new Queue<string>();
            queue.Enqueue(first.To);
            previous.Add(first.To, first);
            while (!previous.ContainsKey(root) && queue.TryDequeue(out var node))
                foreach (var edge in outgoing[node])
                    if (component.Contains(edge.To) && previous.TryAdd(edge.To, edge)) queue.Enqueue(edge.To);
            for (var node = root; node != first.To; node = previous[node].From)
                chain.Add(previous[node]);
            chain.Add(first);
            chain.Reverse();
            var path = chain.Select(edge => edge.Id).ToArray();
            var potential = chain.Any(edge => edge.Conditional || edge.Possible);
            var cycle = new DependencyCycle("cycle:" + root, [.. component], path, potential);
            graph.CycleList.Add(cycle);
            // The same cycle in several instances is one error, described by the first of them.
            var key = (chain[^1].Source, Describe(root, chain));
            if (!reported.TryGetValue(key, out var diagnostic))
                reported[key] = diagnostic = SemanticErrors.Recursion.Create(key.Source, key.Item2 + Instances(root, chain) +
                    (potential ? " (potential synchronous cycle)" : ""));
            graph.Messages.Add(new(diagnostic, potential ? "potentialCycle" : "cycle", path, cycle.Id));
        }

        // The reverse topological walk computes finite suffixes and leaves nodes reaching a cycle unresolved.
        var remaining = outgoing.ToDictionary(item => item.Key, item => item.Value.Count, StringComparer.Ordinal);
        var ready = new Queue<string>(remaining.Where(item => item.Value == 0).Select(item => item.Key));
        var deepest = new Dictionary<string, DependencyEdge>(StringComparer.Ordinal);
        while (ready.TryDequeue(out var node))
        {
            var info = graph.NodesById[node];
            var best = outgoing[node].MaxBy(edge => graph.Depths[edge.To]);
            graph.Depths[node] = info.CallFrames + (best is null ? 0 : graph.Depths[best.To]);
            if (best is not null) deepest.Add(node, best);
            if (info.Opaque || outgoing[node].Any(edge => graph.IncompleteDepths.Contains(edge.To)))
                graph.IncompleteDepths.Add(node);
            foreach (var edge in incoming[node])
                if (--remaining[edge.From] == 0) ready.Enqueue(edge.From);
        }

        foreach (var entry in graph.EntryPoints)
        {
            if (!graph.Depths.TryGetValue(entry.NodeId, out var known)) continue;
            var chain = new List<DependencyEdge>();
            for (var node = entry.NodeId; deepest.TryGetValue(node, out var edge); node = edge.To) chain.Add(edge);
            var depth = known + entry.OuterFrames;
            var complete = !entry.External && !graph.IncompleteDepths.Contains(entry.NodeId);
            var path = chain.Select(edge => edge.Id).ToArray();
            var source = graph.NodesById[entry.NodeId].Source;
            graph.DepthList.Add(new(entry.NodeId, depth, complete, entry.Limit, path));
            if (depth > entry.Limit)
            {
                var prefix = entry.Process == "P 0" ? "" : entry.Process + " -> ";
                graph.Messages.Add(new(SemanticErrors.CallDepth.Create(source, depth, entry.Limit, options.Target,
                    prefix + Describe(entry.NodeId, chain)), "depthLimit", path));
            }
            else if (entry.External && depth + 2 > entry.Limit)
                graph.Messages.Add(new(SemanticErrors.CallDepthFromSt.Create(source, graph.NodesById[entry.NodeId].Type!,
                    depth, entry.Limit, options.Target), "incomplete", path));
            else if (depth + 2 > entry.Limit && chain.Any(edge => graph.NodesById[edge.To].Opaque))
                graph.Messages.Add(new(SemanticErrors.CallDepthUnknown.Create(source, depth), "incomplete", path));
        }

        string Label(string id)
        {
            var node = graph.NodesById[id];
            return display?.GetValueOrDefault(id) ?? (node.Type is null ? node.Name : $"{node.Type}.{node.Name}");
        }

        // Which instances close the cycle. A method calling its own instance needs no reference, so its name says it all.
        string Instances(string root, List<DependencyEdge> chain)
        {
            if (chain.All(edge => edge.SiteId is { } site && ownCalls?.Contains(site) is true)) return "";
            var nodes = chain.Select(edge => graph.NodesById[edge.To]).Prepend(graph.NodesById[root]).ToList();
            if (nodes.Any(node => node.Template) || nodes.All(node => node.InstancePath is null)) return "";
            return ", through instances " + string.Join(" -> ",
                nodes.Select(node => node.InstancePath is null ? node.Name : $"{node.InstancePath}.{node.Name.Replace("<get>.", "", StringComparison.Ordinal)}"));
        }

        string Describe(string root, IEnumerable<DependencyEdge> chain) =>
            string.Join(" -> ", new[] { Label(root) }.Concat(chain.Select(edge =>
            {
                var name = Label(edge.To);
                return edge.Kind is "emit" or "handler" ? $"{edge.Kind} {name}" : name;
            })));
    }
}
