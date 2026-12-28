using Takt.Compiler.IR;
using Takt.Compiler.Symbols;

namespace Takt.Backend.XPro;

/// <summary>
/// Maps IR names to xPRO identifiers (design decision D-008). The xPRO assembler compares names
/// case-insensitively (experiment X1), so every scope keeps a case-insensitive registry and resolves
/// collisions with a stable suffix <c>_c&lt;n&gt;</c> (in order of first registration, which follows source order).
/// Prefixes: G_ global, T_ type, P_ program, M_ method label, V_ interface entry, I_ init label, F_ function,
/// A_ parameter block type, B_ parameter block instance, __root program instance,
/// TaktPub_ structure of the PUBLIC mirror (its roots keep the published names, D-034).
/// Names that may appear in a generated ST adapter avoid "__" (the ST compiler rejects it, experiment X5).
/// [IecExport] types keep their IEC name; their ports are the hidden members ref_&lt;port&gt; (D-029).
/// </summary>
public sealed class XProNames
{
    public const string RootInstance = "__root";

    private readonly HashSet<string> _global = new(IecNameComparer.Instance);
    private readonly Dictionary<string, string> _structs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _globals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _functions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> _fields = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _interfaces = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _blocks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _bases = new(StringComparer.Ordinal);

    // Reserve the entire family before emitting any references, in either declaration order.
    private string Reserve(string candidate, Func<string, IEnumerable<string>> family)
    {
        for (var i = 0; ; i++)
        {
            var name = i == 0 ? candidate : $"{candidate}_c{i}";
            var symbols = family(name).ToArray();
            if (symbols.Any(_global.Contains)) continue;
            _global.UnionWith(symbols);
            return name;
        }
    }

    private string ReserveBlock(string name) => Reserve(name, n => ["A_" + n, "B_" + n]);

    private static IEnumerable<string> FunctionSymbols(IrFunction f, string name)
    {
        yield return name;
        var entry = f.Kind == IrFunctionKind.Function ? name + "_L0" : name;
        if (entry != name) yield return entry;
        if (f.IsVirtual) yield return "V_" + name[2..];
        yield return entry + "_end";
        yield return entry + "_body";
        foreach (var label in f.Body.OfType<IrLabel>()) yield return $"{entry}_L{label.Id}";
    }

    /// <summary>Slot members of each interface reference structure (this, m_&lt;method&gt;), unique case-insensitively (TKT-07).</summary>
    private readonly Dictionary<string, Dictionary<string, string>> _slots = new(StringComparer.Ordinal);

    /// <summary>Members of each parameter block, unique case-insensitively (TKT-07): Takt parameters may differ only in case.</summary>
    private readonly Dictionary<string, Dictionary<string, string>> _params = new(StringComparer.Ordinal);

    /// <summary>Roots of the PUBLIC mirror (D-034) that are already IEC names.</summary>
    private readonly HashSet<string> _takenRoots = new(IecNameComparer.Instance);

    /// <summary>Layout of every reference array with inferred length (D-005).</summary>
    public string SliceStruct { get; }

    public XProNames(IrModule module, IEnumerable<string> reservedNames)
    {
        foreach (var r in reservedNames) _global.Add(r);
        _global.Add(RootInstance);

        // Roots of the PUBLIC mirror are the published names themselves (program, namespace, global): never renamed.
        foreach (var root in (module.Publics.IsDefault ? [] : module.Publics).Select(c => c.Path[0].Name).Distinct(StringComparer.Ordinal))
        {
            if (!_global.Add(root)) _takenRoots.Add(root);
        }

        foreach (var s in module.Structs)
        {
            if (s.IecExportName is { } export)
            {
                _structs[s.Name] = export;   // uniqueness among IEC names is checked semantically (TK5005)
                _global.Add(export);
                _bases[s.Name] = export;
            }
            else
            {
                var prefix = s.Name == module.Root ? "P_" : "T_";
                _structs[s.Name] = Unique(_global, prefix + Sanitize(s.Name));
                _bases[s.Name] = _structs[s.Name][2..];
            }

            var fields = new HashSet<string>(TypeKeywords, IecNameComparer.Instance);
            if (s.IecExportName is not null)
            {
                // The IEC slots carry the port names; the Takt references live next to them.
                foreach (var f in s.Fields.Where(f => f.Type is IrPointerType)) fields.Add(f.Name);
            }

            _fields[s.Name] = s.Fields.ToDictionary(
                f => f.Name,
                f => Unique(fields, s.IecExportName is not null && f.Type is IrPointerType ? "ref_" + f.Name : Sanitize(f.Name)),
                StringComparer.Ordinal);
        }

        foreach (var i in module.Interfaces.IsDefault ? [] : module.Interfaces)
        {
            _interfaces[i.Name] = Unique(_global, "R_" + Sanitize(i.Name));
            var slots = new HashSet<string>(IecNameComparer.Instance) { "this" };
            _slots[i.Name] = i.Methods.ToDictionary(m => m.Name, m => Unique(slots, "m_" + m.Name), StringComparer.Ordinal);
            foreach (var m in i.Methods)
            {
                _blocks[m.FullName] = ReserveBlock(Sanitize(m.FullName));
                _params[m.FullName] = Members(m.Parameters.Select(p => p.Name));
            }
        }

        SliceStruct = Unique(_global, "S_Slice");

        foreach (var g in module.Globals)
        {
            _globals[g.Name] = Unique(_global, "G_" + Sanitize(g.Name));
        }

        foreach (var f in module.Functions)
        {
            var name = f.Kind switch
            {
                IrFunctionKind.Method => "M_" + _bases[f.Owner!] + "_" + Sanitize(LastPart(f.Name)),   // generated: House.<export>
                IrFunctionKind.Init => "I_" + _bases[f.Owner!],
                _ => "F_" + Sanitize(f.Name),
            };
            _functions[f.Name] = Reserve(name, n => FunctionSymbols(f, n));
            if (!_blocks.ContainsKey(f.Name)) _blocks[f.Name] = ReserveBlock(_functions[f.Name][2..]);
            // An implementation of an interface method uses the interface's block (registered above).
            var block = f.ParamBlock ?? f.Name;
            if (!_params.ContainsKey(block)) _params[block] = Members(f.Parameters.Select(p => p.Name));
        }
    }

