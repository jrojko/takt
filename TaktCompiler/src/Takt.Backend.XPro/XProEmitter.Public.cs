using System.Text;
using Takt.Compiler.Exports;
using Takt.Compiler.IR;
using Takt.Syntax.Text;

namespace Takt.Backend.XPro;

/// <summary>
/// PUBLIC mirror (stage F, D-034, experiment X7). xPRO can only publish whole <c>#reg</c> variables, upper-cases their
/// names and has no PUBLIC_API; the ST compiler can mark single structure members with <c>{PUBLIC}</c> and
/// <c>{PUBLIC_API}</c> and keeps the case. Published variables therefore live in ST structures that mirror their
/// instance paths (<c>House.office.state</c>); the generated xPRO binds the references of the instances to these
/// cells before the first cycle and accesses them as <c>House~office~state</c>.
/// </summary>
public sealed partial class XProEmitter
{
    private readonly StringBuilder _pub = new();

    /// <summary>Published build number (D-039): Home Assistant reads it through .pub and compares it with entities.json.</summary>
    public const string RevisionSymbol = "TaktRevision";

    private sealed class MirrorNode(string name)
    {
        public string Name { get; } = name;

        public List<MirrorNode> Children { get; } = [];

        public int? ArrayLength { get; set; }

        public IrPublicCell? Leaf { get; set; }

        public string? TypeName { get; set; }

        /// <summary>D-074: the whole structure is an output (every member published, none an input): <c>{PUBLIC_OUT}</c> stands on the root.</summary>
        public bool RootOut { get; set; }

        /// <summary>The members of a structure with <see cref="RootOut"/> carry no directive of their own.</summary>
        public bool Suppress { get; set; }

        public MirrorNode Child(string name)
        {
            var c = Children.FirstOrDefault(c => c.Name == name);
            if (c is null)
            {
                c = new MirrorNode(name);
                Children.Add(c);
            }

            return c;
        }
    }

    /// <summary>xPRO operand of a mirror cell: <c>House~lights[1]~state</c>.</summary>
    internal static string PublicOperand(IEnumerable<PathSegment> path) =>
        string.Join("~", path.Select(s => s.Index is { } i ? $"{s.Name}[{Num(i)}]" : s.Name));

    private MirrorNode? _mirrorRoots;

