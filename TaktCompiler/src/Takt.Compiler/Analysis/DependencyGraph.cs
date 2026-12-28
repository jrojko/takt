using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;
using Takt.Compiler.Symbols;

namespace Takt.Compiler.Analysis;

public sealed record DependencyNode(string Id, string Kind, string Name, SourceSpan Source, int CallFrames = 0,
    string? InstanceId = null, string? InstancePath = null, string? Type = null, string? DeclarationId = null,
    bool Opaque = false, bool Template = false, string? TypeKind = null);

public sealed record DependencyEdge(string Id, string From, string To, string Kind, bool Synchronous, SourceSpan Source,
    bool Conditional = false, bool Possible = false, string? SiteId = null, int? Order = null);

public sealed record DependencyEntry(string NodeId, string Process, int Limit, int OuterFrames = 0, bool External = false);

public sealed record DependencyCycle(string Id, string[] NodeIds, string[] EdgeIds, bool Potential);

public sealed record DependencyDepth(string NodeId, int KnownFrames, bool Complete, int? Limit, string[] EdgeIds);

public sealed record DependencyDiagnostic(Diagnostic Diagnostic, string Classification, string[] EdgeIds, string? CycleId = null);

public sealed class DependencyGraph
{
    internal Dictionary<string, DependencyNode> NodesById { get; } = new(StringComparer.Ordinal);
    internal List<DependencyEdge> EdgeList { get; } = [];
    internal List<DependencyEntry> Entries { get; } = [];
    internal List<DependencyCycle> CycleList { get; } = [];
    internal List<DependencyDepth> DepthList { get; } = [];
    internal List<DependencyDiagnostic> Messages { get; } = [];
    internal Dictionary<string, int> Depths { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> IncompleteDepths { get; } = new(StringComparer.Ordinal);
    internal Dictionary<CallableSymbol, string> CallableDeclarations { get; } = [];

    public IEnumerable<DependencyNode> Nodes => NodesById.Values;
    public IReadOnlyList<DependencyEdge> Edges => EdgeList;
    public IReadOnlyList<DependencyEntry> EntryPoints => Entries;
    public IReadOnlyList<DependencyCycle> Cycles => CycleList;
    public IReadOnlyList<DependencyDepth> DepthResults => DepthList;
    public IReadOnlyList<DependencyDiagnostic> Diagnostics => Messages;
    public IReadOnlyDictionary<string, int> KnownDepths => Depths;
    public IReadOnlySet<string> UnboundedDepths => IncompleteDepths;
    public bool GeneratedEntriesAvailable { get; internal set; }
    public bool IsComplete => !Nodes.Any(n => n.Opaque) && !Entries.Any(entry => entry.External);

    internal void Connect(string from, string to, string kind, SourceSpan source, bool synchronous = true,
        bool conditional = false, bool possible = false, string? siteId = null, int? order = null)
    {
        EdgeList.Add(new($"edge:{EdgeList.Count}", from, to, kind, synchronous, source, conditional, possible, siteId, order));
    }
}
