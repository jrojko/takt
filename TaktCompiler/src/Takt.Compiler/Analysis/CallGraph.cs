using Takt.Compiler.Symbols;
using Takt.Syntax.Text;

namespace Takt.Compiler.Analysis;

/// <summary>Type-level projection retained for consumers of the original compiler API.</summary>
public sealed class CallGraph
{
    private readonly Dictionary<Symbol, List<(Symbol Callee, SourceSpan Site)>> _edges = new(ReferenceEqualityComparer.Instance);

    public CallGraph() { }

    internal CallGraph(IEnumerable<DependencySite> sites, IReadOnlyList<ComponentTypeSymbol> types)
    {
        foreach (var site in sites)
        {
            if (site.Callee is PortSymbol input)
            {
                foreach (var getter in input.PossibleInputGetters) AddEdge(site.Caller, getter, site.Source);
                continue;
            }
            if (site.Callee is EventSymbol evt)
            {
                foreach (var (_, handler, _) in evt.Subscriptions) AddEdge(site.Caller, handler, site.Source);
                continue;
            }
            AddEdge(site.Caller, site.Callee, site.Source);
            if (site.Callee is MethodSymbol { Owner: InterfaceSymbol iface } method)
                foreach (var type in types.Where(type => type.Interfaces.Contains(iface)))
                    if (type.LookupMember(method.Name) is MethodSymbol target)
                        AddEdge(site.Caller, target, site.Source);
        }
    }

    public void AddEdge(Symbol caller, Symbol callee, SourceSpan site)
    {
        if (!_edges.TryGetValue(caller, out var list))
        {
            _edges[caller] = list = [];
        }

        if (!list.Any(e => ReferenceEquals(e.Callee, callee)))
        {
            list.Add((callee, site));
        }
    }

    public IReadOnlyList<(Symbol Callee, SourceSpan Site)> Callees(Symbol caller) =>
        _edges.TryGetValue(caller, out var list) ? list : (IReadOnlyList<(Symbol, SourceSpan)>)[];

    /// <summary>
    /// Callables lying on a cycle of this type-level graph. The recursion check works on instances, so a cycle here
    /// means that one method can be active twice at once in different instances (R3-02), e.g. through a cascade of
    /// events between instances of one type. Such a method must not keep its parameters in the shared static block.
    /// </summary>
    public HashSet<Symbol> Reentrant()
    {
        var result = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
        foreach (var start in _edges.Keys)
        {
            var seen = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
            var stack = new Stack<Symbol>(Callees(start).Select(e => e.Callee));
            while (stack.TryPop(out var node))
            {
                if (ReferenceEquals(node, start))
                {
                    result.Add(start);
                    break;
                }

                if (!seen.Add(node)) continue;
                foreach (var (callee, _) in Callees(node)) stack.Push(callee);
            }
        }

        return result;
    }

    /// <summary>Elementary cycles found by DFS (each reported once, starting from its first node in root order).</summary>
    public List<(List<Symbol> Path, SourceSpan Site)> FindCycles(IEnumerable<Symbol> roots)
    {
        var cycles = new List<(List<Symbol>, SourceSpan)>();
        var state = new Dictionary<Symbol, int>(ReferenceEqualityComparer.Instance); // 1 = on stack, 2 = done
        var stack = new List<Symbol>();
        var reported = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);

        void Visit(Symbol node)
        {
            state[node] = 1;
            stack.Add(node);
            foreach (var (callee, site) in Callees(node))
            {
                if (state.TryGetValue(callee, out var s))
                {
                    if (s == 1 && reported.Add(callee))
                    {
                        var start = stack.IndexOf(callee);
                        var path = stack.Skip(start).Append(callee).ToList();
                        cycles.Add((path, site));
                    }

                    continue;
                }

                Visit(callee);
            }

            stack.RemoveAt(stack.Count - 1);
            state[node] = 2;
        }

        foreach (var root in roots)
        {
            if (!state.ContainsKey(root))
            {
                Visit(root);
            }
        }

        return cycles;
    }

    /// <summary>Longest call chain starting at the root (root counts as 1). Assumes no cycles.</summary>
    public (int Depth, List<Symbol> Path) LongestPath(Symbol root)
    {
        var memo = new Dictionary<Symbol, (int, List<Symbol>)>(ReferenceEqualityComparer.Instance);

        (int, List<Symbol>) Walk(Symbol node, HashSet<Symbol> visiting)
        {
            if (memo.TryGetValue(node, out var cached)) return cached;
            if (!visiting.Add(node)) return (0, []); // cycle guard (cycles are reported separately)

            var best = (Depth: 1, Path: new List<Symbol> { node });
            foreach (var (callee, _) in Callees(node))
            {
                var (d, p) = Walk(callee, visiting);
                if (d + 1 > best.Depth)
                {
                    best = (d + 1, [node, .. p]);
                }
            }

            visiting.Remove(node);
            memo[node] = best;
            return best;
        }

        return Walk(root, new HashSet<Symbol>(ReferenceEqualityComparer.Instance));
    }
}