    public string Struct(string name) => _structs[name];

    public bool PublicRootTaken(string root) => _takenRoots.Contains(root);

    /// <summary>ST structure of a node of the PUBLIC mirror (no "__": ST rule, X5).</summary>
    public string PublicType(string path) =>
        Unique(_global, "TaktPub_" + System.Text.RegularExpressions.Regex.Replace(Sanitize(path), "_{2,}", "_").Trim('_'));

    public string Global(string name) => _globals[name];

    public string Function(string name) => _functions[name];

    public string Field(string structName, string field) => _fields[structName][field];

    /// <summary>The IEC slot of a port of an [IecExport] type (VAR_INPUT/VAR_OUTPUT name = port name).</summary>
    public static string IecSlot(string port) => port;

    /// <summary>Interface reference structure: { pointer this; udint m_&lt;method&gt; … } (X4).</summary>
    public string Interface(string name) => _interfaces[name];

    /// <summary>Member of the interface reference structure that holds the label number of <paramref name="method"/>.</summary>
    public string InterfaceSlot(string iface, string method) => _slots[iface][method];

    /// <summary>New static cell (e.g. <c>O_T_Meter</c>: member offset for access through a reference, TKT-09), unique globally.</summary>
    public string OffsetCell(string candidate) => Unique(_global, candidate);

    /// <summary>Base of the labels of a constant array in code memory (<c>__Init___</c>, <c>__Const__</c>), unique globally (D-080).</summary>
    public string ConstArray(string name) => Unique(_global, Sanitize(name));

    /// <summary>Member of parameter block <paramref name="block"/> (a function, a method or an interface method) for a parameter.</summary>
    public string Param(string block, string parameter) => _params[block][parameter];

    /// <summary>Entry for calls through an interface (<c>POP 1</c> falls through into the method, X4).</summary>
    public string VirtualEntry(string function) => "V_" + Function(function)[2..];

    /// <summary>Type of a static parameter block: of a method, or of an interface method (functions use their own #defpou).</summary>
    public string ParamBlockType(string block) => "A_" + _blocks[block];

    public string ParamBlockInstance(string block) => "B_" + _blocks[block];

    /// <summary>Frame structure; the assembler resolves LDY/WRY names in <c>&lt;POU&gt;__temp__</c> (X2/X3).</summary>
    public static string TempStruct(string pou) => pou + "__temp__";

    /// <summary>The first <paramref name="members"/> members of the frame structure: the size of a shorter <c>LINK</c>.</summary>
    public static string FrameStruct(string pou, int members) => $"{pou}__frame{members}__";

    private static string Sanitize(string name) => name.Replace('.', '_').Replace("<", "").Replace(">", "");

    /// <summary>
    /// xPRO type names, which the assembler rejects as member or parameter names ("incorrect use of reserved name"): a Takt
    /// member <c>word</c> becomes <c>word_c1</c>.
    /// </summary>
    private static readonly string[] TypeKeywords =
        ["bool", "byte", "usint", "sint", "int", "uint", "dint", "udint", "word", "dword", "real", "lreal", "time", "date", "tod", "dt", "string", "pointer"];

    private static Dictionary<string, string> Members(IEnumerable<string> names)
    {
        var scope = new HashSet<string>(TypeKeywords, IecNameComparer.Instance);
        return names.ToDictionary(n => n, n => Unique(scope, n), StringComparer.Ordinal);
    }

    private static string LastPart(string name) => name[(name.LastIndexOf('.') + 1)..];

    private static string Unique(HashSet<string> scope, string candidate)
    {
        if (scope.Add(candidate)) return candidate;
        for (var i = 1; ; i++)
        {
            var name = $"{candidate}_c{i}";
            if (scope.Add(name)) return name;
        }
    }
}