    private void EmitPublicMirror()
    {
        var cells = _m.Publics.IsDefault ? [] : _m.Publics;
        if (cells.Length == 0 && _options.Revision is null) return;

        // Tree of the paths; elements of an instance array share one element structure.
        var roots = new MirrorNode("<root>");
        foreach (var cell in cells)
        {
            var node = roots;
            foreach (var segment in cell.Path)
            {
                node = node.Child(segment.Name);
                if (segment.Index is { } i) node.ArrayLength = Math.Max(node.ArrayLength ?? 0, i + 1);
            }

            if (node.Leaf is { } other && (other.Public != cell.Public || other.Api != cell.Api || other.Out != cell.Out || other.Type != cell.Type))
            {
                Error(NotSupported, cell.Location, $"published elements of '{PublicExports.Format(cell.Path)}' that differ between array elements");
            }

            node.Leaf ??= cell;
            if (cell.Public || cell.Api) node.Leaf = cell; // a published element wins over an unpublished one (reported above)
        }

        foreach (var root in roots.Children)
        {
            if (_names.PublicRootTaken(root.Name))
            {
                Error(NotSupported, Location(root), $"the PUBLIC name '{root.Name}', which is already used by the IEC side");
            }
        }

        // A published struct that is an output as a whole gets {PUBLIC_OUT} on its root, as an ST variable of a struct type does:
        // Mosaic then lists the members as PUB_INOUT with the direction in .pux (D-058), not as PUB_OUT members.
        static bool AllOut(MirrorNode n) => n.Leaf is { } l ? l is { Public: true, Out: true, Api: false } : n.Children.All(AllOut);
        static void Suppress(MirrorNode n)
        {
            n.Suppress = true;
            foreach (var c in n.Children) Suppress(c);
        }

        foreach (var root in roots.Children.Where(r => r.Leaf is null && AllOut(r)))
        {
            root.RootOut = true;
            foreach (var c in root.Children) Suppress(c);
        }

        var types = new List<MirrorNode>();
        var shared = new Dictionary<string, string>(StringComparer.Ordinal);
        void Name(MirrorNode n, string path)
        {
            foreach (var c in n.Children)
            {
                CheckStIdentifier(c.Name, Location(c));
                var childPath = path.Length == 0 ? c.Name : $"{path}_{c.Name}";
                Name(c, childPath);
                if (c.Leaf is null)
                {
                    // D-074: structures with the same members (elements of a published array, equal structs) share one ST type
                    var layout = string.Join("|", c.Children.Select(Member));
                    if (shared.TryGetValue(layout, out var existing))
                    {
                        c.TypeName = existing;
                        continue;
                    }

                    c.TypeName = _names.PublicType(childPath);
                    shared[layout] = c.TypeName;
                    types.Add(c);   // children first: an ST type is declared before its use
                }
            }
        }

        PlanExportHeaders(roots);   // D-089: lengths of the segments, before the shared types compare their members
        PlanCommandLayout(roots);   // D-090: offsets of the command mailboxes
        Name(roots, "");
        _mirrorRoots = roots;

        var sb = _pub;
        sb.Append("(* Generated by ").Append(_options.Generator).Append(" from ").Append(string.Join(", ", _m.SourceFiles))
          .Append(" - do not edit. *)\n");
        sb.Append("(* PUBLIC mirror of the Takt program (D-034): published variables live here, the generated xPRO refers to them. *)\n\n");
        if (types.Count > 0)
        {
            sb.Append("TYPE\n");
            foreach (var t in types)
            {
                sb.Append("  ").Append(t.TypeName).Append(" : STRUCT\n");
                foreach (var m in t.Children) sb.Append("    ").Append(Member(m)).Append('\n');
                sb.Append("  END_STRUCT;\n");
            }

            sb.Append("END_TYPE\n\n");
        }

        sb.Append("VAR_GLOBAL\n");
        foreach (var root in roots.Children) sb.Append("  ").Append(Member(root)).Append('\n');
        if (EffectiveRevision is not null)
        {
            // read-only for Home Assistant; the value is written in P58 (ST initial values need a configuration, D-033)
            sb.Append("  ").Append(RevisionSymbol).Append(" {PUBLIC_OUT} : UDINT;   (* build number = revision of entities.json, D-039 *)\n");
        }

        sb.Append("END_VAR\n");
    }

    private string Member(MirrorNode n)
    {
        var type = n.Leaf switch
        {
            { Type: IrStringType str } => $"STRING[{Num(str.Capacity)}]",   // published string[N] (D-052): N + 1 bytes like Takt
            // D-091: the block of a full instance (or component array) is opaque to ST: bytes of the size of the layout rule
            { Type: IrStructType { IsData: false } or IrArrayType { Element: IrStructType { IsData: false } } } leaf =>
                $"ARRAY[0..{Num((_layout.InstanceSizeOf(leaf.Type) ?? 1) - 1)}] OF BYTE",
            { } leaf => StType(leaf.Type, leaf.Location),
            _ => n.TypeName!,
        };
        if (n.ArrayLength is { } len) type = $"ARRAY[0..{len - 1}] OF {type}";
        if (n.RootOut) return $"{n.Name} {{PUBLIC_OUT}} : {type};";
        // D-089: the constant members of an export header are ST initial values (X18: no cyclic code, set by every restart)
        if (_headerValues.TryGetValue(n, out var initial)) return $"{n.Name} : {type} := {Num(initial)};";
        var directives = n.Suppress ? "" : n.Leaf is { } l ? (l.Public ? (l.Out ? " {PUBLIC_OUT}" : " {PUBLIC}") : "") + (l.Api ? " {PUBLIC_API}" : "") : "";
        return $"{n.Name}{directives} : {type};";
    }

    private static SourceSpan Location(MirrorNode n) =>
        n.Leaf?.Location ?? (n.Children.Count > 0 ? Location(n.Children[0]) : SourceSpan.None);
}
