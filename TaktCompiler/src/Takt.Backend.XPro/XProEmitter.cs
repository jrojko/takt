using System.Globalization;
using System.Text;
using Takt.Compiler;
using Takt.Compiler.Iec;
using Takt.Compiler.IR;
using Takt.Compiler.Symbols;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;

namespace Takt.Backend.XPro;

/// <param name="IecPrograms">ST programs of the Mosaic project called from the cyclic process after program.Takt()
/// (mixed Takt + IEC projects without a configuration file, experiment X5).</param>
/// <param name="Revision">Build number published as <c>TaktRevision</c> (PUBLIC_OUT, set in P58) so that Home Assistant can
/// tell whether entities.json belongs to the running program (D-039); null = no revision symbol.</param>
/// <param name="WebViews">Web view descriptions (D-041): packed state fields and a command channel for web pages.</param>
public sealed record XProOptions(string? SourceRoot = null, string Generator = "takt", IReadOnlyList<string>? IecPrograms = null,
    uint? Revision = null, IReadOnlyList<Takt.Compiler.Exports.WebViewSpec>? WebViews = null)
{
    /// <summary>Texts of the project's ST sources (iecSources): decide which iecPrograms have __InstanceInit__ (TKT-14, X11).</summary>
    public IReadOnlyList<string>? IecSourceTexts { get; init; }

    /// <summary>Library FB types and whether each has __InstanceInit__ (filled by XProBackend from the IEC catalog).</summary>
    public IReadOnlyDictionary<string, bool>? LibraryFbInit { get; init; }

    /// <summary>
    /// D-075: offsets of members reached through a reference (<c>ref</c> ports, <c>ref</c> arguments) are constants computed from the
    /// layout rule of <see cref="StructLayout"/> instead of cells filled in P58. Safe only together with the layout check after
    /// the Mosaic compile (<c>takt mosaic-verify</c> on <c>&lt;name&gt;.layout.json</c> and the .map, D-092).
    /// </summary>
    public bool ConstantOffsets { get; init; }

    public OptimizationPasses Optimizations { get; init; }
}

/// <summary>Generated sources: xPRO and – when the program has [IecExport] types – the ST adapters (D-029).</summary>
/// <param name="Declarations">With adapters: variables and structures (globals, parameter blocks, cells) to include
/// before the adapters, because the assembler does not resolve forward references to #reg variables.</param>
/// <param name="PublicSt">PUBLIC mirror (D-034): ST declarations of the published variables, included first.</param>
public sealed record XProOutput(string? Text, string? IecAdapters, XProNames Names, IReadOnlyList<Diagnostic> Diagnostics,
    string? Declarations = null, string? PublicSt = null, string? Layout = null)
{
    /// <summary>D-089: offsets of the export root (segments, headers, properties), or null without an export.</summary>
    public Takt.Compiler.Exports.ExportLayout? Export { get; init; }
}

/// <summary>
/// Generates a readable, commented xPRO source (<c>.mos</c>, included by <c>#usefile</c>) from the IR.
/// Every instruction pattern follows either the output of the Mosaic ST compiler (experiment X0) or a
/// runtime-verified experiment (X2/X3/X4, research D2/E1): see docs/xpro-backend-plan.md and D-028/D-030.
/// Output is deterministic and uses CRLF line endings with a final CRLF (Mosaic requirement).
/// </summary>
public sealed partial class XProEmitter
{
    public static readonly DiagnosticDescriptor NotSupported =
        new("TK9001", DiagnosticSeverity.Error, "{0} is not supported by the xPRO backend yet");

    public static readonly DiagnosticDescriptor ExpressionTooDeep =
        new("TK9002", DiagnosticSeverity.Error, "expression needs {0} stack levels; the PLC stack has 8 (split it into several statements)");

    private const int StackLevels = 8;

    private readonly IrModule _m;
    private readonly XProOptions _options;
    private readonly XProNames _names;
    private StringBuilder _sb = new();
    private readonly StringBuilder _st = new();
    private readonly DiagnosticBag _d = new();
    private readonly Dictionary<string, IrFunction> _functions;
    private readonly Dictionary<string, IrStruct> _structs;
    private readonly StructLayout _layout;

    /// <summary>Sample static instance of each Takt type (for member offsets through references, TKT-09).</summary>
    private readonly Dictionary<string, string?> _samples = new(StringComparer.Ordinal);

    /// <summary>
    /// Offset cells for members reached through references (TKT-09), in order of first use: computed once in P 58 from a
    /// sample instance (<c>__root</c> is declared after the methods, the assembler resolves no forward reference to it).
    /// </summary>
    private readonly List<(string Cell, string Member, string Sample, bool Bit)> _offsetCells = [];

    /// <summary>Zero instances of data structures (D-049): <c>#reg Type Name</c>, declared with the offset cells.</summary>
    private readonly List<(string Name, string Type)> _zeroInstances = [];

    /// <summary>String constants (D-050): <c>#data byte label = bytes,0</c> with the encoded payload, declared with the offset cells.</summary>
    private readonly List<(string Label, byte[] Bytes)> _stringData = [];
    /// <summary>LREAL constants stored as exact IEEE bytes: non-finite ones (LDQ has no documented NaN/INF spelling) and
    /// fractional ones, whose decimal text MosaicL can read one unit in the last place off (R3-09).</summary>
    private readonly List<(string Label, byte[] Bytes)> _specialRealData = [];
    /// <summary>Constant arrays in code memory (D-080): <c>#data byte __Init___x</c> and <c>#def __Const__x type[N] __Init___x</c>.</summary>
    private readonly Dictionary<string, (string Base, IrConstArrayPlace Place)> _constArrays = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IrInterface> _interfaces;
    private readonly Dictionary<string, IrInterfaceMethod> _interfaceMethods;

    // state of the function being emitted
    private IrFunction _fn = null!;
    private string _label = "";
    private bool _inAdapter;
    private readonly Dictionary<(string Function, string Local), string> _localNames = [];
    private readonly Dictionary<(string Function, string Local), string> _tableNames = [];
    private readonly Dictionary<string, HashSet<string>> _frameNames = new(StringComparer.Ordinal);

    private XProEmitter(IrModule module, XProOptions options, IEnumerable<string> reserved)
    {
        _m = module;
        _options = options;
        _names = new XProNames(module, options.Revision is null && module.Export is null ? reserved : reserved.Append(RevisionSymbol));
        _functions = module.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        _structs = module.Structs.ToDictionary(s => s.Name, StringComparer.Ordinal);
        _layout = new StructLayout(_structs);
        var interfaces = module.Interfaces.IsDefault ? [] : module.Interfaces;
        _interfaces = interfaces.ToDictionary(i => i.Name, StringComparer.Ordinal);
        _interfaceMethods = interfaces.SelectMany(i => i.Methods).ToDictionary(m => m.FullName, StringComparer.Ordinal);
    }

    public XProNames Names => _names;

    /// <summary>Emits the program. <paramref name="reservedNames"/>: names already used on the IEC side (library POUs).</summary>
    public static XProOutput Emit(IrModule module, XProOptions? options = null, IEnumerable<string>? reservedNames = null)
    {
        module = RemoveUnreachable(module);      // O03: code only, no data
        module = ForwardTemporaries(module);     // D-067: a temporary written and read by the next statement only
        module = SplitDeepExpressions(module);   // D-056: TK9002 only for what the split cannot fit
        var e = new XProEmitter(module, options ?? new XProOptions(), reservedNames ?? []);
        e.EmitModule();
        var diagnostics = e._d.ToSortedList();
        static string Crlf(string b) => b.Replace("\r\n", "\n").Replace("\n", "\r\n");
        var ok = !diagnostics.Any(d => d.IsError);
        if (!ok) return new XProOutput(null, null, e._names, diagnostics);
        var all = e._sb.ToString();
        var pub = e._pub.Length == 0 ? null : Crlf(e._pub.ToString());
        var layout = e.LayoutManifest();
        if (e._st.Length == 0) return new XProOutput(Crlf(all), null, e._names, diagnostics, null, pub, layout) { Export = e._exportLayout };

        var header = all[..all.IndexOf("\n\n", StringComparison.Ordinal)] + "\n\n";
        return new XProOutput(Crlf(header + all[e._declarationsEnd..]), Crlf(e._st.ToString()), e._names, diagnostics,
            Crlf(all[..e._declarationsEnd]), pub, layout) { Export = e._exportLayout };
    }

    private int _declarationsEnd;
    private bool _usesRootPlace;

    // --- output helpers ---------------------------------------------------------------------

    private void Line(string text = "")
    {
        if (_peepholeLines is { } lines) lines.Add(new(text));
        else _sb.Append(text).Append('\n');
    }

    private void Ins(string op, string operand = "", string? comment = null)
    {
        var instruction = Instruction(op, operand, comment);
        if (_peepholeLines is { } lines) lines.Add(instruction);
        else Line(instruction.Text);
    }

    /// <param name="inner">Only jumps of this function use the label, so O12 may remove it.</param>
    private void EmitLabel(string label, bool inner = false)
    {
        if (_peepholeLines is { } lines) lines.Add(new(label + ":", Label: label) { Inner = inner });
        else Line(label + ":");
    }

    /// <summary>
    /// Takes the last emitted line back when it is a <c>NEG</c> (logical not). A branch on the negated value then is the
    /// opposite branch on the value itself: <c>NEG</c> + <c>JMC</c> jumps when the value is all ones, <c>JMD</c> when it is not
    /// zero, which is the same for a bool (0 or -1) and also right for any other non-zero value (D-069).
    /// </summary>
    private bool RemoveLastNeg() => RemoveLast("NEG");

    /// <summary>Takes the last emitted line back when it is the instruction <paramref name="op"/> without operand.</summary>
    private bool RemoveLast(string op)
    {
        if (_peepholeLines is { } lines)
        {
            if (lines.Count == 0 || lines[^1].Op != op || lines[^1].Operand.Length != 0) return false;
            lines.RemoveAt(lines.Count - 1);
            return true;
        }
        var end = _sb.Length - 1;                        // the newline of the last line
        if (end < 0 || _sb[end] != (char)10) return false;
        var start = end;
        while (start > 0 && _sb[start - 1] != (char)10) start--;
        var line = _sb.ToString(start, end - start);
        var length = op.Length + 1;
        if (!line.StartsWith(" " + op, StringComparison.Ordinal) || line.Length > length && line[length] is not (' ' or ';' or '\r'))
            return false;
        _sb.Length = start;
        return true;
    }

    private void Error(DiagnosticDescriptor d, SourceSpan at, params object[] args) => _d.Add(d.Create(at, args));

    private SourceSpan At => _fn?.Location ?? SourceSpan.None;

    private static string Num(long v) => v.ToString(CultureInfo.InvariantCulture);

    /// <summary>Real constant always with a decimal point and without exponent (xPRO literal syntax as in X0).</summary>
    private static string Real(double value)
    {
        var single = (float)value;
        // The assembler checks the decimal operand against the exact REAL bounds before rounding.
        if (single == float.MaxValue) return "3.40282346E+38";
        if (single == -float.MaxValue) return "-3.40282346E+38";
        var text = single.ToString("R", CultureInfo.InvariantCulture);
        if (text.Contains('.')) return text;
        var exponent = text.IndexOf('E');
        return exponent < 0 ? text + ".0" : text.Insert(exponent, ".0");
    }

    // --- module ----------------------------------------------------------------------------------

    private void EmitModule()
    {
        Line($"; Generated by {_options.Generator} from {string.Join(", ", _m.SourceFiles)} - do not edit.");
        Line("; Takt -> xPRO (Mosaic). Conventions: docs/xpro-backend-plan.md, decisions D-003/D-004/D-008/D-028/D-030.");
        Line();
        EmitPublicMirror();
        if (_pub.Length > 0)
        {
            Line("; Published variables (PUBLIC/PUBLIC_API) live in the ST mirror of the generated .public.st (D-034).");
            Line();
        }

        // D-049: Takt structs; before the globals, which may be of a struct type
        var dataStructs = StructsInDependencyOrder().Where(s => s.IsData).ToList();
        if (dataStructs.Count > 0)
        {
            Line("; ---- data structures (struct)");
            foreach (var s in dataStructs)
            {
                EmitLayout("#struct", _names.Struct(s.Name), s.Fields.Select(f => (_names.Field(s.Name, f.Name), f.Type)), s.Location,
                    $"Takt struct {s.Name}");
            }
        }

        if (_m.Globals.Length > 0)
        {
            Line("; ---- globals");
            foreach (var g in _m.Globals)
            {
                if (g.Retain && g.Initial is not null)
                {
                    Error(NotSupported, g.Location, "an initial value of a retain variable (restart semantics are open, spec § 11.4)");
                }

                var directive = g.Retain ? "#rem" : "#reg";
                Line(g.Type switch
                {
                    // D-051: an array of strings is one contiguous block; tracked values reserve a flag byte too.
                    IrArrayType { Element: IrStringType es } a => $"{directive} string {_names.Global(g.Name)}[{a.Length * StringStorageSize(es)}]",
                    IrArrayType a => $"{directive} {TypeName(a.Element, g.Location)} {_names.Global(g.Name)}[{a.Length}]",
                    IrStringType s => $"{directive} string {_names.Global(g.Name)}[{StringStorageSize(s)}]",   // ST form (X14)
                    _ => $"{directive} {TypeName(g.Type, g.Location)} {_names.Global(g.Name)}",
                });
            }

            Line();
        }

        EmitReferenceLayouts();
        EmitParameterBlocks();
        CollectRestingDefaults();

        // Everything above declares variables and structures only. With ST adapters it becomes a separate file included
        // BEFORE them: the assembler does not resolve forward references to #reg variables (found in stage E).
        _declarationsEnd = _sb.Length;

        Line("; ---- instance layouts");
        foreach (var s in StructsInDependencyOrder().Where(s => !s.IsData))
        {
            if (s.IecExportName is not null)
            {
                Line($"; {s.IecExportName}: layout of Takt type {s.Name} comes from its ST adapter (FUNCTION_BLOCK, D-029)");
                Line();
                continue;
            }

            EmitLayout("#defpou", _names.Struct(s.Name), s.Fields.Select(f => (_names.Field(s.Name, f.Name), f.Type)), s.Location,
                _m.IsLibrary && s.Name == _m.Root ? "empty root of a library (D-057): no program" : $"Takt {(s.Name == _m.Root ? "program" : "type")} {s.Name}");
        }

        var instanceLayoutsEnd = _sb.Length;
        foreach (var s in _m.Structs.Where(s => s.IecExportName is not null))
        {
            EmitAdapter(s);
        }

        // Dependency order (contained types first): an init routine refers to __indx(V_…) labels of the types it binds,
        // which it contains, and the assembler does not resolve forward references inside __indx (found in pilot 2).
        foreach (var s in StructsInDependencyOrder().Where(s => s.IecExportName is null && !s.IsData))
        {
            var pou = _names.Struct(s.Name);
            // __indx requires a backward reference. These labels are used by the same POU's initializer.
            var members = _m.Functions.Where(f => f.Owner == s.Name).OrderByDescending(f => f.IsInputGetter).ToList();
            if (members.Count == 0) continue;
            Line($"#pou {pou}");
            FrameMembers(pou, members);
            EmitZeroTables(pou, members);
            EmitTempStruct(pou, members);
            foreach (var f in members) EmitFunction(f, pou);
            if (HoldsRestingDefaults(s)) EmitRestingDefaults();
            Line("#endpou");
            Line();
        }

        foreach (var f in _m.Functions.Where(f => f.Kind == IrFunctionKind.Function))
        {
            var pou = _names.Function(f.Name);
            Line($"#pou {pou}");
            FrameMembers(pou, [f]);
            EmitZeroTables(pou, [f]);
            EmitTempStruct(pou, [f]);
            EmitFunction(f, pou);
            Line("#endpou");
            Line();
        }

        EmitProcesses();

        if (_usesRootPlace)
        {
            // A method can address the root directly. MosaicL requires registers to be declared before use.
            _sb.Insert(instanceLayoutsEnd, RootDeclaration() + "\n\n");
        }

        if (_offsetCells.Count > 0 || _zeroInstances.Count > 0 || _stringData.Count > 0 || _specialRealData.Count > 0 || _constArrays.Count > 0)
        {
            var cells = new StringBuilder("; ---- member offsets for access through references (TKT-09), computed in P 58\n");
            foreach (var c in _offsetCells) cells.Append($"#reg udint {c.Cell}\n");
            foreach (var (zero, type) in _zeroInstances) cells.Append($"#reg {type} {zero}   ; zero instance (D-049)\n");
            foreach (var (label, bytes) in _stringData)
            {
                cells.Append($"#data byte {label} = {string.Join(",", bytes.Append((byte)0).Select(b => b.ToString(CultureInfo.InvariantCulture)))}\n");
            }
            foreach (var (label, bytes) in _specialRealData)
            {
                cells.Append($"#data byte {label} = {string.Join(",", bytes.Select(b => b.ToString(CultureInfo.InvariantCulture)))}\n");
            }
            foreach (var (label, place) in _constArrays.Values)
            {
                var bytes = TableBytes((IrScalarType)place.Array.Element, place.Array.Length, place.Values);
                cells.Append($"#data byte __Init___{label} =    ; constant array {place.Name} (D-080)\n");
                for (var i = 0; i < bytes.Length; i += 16)
                {
                    var n = Math.Min(16, bytes.Length - i);
                    cells.Append("      " + string.Join(", ", bytes.Skip(i).Take(n).Select(b => Num(b))) + (i + n < bytes.Length ? "," : "") + "\n");
                }

                cells.Append($"#def __Const__{label} {TypeName(place.Array.Element, place.Location)}[{Num(place.Array.Length)}] __Init___{label}\n");
            }
            cells.Append('\n');
            _sb.Insert(_declarationsEnd, cells.ToString());
            _declarationsEnd += cells.Length;
        }
    }

    /// <summary>Interface references (this + label number per method, X4) and slices (data + count, D-005).</summary>
    private void EmitReferenceLayouts()
    {
        var usesSlice = _m.Structs.SelectMany(s => s.Fields).Any(f => f.Type is IrSliceType);
        if (_interfaces.Count == 0 && !usesSlice) return;

        Line("; ---- references");
        foreach (var i in _interfaces.Values)
        {
            EmitLayout("#struct", _names.Interface(i.Name),
                [("this", IrTypes.Pointer), .. i.Methods.Select(m => (_names.InterfaceSlot(i.Name, m.Name), (IrType)IrTypes.UInt))],
                SourceSpan.None, $"reference to interface {i.Name}: object + label number of each method");
        }

        if (usesSlice)
        {
            EmitLayout("#struct", _names.SliceStruct, [("data", IrTypes.Pointer), ("count", IrTypes.UInt)], SourceSpan.None,
                "reference array with length inferred per instance");
        }
    }

    /// <summary>
    /// Static parameter blocks: one per method with parameters, one per interface method (shared by its implementations,
    /// X4); a function's block is its own instance (#defpou F_x, like an IEC FUNCTION).
    /// </summary>
    private void EmitParameterBlocks()
    {
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var im in _interfaceMethods.Values.Where(m => m.Parameters.Length > 0))
        {
            EmitLayout("#defpou", _names.ParamBlockType(im.FullName), im.Parameters.Select(p => (_names.Param(im.FullName, p.Name), p.Type)), SourceSpan.None,
                $"parameters of interface method {im.FullName}");
            Line($"#reg {_names.ParamBlockType(im.FullName)} {_names.ParamBlockInstance(im.FullName)}");
            Line();
            emitted.Add(im.FullName);
        }

        foreach (var f in _m.Functions)
        {
            if (f.Kind == IrFunctionKind.Function)
            {
                EmitLayout("#defpou", _names.Function(f.Name), f.Parameters.Select(p => (_names.Param(f.Name, p.Name), p.Type)), f.Location, $"parameters of function {f.Name}");
                Line($"#reg {_names.Function(f.Name)} {_names.ParamBlockInstance(f.Name)}");
                Line();
            }
            else if (f.Parameters.Length > 0 && emitted.Add(Block(f)))
            {
                EmitLayout("#defpou", _names.ParamBlockType(Block(f)), f.Parameters.Select(p => (_names.Param(Block(f), p.Name), p.Type)), f.Location, $"parameters of {f.Name}");
                Line($"#reg {_names.ParamBlockType(Block(f))} {_names.ParamBlockInstance(Block(f))}");
                Line();
            }
        }
    }

    private static string Block(IrFunction f) => f.ParamBlock ?? f.Name;

    /// <summary>Parameter names of the block a call writes to (interface method or the function itself).</summary>
    private IrType ParameterType(IrFunction f, int index) =>
        _interfaceMethods.TryGetValue(Block(f), out var im) ? im.Parameters[index].Type : f.Parameters[index].Type;

    private IReadOnlyList<string> BlockParameters(IrFunction f) =>
        _interfaceMethods.TryGetValue(Block(f), out var im)
            ? im.Parameters.Select(p => p.Name).ToList()
            : f.Parameters.Select(p => p.Name).ToList();

    private void EmitLayout(string directive, string name, IEnumerable<(string Name, IrType Type)> members, SourceSpan at, string comment)
    {
        Line($"{directive} {name,-24} ; {comment}");
        var list = members.ToList();
        if (list.Count == 0)
        {
            list.Add(("__empty", IrTypes.Bool)); // a layout needs at least one member
        }

        for (var i = 0; i < list.Count; i++)
        {
            var (memberName, type) = list[i];
            var note = type switch
            {
                IrPointerType { Target: IrVoidType } => "",
                IrPointerType p => $"   ; reference to {p.Target}{(p.Target is IrScalarType { Kind: IrScalar.Bool } ? " (bit address)" : "")}",
                IrSliceType s => $"   ; {s}",
                _ => "",
            };
            Line($"  {MemberDeclaration(type, memberName, at, i > 0 ? list[i - 1].Type : null)}{(i < list.Count - 1 ? "," : "")}{note}");
        }

        Line();
    }

    /// <summary>Member declaration; arrays as in the ST compiler output (X0): <c>dint[4] x</c>, <c>aligned bool[16] f</c>.</summary>
    /// A bool right after a bool array is <c>aligned</c>, as the ST compiler writes it (X0 localarrays: <c>aligned bool[16] f,
    /// aligned bool b2</c>).
    private string MemberDeclaration(IrType type, string name, SourceSpan at, IrType? previous = null) => type switch
    {
        IrStringType s => $"string[{StringStorageSize(s)}] {name}",   // text, terminator, and optional tracked flag
        IrArrayType { Element: IrStringType es } a => $"string[{a.Length * StringStorageSize(es)}] {name}",   // D-051
        IrArrayType { Element: IrScalarType { Kind: IrScalar.Bool } } a => $"aligned bool[{(a.Length + 7) / 8 * 8}] {name}",
        IrArrayType a => $"{TypeName(a.Element, at)}[{a.Length}] {name}",
        IrScalarType { Kind: IrScalar.Bool } when previous is IrArrayType { Element: IrScalarType { Kind: IrScalar.Bool } } => $"aligned bool {name}",
        _ => $"{TypeName(type, at)} {name}",
    };

    private List<IrStruct> StructsInDependencyOrder()
    {
        var result = new List<IrStruct>();
        var done = new HashSet<string>(StringComparer.Ordinal);

        void Visit(IrStruct s)
        {
            if (!done.Add(s.Name)) return;
            foreach (var f in s.Fields)
            {
                var t = f.Type is IrArrayType a ? a.Element : f.Type;
                if (t is IrStructType { IsIec: false } st && _structs.TryGetValue(st.Name, out var child)) Visit(child);
            }

            result.Add(s);
        }

        foreach (var s in _m.Structs) Visit(s);
        return result;
    }

    private string TypeName(IrType type, SourceSpan at)
    {
        switch (type)
        {
            case IrScalarType s:
                return s.Kind switch
                {
                    IrScalar.Bool => "bool",
                    IrScalar.Byte => "usint",
                    IrScalar.SByte => "sint",
                    IrScalar.Short => "int",
                    IrScalar.UShort => "uint",
                    IrScalar.Int => "dint",
                    IrScalar.UInt => "udint",
                    IrScalar.Float => "real",
                    IrScalar.Double => "lreal",
                    IrScalar.Word => "word",
                    IrScalar.DWord => "dword",
                    IrScalar.Date => "date",
                    IrScalar.TimeOfDay => "tod",              // the long names hide #reg globals from the map (X13)
                    IrScalar.DateAndTime => "dt",
                    _ => "time",
                };
            case IrPointerType:
                return "pointer";
            case IrStructType { IsIec: true } iec:
                return iec.Name;
            case IrStructType st:
                return _names.Struct(st.Name);
            case IrInterfaceRefType i:
                return _names.Interface(i.Interface);
            case IrSliceType:
                return _names.SliceStruct;
            default:
                Error(NotSupported, at, $"type '{type}'");
                return "dint";
        }
    }

    // --- IEC adapter (stage E, D-029, verified in X5) ----------------------------------------------

    private static readonly HashSet<string> StKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "AND", "ANY", "ARRAY", "AT", "BY", "CASE", "CONFIGURATION", "CONSTANT", "DO", "ELSE", "ELSIF", "END_CASE",
        "END_FOR", "END_FUNCTION", "END_FUNCTION_BLOCK", "END_IF", "END_PROGRAM", "END_REPEAT", "END_STRUCT", "END_TYPE",
        "END_VAR", "END_WHILE", "EXIT", "FALSE", "FOR", "FUNCTION", "FUNCTION_BLOCK", "IF", "MOD", "NOT", "OF", "OR",
        "PROGRAM", "REPEAT", "RETAIN", "RETURN", "STRUCT", "THEN", "TO", "TRUE", "TYPE", "UNTIL", "VAR", "VAR_EXTERNAL",
        "VAR_GLOBAL", "VAR_INPUT", "VAR_IN_OUT", "VAR_OUTPUT", "VAR_TEMP", "WHILE", "XOR", "PTR_TO", "BOOL", "BYTE",
        "WORD", "DWORD", "SINT", "INT", "DINT", "USINT", "UINT", "UDINT", "REAL", "LREAL", "TIME", "STRING",
        "DATE", "DT", "TOD", "TIME_OF_DAY", "DATE_AND_TIME", "RESOURCE", "TASK",
    };

    private void CheckStIdentifier(string name, SourceSpan at)
    {
        if (name.Contains("__", StringComparison.Ordinal) || StKeywords.Contains(name))
        {
            Error(NotSupported, at, $"the name '{name}' in generated ST (ST forbids '__' and keywords)");
        }
    }

    private string StType(IrType type, SourceSpan at) => type switch
    {
        IrScalarType s => s.Kind switch
        {
            IrScalar.Bool => "BOOL",
            IrScalar.Byte => "USINT",
            IrScalar.SByte => "SINT",
            IrScalar.Short => "INT",
            IrScalar.UShort => "UINT",
            IrScalar.Int => "DINT",
            IrScalar.UInt => "UDINT",
            IrScalar.Float => "REAL",
            IrScalar.Double => "LREAL",
            IrScalar.Word => "WORD",
            IrScalar.DWord => "DWORD",
            IrScalar.Date => "DATE",
            IrScalar.TimeOfDay => "TIME_OF_DAY",
            IrScalar.DateAndTime => "DATE_AND_TIME",
            _ => "TIME",
        },
        IrPointerType { Target: IrScalarType t } => "PTR_TO " + StType(t, at),
        IrArrayType { Element: IrScalarType e } a => $"ARRAY[0..{a.Length - 1}] OF {StType(e, at)}",
        IrStructType { IsIec: true } iec => iec.Name,
        _ => UnsupportedAdapterType(at),
    };

    private string UnsupportedAdapterType(SourceSpan at)
    {
        Error(NotSupported, at, "this member type in an IEC adapter (supported: built-in scalars, arrays of them, IEC FB instances)");
        return "DINT";
    }

    /// <summary>Initial values of an exported type become ST initializers, so that IEC callers get them too.</summary>
    private Dictionary<string, string> AdapterInitialValues(IrStruct s)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var arrays = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var init = _m.Functions.FirstOrDefault(f => f.Kind == IrFunctionKind.Init && f.StackArguments == 0 && f.Owner == s.Name);
        foreach (var stmt in init?.Body ?? [])
        {
            if (stmt is not IrAssign { Value: IrConst c } assign) continue;
            switch (assign.Target)
            {
                case IrFieldPlace { Base: IrThisPlace, Field: var field }:
                    values[field] = StInitialValue(c, s.Location);
                    break;
                case IrElementPlace
                {
                    Array: IrFieldPlace { Base: IrThisPlace, Field: var field, Type: IrArrayType array },
                    Index: IrConst { Value: long index },
                }:
                    if (!arrays.TryGetValue(field, out var elements))
                    {
                        arrays[field] = elements = new string[array.Length];
                    }

                    elements[(int)index] = StInitialValue(c, s.Location, arrayElement: true);
                    break;
            }
        }

        foreach (var (field, elements) in arrays) values[field] = $"[{string.Join(", ", elements)}]";
        return values;
    }

    private string StInitialValue(IrConst constant, SourceSpan location, bool arrayElement = false)
    {
        if (constant.Type is IrScalarType { Kind: IrScalar.Float })
        {
            var value = System.Convert.ToSingle(constant.Value, CultureInfo.InvariantCulture);
            if (!float.IsFinite(value))
            {
                Error(NotSupported, location, "a non-finite REAL initializer in the Mosaic ST adapter");
                return "0.0";
            }
            // Mosaic emits scalar REAL initializers as seven-digit operands and array initializers as byte tables.
            // It normalizes a negative zero in both forms.
            var negativeZero = BitConverter.SingleToUInt32Bits(value) == 0x8000_0000;
            if (negativeZero || (!arrayElement && (float.IsSubnormal(value)
                || (float)double.Parse(value.ToString("G7", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) != value)))
            {
                Error(NotSupported, location, $"the REAL initializer {Real(value)} (not exactly representable in Mosaic ST)");
            }

            return Real(value);
        }

        if (constant.Type is IrScalarType { Kind: IrScalar.Double } && constant.Value is double nonFinite && !double.IsFinite(nonFinite))
        {
            Error(NotSupported, location, "a non-finite LREAL initializer in the Mosaic ST adapter");
            return "0.0";
        }

        // Generated DATE/DT initializers in an IEC FB are parsed by Mosaic's ST compiler, not by Takt.
        if (constant.Value is double seconds
            && constant.Type is IrScalarType { Kind: IrScalar.Date or IrScalar.DateAndTime }
            && (!double.IsFinite(seconds) || seconds < 0 || seconds >= 4_294_944_000.0)) // 2106-02-07 00:00
        {
            Error(NotSupported, location, "a DATE/DT initializer outside 1970-01-01 .. 2106-02-06 in the Mosaic ST adapter; assign the value in Takt code instead");
            return constant.Type is IrScalarType { Kind: IrScalar.Date } ? "D#1970-01-01" : "DT#1970-01-01-00:00:00";
        }

        return constant.Value switch
        {
            bool b => b ? "TRUE" : "FALSE",
            double d when constant.Type is IrScalarType { Kind: IrScalar.Double } => DoubleText(d),
            long l when constant.Type is IrScalarType { Kind: IrScalar.Double } => DoubleText(l),
            long l when constant.Type is IrScalarType { Kind: IrScalar.Time } => $"T#{Num(l)}ms",
            long l when constant.Type is IrScalarType { Kind: IrScalar.TimeOfDay } => "TOD#" + ClockText(l),
            double d when constant.Type is IrScalarType { Kind: IrScalar.Date } => "D#" + DateText(d),
            double d when constant.Type is IrScalarType { Kind: IrScalar.DateAndTime } =>
                $"DT#{DateText(d)}-{ClockText((long)Math.Round((d - Math.Floor(d / 86400) * 86400) * 1000))}",
            long l => Num(l),
            _ => "0",
        };

        static string DateText(double seconds) =>
            DateOnly.FromDayNumber(new DateOnly(1970, 1, 1).DayNumber + (int)Math.Floor(seconds / 86400))
                .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        static string ClockText(long ms) => string.Create(CultureInfo.InvariantCulture,
            $"{ms / 3_600_000:00}:{ms / 60_000 % 60:00}:{ms / 1000 % 60:00}.{ms % 1000:000}");
    }

    /// <summary>
    /// ST FUNCTION_BLOCK that makes a Takt type callable from IEC/ST (D-029, experiment X5): IEC slots from the in/out
    /// ports, the Takt references as PTR_TO members, the state as VAR, locals as VAR_TEMP (the ST compiler then makes
    /// the frame structure &lt;FB&gt;__temp__ that the methods use) and all methods in the {ASM} body.
    /// The IEC entry (&lt;FB&gt;_L0, generated by ST) binds the references to the own slots and continues in Takt().
    /// </summary>
    private void EmitAdapter(IrStruct s)
    {
        var name = s.IecExportName!;
        _fn = new IrFunction(s.Name, IrFunctionKind.Init, s.Name, IrTypes.Void, [], [], [], s.Location);
        CheckStIdentifier(name, s.Location);
        var methods = _m.Functions.Where(f => f.Owner == s.Name).ToList();
        var takt = methods.FirstOrDefault(IsTaktEntry);
        if (takt is null)
        {
            Error(NotSupported, s.Location, $"[IecExport] type '{name}' without Takt()");
            return;
        }

        var inputs = s.Fields.Where(f => f.Port == IrPortKind.In).ToList();
        var outputs = s.Fields.Where(f => f.Port == IrPortKind.Out).ToList();
        var data = s.Fields.Where(f => f.Port is null).ToList();
        var initial = AdapterInitialValues(s);

        var saved = _sb;
        _sb = _st;
        if (_st.Length > 0) Line();
        Line($"(* Generated by {_options.Generator} - IEC adapter of the Takt type {s.Name} (D-029). Do not edit. *)");
        Line($"FUNCTION_BLOCK {name}");
        void Section(string kind, IEnumerable<(string Name, string Type)> members)
        {
            var list = members.ToList();
            if (list.Count == 0) return;
            Line($"  {kind}");
            foreach (var (n, t) in list)
            {
                CheckStIdentifier(n, s.Location);
                Line($"    {n} : {t};");
            }

            Line("  END_VAR");
        }

        Section("VAR_INPUT", inputs.Select(f => (XProNames.IecSlot(f.Name), StType(((IrPointerType)f.Type).Target, s.Location))));
        Section("VAR_OUTPUT", outputs.Select(f => (XProNames.IecSlot(f.Name), StType(((IrPointerType)f.Type).Target, s.Location))));
        Section("VAR", inputs.Concat(outputs).Select(f => (_names.Field(s.Name, f.Name), StType(f.Type, s.Location)))
            .Concat(data.Select(f => (_names.Field(s.Name, f.Name),
                StType(f.Type, s.Location) + (initial.TryGetValue(f.Name, out var v) ? " := " + v : "")))));
        Section("VAR_TEMP", FrameMembers(_names.Struct(s.Name), methods).Select(m => (m.Name,
            m.Type is IrPointerType or IrInterfaceRefType ? "UDINT" : StType(m.Type, s.Location))));

        Line("  {ASM}");
        Line($"; IEC entry {name}_L0 (prologue generated by ST, X = this): bind the references to the own IEC slots");
        foreach (var port in inputs.Concat(outputs))
        {
            Ins("LEAX", XProNames.IecSlot(port.Name));
            Ins("WRX", _names.Field(s.Name, port.Name));
        }

        Ins("JMP", $"{_names.Function(takt.Name)}_body", "continue in Takt() (frame made by the ST prologue)");
        _inAdapter = true;
        foreach (var f in methods) EmitFunction(f, name);
        _inAdapter = false;
        Line("  {END_ASM}");
        Line("END_FUNCTION_BLOCK");
        _sb = saved;
    }

    // --- functions ------------------------------------------------------------------------------

    private void EmitTempStruct(string pou, IEnumerable<IrFunction> functions)
    {
        var methods = functions.ToList();
        var members = FrameMembers(pou, methods);
        if (members.Count == 0) return;
        Declare(XProNames.TempStruct(pou), members.Count, "frame (Y) of the methods below");
        foreach (var end in methods.Select(f => _frameEnds[f.Name]).Where(end => end > 0 && end < members.Count).Distinct().Order())
        {
            Declare(XProNames.FrameStruct(pou, end), end, "leading members of the frame, only for the size of a LINK");
        }

        void Declare(string name, int count, string comment)
        {
            Line($"#struct {name}   ; {comment}");
            for (var i = 0; i < count; i++)
            {
                var (n, t) = members[i];
                Line($"  {MemberDeclaration(t, n, SourceSpan.None, i > 0 ? members[i - 1].Type : null)}{(i < count - 1 ? "," : "")}");
            }
        }
    }

    /// <summary>Start value tables of the local arrays (name per function and local).</summary>
    private readonly Dictionary<(string Function, string Local), (string Table, int Bytes)> _zeroTables = [];

    /// <summary>
    /// Start values of local arrays (D-017, D-036). The ST compiler sets initial values of VAR_TEMP arrays by a block move
    /// from a byte table (X0: <c>#table byte __Init___&lt;POU&gt;_&lt;var&gt;</c>, <c>SRC</c>, <c>LEAY byte x[0]</c>, <c>MOV %X0</c>);
    /// Takt uses it for initializers (<c>int[4] w = [1, 2, 3, 4];</c>) and, with a table of zeros, for arrays without one.
    /// </summary>
    private void EmitZeroTables(string pou, IEnumerable<IrFunction> functions)
    {
        foreach (var f in functions)
        {
            foreach (var init in f.Body.OfType<IrInitArray>())
            {
                var local = _tableNames[(f.Name, init.Target.Name)];
                byte[] bytes;
                if (init.Target.Type is IrArrayType { Element: IrStringType str } strings)
                {
                    // D-051: every string uses its declared storage stride; tracked flags start false (zero).
                    var stride = StringStorageSize(str);
                    var textOffset = str.IsTracked ? 1 : 0;
                    bytes = new byte[strings.Length * stride];
                    for (var i = 0; i < init.Values.Length && i < strings.Length; i++)
                    {
                        var text = ByteString.Encode(init.Values[i].Value);
                        var elementOffset = i * stride;
                        Array.Copy(text, 0, bytes, elementOffset + textOffset, Math.Min(text.Length, str.Capacity));
                        if (str.IsTracked && text.Length > str.Capacity)
                        {
                            bytes[elementOffset] = 1;
                        }
                    }
                }
                else if (init.Target.Type is IrArrayType { Element: IrScalarType element } array)
                {
                    bytes = TableBytes(element, array.Length, init.Values);
                }
                else
                {
                    Error(NotSupported, f.Location, $"local array '{init.Target.Name}' of this element type");
                    continue;
                }

                // Like the ST compiler. Named after the local, not after its frame member: methods share members (O10).
                var table = $"__Init___{local}";
                _zeroTables[(f.Name, init.Target.Name)] = (table, bytes.Length);
                var what = init.Values.IsEmpty ? "zeros: start value" : "start values";
                Line($"#table byte {table} =    ; {what} of local array {init.Target.Name} ({f.Name})");
                for (var i = 0; i < bytes.Length; i += 16)
                {
                    var n = Math.Min(16, bytes.Length - i);
                    Line("      " + string.Join(", ", bytes.Skip(i).Take(n).Select(b => Num(b))) + (i + n < bytes.Length ? "," : ""));
                }
            }
        }
    }

    /// <summary>
    /// Memory image of a local array: little endian like Foxtrot memory (the ST table in X0: 7, 0, 0, 0, 8, …),
    /// bool arrays as bits in whole bytes (bit i of byte i/8, X8), float as IEEE 754, time as dint milliseconds.
    /// </summary>
    private static byte[] TableBytes(IrScalarType element, int length, IReadOnlyList<IrConst> values)
    {
        if (element.Kind == IrScalar.Bool)
        {
            var bits = new byte[(length + 7) / 8];
            for (var i = 0; i < values.Count; i++)
            {
                if (values[i].Value is true) bits[i / 8] |= (byte)(1 << (i % 8));
            }

            return bits;
        }

        var size = element.Kind switch
        {
            IrScalar.Byte or IrScalar.SByte => 1,
            IrScalar.Short or IrScalar.UShort or IrScalar.Word => 2,
            IrScalar.Date or IrScalar.DateAndTime or IrScalar.Double => 8,
            _ => 4,
        };
        var image = new byte[length * size];
        for (var i = 0; i < values.Count; i++)
        {
            var raw = element.Kind switch
            {
                IrScalar.Float => BitConverter.SingleToInt32Bits((float)System.Convert.ToDouble(values[i].Value, CultureInfo.InvariantCulture)),
                IrScalar.Date or IrScalar.DateAndTime or IrScalar.Double => BitConverter.DoubleToInt64Bits(System.Convert.ToDouble(values[i].Value, CultureInfo.InvariantCulture)),
                _ => System.Convert.ToInt64(values[i].Value, CultureInfo.InvariantCulture),
            };
            for (var b = 0; b < size; b++) image[i * size + b] = (byte)(raw >> (8 * b));
        }

        return image;
    }

    /// <summary>
    /// Entry label. A label must not reuse the name of a POU (assembler: "duplicit label"), so functions use
    /// <c>&lt;POU&gt;_L0</c> like the ST compiler; methods and init routines have their own M_/I_ names.
    /// </summary>
    private string EntryLabel(IrFunction f) => f.Kind == IrFunctionKind.Function ? _names.Function(f.Name) + "_L0" : _names.Function(f.Name);

    /// <summary>A name of a local which is unique in the POU: its frame member (O10) or its start value table.</summary>
    private string UniqueLocalName(IrFunction f, string local)
    {
        if (_tableNames.TryGetValue((f.Name, local), out var known)) return known;
        var name = $"{_names.Function(f.Name)[2..]}_{local}";
        var pou = f.Owner is null ? _names.Function(f.Name) : _names.Struct(f.Owner);
        if (!_frameNames.TryGetValue(pou, out var names))
        {
            _frameNames[pou] = names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (f.Owner is { } owner && _structs[owner] is { IecExportName: not null } adapter)
            {
                foreach (var field in adapter.Fields)
                {
                    names.Add(_names.Field(owner, field.Name));
                    if (field.Port is IrPortKind.In or IrPortKind.Out) names.Add(XProNames.IecSlot(field.Name));
                }
            }
        }

        // An ST adapter emits the frame members as VAR_TEMP, where double underscores are invalid (X5).
        if (f.Owner is not null && _structs[f.Owner].IecExportName is not null)
        {
            while (name.Contains("__", StringComparison.Ordinal)) name = name.Replace("__", "_", StringComparison.Ordinal);
        }

        var candidate = name;
        for (var i = 1; !names.Add(candidate); i++) candidate = $"{name}_c{i}";
        _tableNames[(f.Name, local)] = candidate;
        return candidate;
    }

    private void EmitFunction(IrFunction f, string pou)
    {
        _fn = f;
        _label = EntryLabel(f);
        if (_options.Optimizations.HasFlag(OptimizationPasses.Peephole)) _peepholeLines = [];

        Line();
        Line(f.Kind == IrFunctionKind.Init
            ? $"; init of {f.Owner}: initial values and reference bindings of the instances it declares"
            : $"; {f.Kind.ToString().ToLowerInvariant()} {f.Name}({string.Join(", ", f.Parameters.Select(p => $"{p.Type} {p.Name}"))}) : {f.ReturnType}");
        if (!_inAdapter) Line("P     61");
        if (f.IsVirtual)
        {
            EmitLabel(_names.VirtualEntry(f.Name));
            Ins("POP", "1", "entry through an interface: CAI left the label number in A0 -> A0 = this");
        }

        EmitLabel(_label);
        Ins("LINK", FrameSize(f, pou), f.Kind == IrFunctionKind.Function ? "X = parameter block" : "X = this");
        if (_inAdapter && IsTaktEntry(f))
        {
            EmitLabel($"{_label}_body");
        }

        for (var i = f.StackArguments - 1; i >= 0; i--)   // O15: LINK took the address, the last argument is in A0 (X9)
        {
            Store(new IrLocalPlace(f.Locals[i].Name, f.Locals[i].Type));
            if (i > 0) Ins("POP", "1");
            else MarkKept(f.Locals[i].Type);
        }

        var block = BlockName(f);
        // D-063: implementations of an interface method share its block, and a nested call to another one relies on it.
        // They therefore restore it as soon as they hold their own copies of the parameters; the others before returning.
        // The same holds for a method that a nested activation in another instance can enter (R3-02).
        var copies = f.SavesParameters ? f.Body.TakeWhile(s => IsParameterCopy(s, block)).Count() : -1;
        for (var i = 0; i < f.Body.Length; i++)
        {
            if (i == copies) RestoreDefaults(block);
            EmitStmt(f.Body[i]);
        }

        if (copies == f.Body.Length) RestoreDefaults(block);

        EmitLabel($"{_label}_end", inner: !_inAdapter);
        if (!f.SavesParameters && _resting.ContainsKey(block))
        {
            _fn = f;
            var hasResult = f.ReturnType is not (null or IrVoidType);
            if (hasResult) Ins("NXT", "", "keep the result in A0 while the defaults are restored");
            RestoreDefaults(block);
            if (hasResult) Ins("PRV");
        }

        Ins("ULNK");
        Line("RET");
        if (!_inAdapter) Line("E     61");
        FlushPeephole();
    }

    private static bool IsTaktEntry(IrFunction f) => f.Kind == IrFunctionKind.Method && f.Name.EndsWith(".Takt", StringComparison.Ordinal);

    private string Label(int id) => $"{_label}_L{id}";

    private void EmitStmt(IrStmt s)
    {
        switch (s)
        {
            case IrSourceLine l:
                Line($"; {l.Text}");
                break;

            case IrAssign { Target.Type: IrStringType } a:
                AssignString(a.Target, a.Value);
                break;

            case IrAppendStringLiteral a:
                AppendAtTerminator(a.Target, a.PrefixLength, a.Suffix);
                break;
            case IrAppendStringVariable a:
                AppendAtTerminator(a.Target, a.PrefixLength, new IrLoad(a.Source));
                break;
            case IrAppendStringValue a:
                AppendAtTerminator(a.Target, a.PrefixLength, a.Value);
                break;

            case IrAssign { Target.Type: IrStructType { IsData: true } } a:
                if (a.Value is not IrLoad { Place: var source })
                {
                    Error(NotSupported, At, $"a struct value computed by {a.Value.GetType().Name}");
                    break;
                }

                CheckDepth(Math.Max(1 + AddressDepth(source), 2 + AddressDepth(a.Target)));
                CopyStruct(source, () => Address(a.Target), a.Target.Type);
                break;

            case IrAssign { Target: IrLocalPlace destination, Value: IrLoad { Place: IrLocalPlace scalarSource } }
                when _options.Optimizations.HasFlag(OptimizationPasses.CommonSubexpressions)
                    && destination.Type is IrScalarType { IsWide: false } && destination.Type == scalarSource.Type
                    && LocalName(_fn, destination.Name) == LocalName(_fn, scalarSource.Name):
                // O10 already allocated the two values to the same frame member.
                _m.Optimization?.Add("O11", "elided-copies");
                break;

            case IrAssign { Value: IrCall timer } a when _functions[timer.Function].StackArguments > 0:   // O16
                CheckDepth(Math.Max(timer.Arguments.Select((x, i) => i + Depth(x)).Max(), timer.Arguments.Length + AddressDepth(timer.Receiver!)));
                _bottom = true;
                EmitExpr(timer);
                Store(a.Target);
                MarkKept(a);
                break;

            case IrAssign a:
                CheckDepth(Math.Max(Depth(a.Value), Width(a.Value.Type) + AddressDepth(a.Target)));
                _bottom = true;
                EmitExpr(a.Value);
                Store(a.Target);
                MarkKept(a);
                break;

            case IrEval { Expression: IrCall shared } when _functions[shared.Function].StackArguments > 0:
                CheckDepth(Math.Max(shared.Arguments.Select((a, i) => i + Depth(a)).Max(), shared.Arguments.Length + AddressDepth(shared.Receiver!)));
                EmitExpr(shared);
                break;

            case IrEval e:
                CheckDepth(Depth(e.Expression));   // TKT-16: a call statement has arguments too
                _bottom = true;
                EmitExpr(e.Expression);
                break;

            case IrInitArray c:
                if (_inAdapter || !_zeroTables.TryGetValue((_fn.Name, c.Target.Name), out var zero))
                {
                    Error(NotSupported, At, $"local array '{c.Target.Name}' in a method of an [IecExport] type");
                    break;
                }

                // Block move from the zero table (pattern of the ST compiler for VAR_TEMP initial values, X0).
                Ins("LD", "0", c.Values.IsEmpty ? $"{c.Target.Name} = 0: source index" : $"{c.Target.Name} = [start values]: source index");
                Ins("SRC", $"byte {zero.Table}");
                Ins("LEAY", $"byte {LocalName(_fn, c.Target.Name)}[0]", "target: first byte of the local array");
                Ins("LD", Num(zero.Bytes), "number of bytes");
                Ins("MOV", "%X0");
                break;

            case IrLabel l:
                EmitLabel(Label(l.Id), inner: !_inAdapter);
                break;

            case IrJump j:
                Ins("JMP", Label(j.Target));
                break;

            case IrJumpIfFalse j:
                CheckDepth(Depth(j.Condition));
                _bottom = true;
                EmitExpr(j.Condition);
                // D-069: a negated condition jumps when the value is not zero, without the NEG
                if (RemoveLastNeg()) Ins("JMD", Label(j.Target), "jump if true of the negated value");
                else Ins("JMC", Label(j.Target), "jump if false");
                break;

            case IrReturn r:
                if (r.Value is not null)
                {
                    CheckDepth(Depth(r.Value));
                    _bottom = true;
                    EmitExpr(r.Value);
                }

                Ins("JMP", $"{_label}_end", "return (value in A0)");
                break;
        }
    }

    /// <summary>
    /// Copy of a data structure (D-049): a block move of <c>__sizeof</c> bytes. <c>SRC</c> takes the source and <c>MOV</c> the
    /// target as an index to the zone <c>%X0</c>, which starts at absolute address 0, so the byte addresses from LEA, LEAX,
    /// LEAY or a reference work for every place (the pattern of D-036 with a memory source instead of a table).
    /// </summary>
    private void CopyStruct(IrPlace source, Action target, IrType type)
    {
        Address(source);
        Ins("SRC", "byte %X0", "copy: source");
        target();
        Ins("LD", $"__sizeof({TypeName(type, At)})", "bytes");
        Ins("MOV", "%X0", "copy: target");
    }

    // --- strings (D-050, experiment X14) ------------------------------------------------------------

    /// <summary>
    /// <c>target = value</c> for a string, as the ST compiler does it: clear the target (a zero byte), make it the destination
    /// with its capacity (<c>DST</c>), append the value (<c>SCON</c> …, longer text is cut at the capacity), <c>PDST</c>.
    /// </summary>
    private void AssignString(IrPlace target, IrExpr value)
    {
        if (value is IrLoad { Place: var source } && source == target) return;
        var text = (IrStringType)target.Type;
        if (text.IsTracked)
        {
            CheckDepth(Math.Max(4, 2 + AddressDepth(target)));
            BuildTrackedString(() => Address(target), text, value);
        }
        else
        {
            BuildString(() => Address(target), text.Capacity, value);
        }
    }

    private void BuildTrackedString(Action rawAddress, IrStringType target, IrExpr value)
    {
        // Native string operations are written into a fresh buffer sized for their full result by lowering.
        var operands = value switch
        {
            IrStringConcat concat => concat.Parts,
            IrStringOp operation => operation.Arguments,
            _ => [value],
        };

        if (value is IrConst literal && ByteString.LengthOf(literal.Value) is int literalLength)
        {
            Const(new IrConst(IrTypes.Bool, literalLength > target.Capacity));
        }
        else if (value is IrLoad or IrStringConcat)
        {
            CheckDepth(operands.Max(operand => Depth(operand)) + 2);
            foreach (var (operand, index) in operands.Select((operand, index) => (operand, index)))
            {
                if (operand is IrConst part && ByteString.LengthOf(part.Value) is int partLength)
                    Ins("LD", $"dint {Num(partLength)}");
                else
                {
                    StringAddress(operand);
                    Ins("SLEN");
                }
                if (index != 0) Ins("ADD");
            }
            Ins("GT", Num(target.Capacity), "text exceeds the destination capacity");
        }
        else if (value is IrStringOp or IrConvert)
        {
            Const(new IrConst(IrTypes.Bool, false));
        }
        else
        {
            Error(NotSupported, At, $"tracking a string value computed by {value.GetType().Name}");
            return;
        }

        foreach (var source in operands.Where(operand => operand.Type is IrStringType { IsTracked: true }))
        {
            StringFlag(source);
            Ins("OR");
        }
        Ins("AND", "1", "encode the Truncated flag in bit 0");
        rawAddress();
        Ins("WRI");
        BuildString(() => StringTextAddress(rawAddress, target), target.Capacity, value);
    }

    private void StringFlag(IrExpr value)
    {
        if (value is IrLoad { Place: var place })
        {
            Address(place);
            Ins("LDI", "", "read the tracked string flag byte");
            Ins("AND", "1");
            Ins("EQ", "0");
            Ins("NEG");
        }
        else if (value is IrConst)
        {
            Const(new IrConst(IrTypes.Bool, false));
        }
        else
        {
            Error(NotSupported, At, $"reading Truncated from {value.GetType().Name}");
        }
    }

    private void BuildString(Action address, int capacity, IrExpr value)
    {
        Ins("LD", "0", "empty string");
        address();
        Ins("WRI");
        address();
        Ins("LD", Num(capacity));
        Ins("DST", "", "string destination");
        AppendString(value);
        Ins("PDST");
    }

    private void AppendAtTerminator(IrPlace target, IrLocalPlace prefixLength, IrExpr suffix)
    {
        CheckDepth(Math.Max(AddressDepth(target), 3));
        StringTextAddress(() => Address(target), (IrStringType)target.Type);
        Load(prefixLength);
        Ins("ADD", "", "address of the existing terminator");
        Ins("LD", $"dint {Num(((IrStringType)target.Type).Capacity)}");
        Load(prefixLength);
        Ins("SUB", "", "remaining string capacity");
        Ins("DST", "", "string destination at the terminator");
        AppendString(suffix);
        Ins("PDST");
    }

    /// <summary>Appends a string value to the current destination.</summary>
    private void AppendString(IrExpr value)
    {
        switch (value)
        {
            case IrConst or IrLoad:
                StringAddress(value);
                Ins("SCON");
                break;
            case IrStringConcat c:
                foreach (var part in c.Parts) AppendString(part);
                break;
            case IrStringOp op:
                StringOp(op);
                break;
            case IrConvert { Explicit: true, Type: IrStringType } toString:
                CheckDepth(Depth(toString.Operand));
                EmitExpr(toString.Operand);
                // R3-01: an intermediate of byte or ushort may be negative, R3-05: one of sbyte or short may leave its
                // range; a stored value is extended to 32 bits and prints the same as DINT
                var textOf = toString.Operand.Type is IrScalarType { Kind: IrScalar.Byte or IrScalar.UShort or IrScalar.SByte or IrScalar.Short }
                    ? IrTypes.Int : toString.Operand.Type;
                Ins("SCNV", $"${(StringCode(textOf) << 8) | 0x30:X4}", $"{textOf}_TO_STRING");
                break;
            case IrIecFnCall fn:
                IecFunctionCall(fn);
                Ins("SCON", "", "result of the function");
                break;
            case IrCall call:
                Call(call);
                if (call.Type is IrStringType { IsTracked: true }) Ins("ADD", "1");
                Ins("SCON", "", "result of the function (address in A0)");
                break;
            case IrInterfaceCall call:
                InterfaceCall(call);
                if (call.Type is IrStringType { IsTracked: true }) Ins("ADD", "1");
                Ins("SCON", "", "result of the interface method (address in A0)");
                break;
            default:
                Error(NotSupported, At, $"a string value computed by {value.GetType().Name}");
                break;
        }
    }

    /// <summary>Address of a string operand: a constant (#data) or a place.</summary>
    private void StringAddress(IrExpr e)
    {
        switch (e)
        {
            case IrConst { Value: string or ByteString } literal:
                Ins("LEA", StringLabel(literal.Value));
                break;
            case IrLoad l:
                StringTextAddress(() => Address(l.Place), (IrStringType)e.Type);
                break;
            case IrStringSuffix suffix:
                StringAddress(suffix.Source);
                EmitExpr(suffix.Offset);
                Ins("ADD", "", "end of the string");
                break;
            default:
                Error(NotSupported, At, $"a string operand {e.GetType().Name}");
                break;
        }
    }

    /// <summary>Address of the text bytes within a string object, skipping its tracked flag when present.</summary>
    private void StringTextAddress(Action rawAddress, IrStringType type)
    {
        rawAddress();
        if (type.IsTracked)
        {
            Ins("LD", "1");
            Ins("ADD", "", "skip tracked-string truncation flag");
        }
    }

    private static int StringStorageSize(IrStringType type) => type.Capacity + 1 + (type.IsTracked ? 1 : 0);

    private string StringLabel(object text)
    {
        var bytes = ByteString.Encode(text);
        var index = _stringData.FindIndex(d => d.Bytes.AsSpan().SequenceEqual(bytes));
        if (index >= 0) return _stringData[index].Label;
        var label = _names.OffsetCell($"S_str{_stringData.Count}");
        _stringData.Add((label, bytes));
        return label;
    }

    /// <summary>IEC string instructions (X14); positions are 1-based in Takt/IEC, the instructions take 0-based (SUB 1).</summary>
    private void StringOp(IrStringOp op)
    {
        var a = op.Arguments;
        void Position(IrExpr p)
        {
            EmitExpr(p);
            if (!op.ZeroBased) Ins("SUB", "1", "1-based position");
        }
        // D-056: scalar operand i is evaluated above the i operands before it (fallback check after the split)
        for (var i = 0; i < a.Length; i++)
            CheckDepth((a[i].Type is IrStringType ? StringOperandDepth(a[i]) : Depth(a[i])) + i);
        switch (op.Function)
        {
            case "LEN": StringAddress(a[0]); Ins("SLEN"); break;
            case "TRUNCATED": StringFlag(a[0]); break;
            case "FIND": StringAddress(a[0]); StringAddress(a[1]); Ins("SFND"); break;
            case "LEFT": StringAddress(a[0]); EmitExpr(a[1]); Ins("SLFT"); break;
            case "RIGHT": StringAddress(a[0]); EmitExpr(a[1]); Ins("SRGT"); break;
            case "MID": StringAddress(a[0]); EmitExpr(a[1]); Position(a[2]); Ins("SMID"); break;
            case "INSERT": StringAddress(a[0]); StringAddress(a[1]); Position(a[2]); Ins("SINS"); break;
            case "DELETE": StringAddress(a[0]); EmitExpr(a[1]); Position(a[2]); Ins("SDEL"); break;
            case "REPLACE": StringAddress(a[0]); StringAddress(a[1]); EmitExpr(a[2]); Position(a[3]); Ins("SREP"); break;
            default: Error(NotSupported, At, $"string function {op.Function}"); break;
        }
    }

    /// <summary>IEC type code of SCNV (X14): the high byte of a conversion is the source type, the low byte the target.</summary>
    private int StringCode(IrType type)
    {
        switch (type)
        {
            case IrScalarType s:
                return s.Kind switch
                {
                    IrScalar.Bool => 0x00,
                    IrScalar.Byte => 0x08,
                    IrScalar.SByte => 0x09,
                    IrScalar.UShort => 0x0A,
                    IrScalar.Short => 0x0B,
                    IrScalar.UInt => 0x0C,
                    IrScalar.Int => 0x0D,
                    IrScalar.Float => 0x1C,
                    IrScalar.Double => 0x1E,
                    IrScalar.Word => 0x2A,
                    IrScalar.DWord => 0x2C,
                    IrScalar.Date => 0x31,
                    IrScalar.DateAndTime => 0x32,
                    IrScalar.Time => 0x33,
                    _ => 0x34,
                };
            default:
                Error(NotSupported, At, $"a conversion between string and {type}");
                return 0;
        }
    }

    /// <summary>Call of an IEC FUNCTION: inputs into its instance (a string is copied), CAL; the result is in A0.</summary>
    private void IecFunctionCall(IrIecFnCall fn, bool bottom = false)
    {
        if (!bottom) Ins("NXT", "", "arguments on the next user stack");
        for (var i = 0; i < fn.Arguments.Length; i++)
        {
            var (input, value) = fn.Arguments[i];
            var operand = $"__Instance__{fn.Pou}~{input}";
            if (i < fn.InputTypes.Length && fn.InputTypes[i] is IrStringType s)
            {
                BuildString(() => Ins("LEA", operand), s.Capacity, value);
                continue;
            }

            _bottom = true;
            EmitExpr(value);
            Ins("WR", operand);
        }

        if (!bottom) Ins("PRV");
        Ins("LEA", $"__Instance__{fn.Pou}");
        Ins("CAL", $"{fn.Pou}_L0", $"IEC function {fn.Pou}, result in A0");
    }

    /// <summary>Argument into the parameter block: a value, a struct copied by value (D-049) or a string (D-050).</summary>
    private void WriteArgument(IrExpr argument, string operand, IrType? parameterType = null)
    {
        if (parameterType is IrStringType s)
        {
            if (s.IsTracked) BuildTrackedString(() => Ins("LEA", operand), s, argument);
            else BuildString(() => Ins("LEA", operand), s.Capacity, argument);
            return;
        }

        if (argument.Type is IrStructType { IsData: true })
        {
            if (argument is IrLoad { Place: var source }) CopyStruct(source, () => Ins("LEA", operand), argument.Type);
            else Error(NotSupported, At, $"a struct argument computed by {argument.GetType().Name}");
            return;
        }

        _bottom = true;                     // each argument starts on an empty bank (the next one, or a bottom one)
        EmitExpr(argument);
        Ins("WR", operand);
    }

    /// <summary>Static zero instance of a data structure (declared before the code, never written), D-049.</summary>
    private string ZeroInstance(IrType type)
    {
        var typeName = TypeName(type, At);
        var index = _zeroInstances.FindIndex(z => z.Type == typeName);
        if (index >= 0) return _zeroInstances[index].Name;
        var name = _names.OffsetCell($"Z_{typeName}");
        _zeroInstances.Add((name, typeName));
        return name;
    }

    private void CheckDepth(int depth)
    {
        if (depth > StackLevels) Error(ExpressionTooDeep, At, depth);
    }

    /// <summary>
    /// Operand stack levels an expression needs (limit 8, TK9002). Arguments of calls are evaluated in the next user stack
    /// bank (<c>NXT</c>), which has 8 levels of its own, so every argument is checked on its own (TKT-16); the receiver and
    /// the result use the current bank. Inputs of an IEC function block are written in the current bank.
    /// </summary>
    /// <summary>Stack levels a value occupies: 2 for the 64-bit LREAL types DATE and DATE_AND_TIME (D-047), else 1.</summary>
    private static int Width(IrType type) => type is IrScalarType { IsWide: true } ? 2 : 1;

    private static int Depth(IrExpr e) => e switch
    {
        IrUnary { Op: IrUnaryOp.IsFinite } => 2,
        IrUnary { Op: IrUnaryOp.LimitElapsed } u => Math.Max(Depth(u.Operand), 2),
        IrUnary { Op: IrUnaryOp.IsNaN or IrUnaryOp.IsInfinity } => 3,
        IrBinary b => Math.Max(Depth(b.Left), Depth(b.Right) + Width(b.Left.Type)),
        IrUnary { Op: IrUnaryOp.Negate, Type: IrScalarType { Kind: IrScalar.Float } } u => Depth(u.Operand) + 1,
        IrUnary { Op: IrUnaryOp.BitNot } u when NarrowMask(u.Type) is not null => Math.Max(Depth(u.Operand), 2),
        IrUnary u => Depth(u.Operand),
        IrConvert { Explicit: true } c => Math.Max(Depth(c.Operand), ConvertDepth(c.Operand.Type, c.Type)),
        IrConvert c => Math.Max(Depth(c.Operand), Width(c.Type)),
        IrIndexCheck ic => Depth(ic.Operand),
        IrEdge edge => Depth(edge.Operand),
        IrLoad l => Math.Max(Width(l.Type), AddressDepth(l.Place) + Width(l.Type) - 1),
        IrAddressOf a => Math.Max(1, AddressDepth(a.Place)),
        IrCall c => Max(Width(c.Type), c.Receiver is { } r ? AddressDepth(r) : 0, ArgumentsDepth(c.Arguments)),
        IrInterfaceCall ic => Max(2, AddressDepth(ic.Reference) + 1, ArgumentsDepth(ic.Arguments)),
        IrIecFnCall fn => Max(Width(fn.Type), ArgumentsDepth(fn.Arguments.Select(a => a.Value))),
        IrIecFbCall fb => Max(Math.Max(1, AddressDepth(fb.Instance)),
            fb.Inputs.Select(i => Math.Max(Depth(i.Value), Width(i.Value.Type) + (fb.InstanceAddress is null ? Math.Max(1, AddressDepth(fb.Instance)) : 3)))
                .DefaultIfEmpty(0).Max()),
        IrIecInstanceInit init => Math.Max(1, AddressDepth(init.Instance)),
        IrStringOp op => StringOpDepth(op),
        _ => Width(e.Type),
    };

    /// <summary>
    /// TaktFuzz N-005: operand i of a string function is evaluated above the i operands before it, a string operand as its
    /// address (<see cref="StringOperandDepth"/>), so <c>len(a[(i ^ b[j]) &amp; 3])</c> counts the levels of its index.
    /// </summary>
    private static int StringOpDepth(IrStringOp op) =>
        Max([Width(op.Type), .. op.Arguments.Select((a, i) => i + (a.Type is IrStringType ? StringOperandDepth(a) : Depth(a)))]);

    /// <summary>Levels of a string operand: its address; the offset of a tracked string is added on top of it (2).</summary>
    private static int StringOperandDepth(IrExpr e) => e switch
    {
        IrLoad l => Math.Max(l.Type is IrStringType { IsTracked: true } ? 2 : 1, AddressDepth(l.Place)),
        IrStringSuffix suffix => Math.Max(StringOperandDepth(suffix.Source), 1 + Depth(suffix.Offset)),
        _ => 1,
    };

    /// <summary>Levels an explicit conversion needs (see <see cref="ConvertExplicit"/>).</summary>
    private static int ConvertDepth(IrType from, IrType to) => (from, to) switch
    {
        (_, IrScalarType { Kind: IrScalar.Date }) when from is not IrScalarType { Kind: IrScalar.Date } => 4, // value + 86400.0
        (_, IrScalarType { IsWide: true }) or (IrScalarType { IsWide: true }, _) => 2,
        (_, IrScalarType { Kind: IrScalar.Byte or IrScalar.UShort or IrScalar.Word }) => 2,               // value + mask
        _ => 1,
    };

    private static int ArgumentsDepth(IEnumerable<IrExpr> arguments) => arguments.Select(Depth).DefaultIfEmpty(0).Max();

    private static int Max(params int[] values) => values.Max();

    private static int AddressDepth(IrPlace p) => p switch
    {
        IrDerefPlace d => Depth(d.Pointer),
        IrElementPlace e when e.Array.Type is IrSliceType => Math.Max(3, 1 + Depth(e.Index)),
        IrElementPlace { Index: not IrConst } e => Math.Max(1 + Depth(e.Index), AddressDepth(e.Array)),
        IrElementPlace { Array: IrThisPlace } => 2,             // this, then the constant index
        // member of an instance behind a reference (D-043): instance address, then the offset cell
        IrFieldPlace or IrElementPlace when ReferenceRoot(p) is { } root => Depth(root.Pointer) + 1,
        IrFieldPlace f => AddressDepth(f.Base),
        IrElementPlace e => AddressDepth(e.Array),
        _ => 0,
    };

    /// <summary>The dereferenced instance at the root of a member path with constant indices only, or null.</summary>
    private static IrDerefPlace? ReferenceRoot(IrPlace p)
    {
        while (p is IrFieldPlace or IrElementPlace)
        {
            if (p is IrElementPlace { Index: not IrConst } || p is IrElementPlace { Array.Type: IrSliceType }) return null;
            p = p is IrFieldPlace f ? f.Base : ((IrElementPlace)p).Array;
        }

        return p is IrDerefPlace { Type: IrStructType { IsIec: false } } d ? d : null;
    }

    // --- expressions -------------------------------------------------------------------------------

    private void EmitExpr(IrExpr e)
    {
        // D-064: nothing of the caller's expression is waiting on the stack bank when e is the first thing evaluated in
        // a statement (or in an argument). The flag is taken here, so it never outlives the expression it was set for.
        var bottom = _bottom;
        _bottom = false;
        switch (e)
        {
            case IrConst c:
                Const(c);
                break;
            case IrLoad l:
                Load(l.Place);
                break;
            case IrAddressOf a:
                Address(a.Place);
                break;
            case IrMethodLabel m:
                Ins("LD", $"udint __indx({_names.VirtualEntry(m.Function)})", $"label number of {m.Function}");
                break;
            case IrUnary { Op: IrUnaryOp.BitNot } u:
                _bottom = bottom;
                EmitExpr(u.Operand);
                Ins("NEG", "", "~ (all 32 bits)");
                Mask(u.Type);
                break;
            case IrUnary { Op: IrUnaryOp.Not } u:
                _bottom = bottom;
                EmitExpr(u.Operand);
                Ins("NEG", "", "logical not (bool = all bits)");
                break;
            case IrUnary { Op: IrUnaryOp.IsNaN or IrUnaryOp.IsFinite or IrUnaryOp.IsInfinity } u:
                EmitRealClassification(u);
                break;
            case IrUnary { Op: IrUnaryOp.LimitElapsed } u:
                _bottom = bottom;
                EmitExpr(u.Operand);
                Ins("LD", "udint 2147483647");
                Ins("MIN", "", "elapsed(): unsigned, stops at the largest time");
                break;
            case IrUnary { Op: IrUnaryOp.Sin or IrUnaryOp.Cos or IrUnaryOp.Tan or IrUnaryOp.Asin or IrUnaryOp.Acos or IrUnaryOp.Atan or IrUnaryOp.Sqrt or IrUnaryOp.Exp or IrUnaryOp.Ln or IrUnaryOp.Log or IrUnaryOp.Abs } u:
            {
                _bottom = bottom;
                EmitExpr(u.Operand);
                var wide = u.Type is IrScalarType { Kind: IrScalar.Double };
                var (single, double_, text) = u.Op switch
                {
                    IrUnaryOp.Sin => ("SIN", "SIND", "sine"),
                    IrUnaryOp.Cos => ("COS", "COSD", "cosine"),
                    IrUnaryOp.Tan => ("TAN", "TAND", "tangent"),
                    IrUnaryOp.Asin => ("ASN", "ASND", "arc sine"),
                    IrUnaryOp.Acos => ("ACS", "ACSD", "arc cosine"),
                    IrUnaryOp.Atan => ("ATN", "ATND", "arc tangent"),
                    IrUnaryOp.Exp => ("EXP", "EXPD", "e to the power"),
                    IrUnaryOp.Ln => ("LN", "LND", "natural logarithm"),
                    IrUnaryOp.Log => ("LOG", "LOGD", "decimal logarithm"),
                    IrUnaryOp.Abs when u.Type is not IrScalarType { Kind: IrScalar.Float or IrScalar.Double } => ("ABSL", "ABSL", "absolute value (int)"),
                    IrUnaryOp.Abs => ("ABS", "ABSD", "absolute value"),
                    _ => ("SQR", "SQRD", "square root"),
                };
                Ins(wide ? double_ : single, "", text);
                break;
            }
            case IrUnary { Type: IrScalarType { Kind: IrScalar.Float } } u:
                Ins("LD", "real 0.0");
                EmitExpr(u.Operand);
                Ins("SUF", "", "0.0 - x");
                break;
            case IrUnary { Op: IrUnaryOp.RoundDouble } u:
                _bottom = bottom;
                EmitExpr(u.Operand);
                Ins("RNDD", "", "round lreal to whole units");
                break;
            case IrUnary { Op: IrUnaryOp.FloorDouble } u:
                _bottom = bottom;
                EmitExpr(u.Operand);
                Ins("FLOD", "", "round lreal down to whole units");
                break;
            case IrUnary { Type: IrScalarType { Kind: IrScalar.Double } } u:
                _bottom = bottom;
                EmitExpr(u.Operand);
                Ins("CSGD", "", "change sign (lreal, X16)");
                break;
            case IrUnary u:
                _bottom = bottom;
                EmitExpr(u.Operand);
                Ins("CSGL", "", "change sign");
                break;
            case IrBinary { Left.Type: IrStringType } sb:
                StringAddress(sb.Left);
                StringAddress(sb.Right);
                Ins("SCMP", "", "compare strings");
                switch (sb.Op)
                {
                    case IrBinaryOp.Eq: Ins("EQ", "0"); break;
                    case IrBinaryOp.Ne: Ins("EQ", "0"); Ins("NEG"); break;
                    case IrBinaryOp.Lt: Ins("LTS", "0"); break;
                    case IrBinaryOp.Gt: Ins("GTS", "0"); break;
                    case IrBinaryOp.Le: Ins("GTS", "0"); Ins("NEG", "", "<="); break;
                    default: Ins("LTS", "0"); Ins("NEG", "", ">="); break;
                }

                break;
            case IrStringOp { Function: "LEN" or "FIND" or "TRUNCATED" } so:
                StringOp(so);
                break;
            case IrConvert { Explicit: true, Operand.Type: IrStringType } fromString:
                StringAddress(fromString.Operand);
                Ins("SCNV", $"${(StringCode(fromString.Type) | 0x3000):X4}", $"STRING_TO_{fromString.Type}");
                Extend(fromString.Type);
                if (fromString.Type is IrScalarType { Kind: IrScalar.Bool })
                {
                    // SCNV gives 1, but true is all bits: NEG, EQ and XOR rely on it (TaktFuzz N-023)
                    Ins("EQ", "0");
                    Ins("NEG");
                }
                break;
            case IrBinary b:
                _bottom = bottom;
                EmitExpr(b.Left);
                EmitExpr(b.Right);
                Binary(b);
                break;
            case IrConvert { Explicit: true, Operand.Type: IrScalarType from, Type: IrScalarType to } c:
                _bottom = bottom;
                EmitExpr(c.Operand);
                ConvertExplicit(from, to);
                break;
            case IrConvert c:
                _bottom = bottom;
                EmitExpr(c.Operand);
                Convert(c.Operand.Type, c.Type);
                break;
            case IrEdge edge:
                _bottom = bottom;
                EmitExpr(edge.Operand);
                Ins("LETX", Direct(edge.State)!.Value.Operand, "rising edge, the previous value is kept in the instance (D-066)");
                break;
            case IrIndexCheck ic:
                _bottom = bottom;
                EmitExpr(ic.Operand);
                Ins("RCHK", Num(ic.Length - 1), "range check of one dimension (D-054)");
                break;
            case IrCall c:
                Call(c, bottom);
                break;
            case IrInterfaceCall ic:
                InterfaceCall(ic, bottom);
                break;
            case IrIecFbCall fb:
                IecFbCall(fb);
                break;
            case IrIecInstanceInit init:
                Address(init.Instance);
                Ins("CAL", $"{init.Pou}__InstanceInit__");
                break;
            case IrIecFnCall fn:
                IecFunctionCall(fn, bottom);
                break;
            default:
                Error(NotSupported, At, $"expression {e.GetType().Name}");
                break;
        }
    }

    private void Const(IrConst c)
    {
        switch (c.Value)
        {
            case bool b:
                Ins("LD", $"bool {(b ? "-1" : "0")}", b ? "true" : "false");
                break;
            case long v when c.Type is IrScalarType { Kind: IrScalar.Float }:
                LoadReal(v);
                break;
            case long v when c.Type is IrScalarType { Kind: IrScalar.Double }:
                LoadDouble(v);
                break;
            case long v:
                // 16/8-bit values are kept as 32-bit (short sign-extended, byte/ushort zero-extended), D-030.
                var type = c.Type switch
                {
                    IrScalarType { Kind: IrScalar.SByte or IrScalar.Short or IrScalar.Int } => "dint",
                    IrScalarType { Kind: IrScalar.Time } => "time",
                    IrScalarType { Kind: IrScalar.TimeOfDay } => "tod",
                    _ => "udint",
                };
                Ins("LD", $"{type} {Num(v)}");
                break;
            case double d when c.Type is IrScalarType { Kind: IrScalar.Double }:
                LoadDouble(d);
                break;
            case double d when c.Type is IrScalarType { IsWide: true } wide:
                // LREAL seconds since 1970-01-01, as the ST compiler loads them (X13): LDQ date 1795478400
                Ins("LDQ", $"{(wide.Kind == IrScalar.Date ? "date" : "dt")} {Seconds(d)}");
                break;
            case double d:
                LoadReal(d);
                break;
        }
    }

    private void LoadReal(double value)
    {
        var single = (float)value;
        var bits = BitConverter.SingleToUInt32Bits(single);
        if (!float.IsFinite(single) || float.IsSubnormal(single) || bits == 0x8000_0000)
        {
            // Preserve the exact IEEE bits for subnormals, signed zero, NaN, and infinities.
            Ins("LD", $"udint ${bits:X8}", $"REAL {Real(single)}");
        }
        else
        {
            Ins("LD", $"real {Real(single)}");
        }
    }

    /// <summary>
    /// double constant (D-053, X16): an integer as <c>LDQ lreal 3.0</c>, which MosaicL reads exactly; any other value from its
    /// IEEE bytes. MosaicL reads the shortest round-trip text of about one fractional value in six one unit in the last place
    /// off (<c>154.8820325</c>, <c>0.274312884480</c>; R3-09), and ST writes 15 digits, which can lose the last bit too.
    /// A negative zero is loaded as such (ST normalizes it to 0).
    /// </summary>
    private void LoadDouble(double value)
    {
        if (!double.IsFinite(value) || Math.Abs(value) >= 9007199254740992.0 || value != Math.Floor(value))
        {
            // LREAL occupies 8 little-endian bytes (D-036, D-053). Load its bytes as a qword,
            // avoiding undocumented LDQ spellings and any dependence on two-word stack order.
            var bits = BitConverter.DoubleToInt64Bits(value);
            var rawBits = unchecked((ulong)bits);
            var bytes = Enumerable.Range(0, sizeof(long))
                .Select(i => (byte)(rawBits >> (i * 8)))
                .ToArray();
            var index = _specialRealData.FindIndex(d => d.Bytes.AsSpan().SequenceEqual(bytes));
            var label = index >= 0 ? _specialRealData[index].Label : _names.OffsetCell($"R_lreal{_specialRealData.Count}");
            if (index < 0) _specialRealData.Add((label, bytes));
            Ins("LEA", label, "address of exact LREAL bytes");
            Ins("LDIQ", "", "load raw IEEE LREAL");
            return;
        }

        Ins("LDQ", $"lreal {DoubleText(value)}");
    }

    /// <summary>
    /// Classify the captured REAL/LREAL by its IEEE exponent and significand bits. The operand is a lowering-created
    /// local so its source expression has already been evaluated exactly once; reading its bytes does not use FP compares.
    /// </summary>
    private void EmitRealClassification(IrUnary expression)
    {
        if (expression.Operand is not IrLoad { Place: IrLocalPlace local }
            || local.Type is not IrScalarType { Kind: IrScalar.Float or IrScalar.Double } real)
        {
            Error(NotSupported, At, $"{expression.Op} without a captured REAL/LREAL local");
            return;
        }

        var isDouble = real.Kind == IrScalar.Double;
        var exponentMask = isDouble ? "udint $7FF00000" : "udint $7F800000";
        var fractionMask = isDouble ? "udint $000FFFFF" : "udint $007FFFFF";

        void LoadWord(bool high)
        {
            Address(local);
            if (high)
            {
                Ins("LD", "udint 4");
                Ins("ADD", "", "high 32-bit word of LREAL");
            }
            Ins("LDIL", "", "read raw IEEE word");
        }

        if (!isDouble && expression.Op == IrUnaryOp.IsNaN)
        {
            // D-069: NaN iff the bits without the sign are above those of the infinity
            LoadWord(high: false);
            Ins("LD", "udint $7FFFFFFF");
            Ins("AND", "", "without the sign");
            Ins("LD", exponentMask);
            Ins("GT", "", "NaN: above the bits of infinity");
            return;
        }

        LoadWord(high: isDouble);
        Ins("LD", exponentMask);
        Ins("AND");
        Ins("LD", exponentMask);
        Ins("EQ");
        if (expression.Op == IrUnaryOp.IsFinite)
        {
            Ins("NEG", "", "finite iff exponent is not all ones");
            return;
        }

        LoadWord(high: isDouble);
        Ins("LD", fractionMask);
        Ins("AND");
        if (isDouble)
        {
            LoadWord(high: false);
            Ins("OR");
        }
        Ins("LD", "udint 0");
        Ins("EQ");
        if (expression.Op == IrUnaryOp.IsNaN) Ins("NEG", "", "NaN has nonzero significand");
        Ins("AND");
    }

    /// <summary>Shortest round-trip text of a double in the form of the ST compiler: 0.1, 2.0, -1.5E300, 1E-300.</summary>
    private static string DoubleText(double value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture).Replace("E+", "E", StringComparison.Ordinal);
        return text.Contains('.') || text.Contains('E') ? text : text + ".0";
    }

    /// <summary>LREAL seconds with millisecond resolution, without exponent (1795520332.35).</summary>
    private static string Seconds(double seconds) => seconds.ToString("0.###", CultureInfo.InvariantCulture);

    private void Binary(IrBinary b)
    {
        var operand = b.Left.Type as IrScalarType;
        if (b.Op == IrBinaryOp.Pow)
        {
            Ins(operand?.Kind == IrScalar.Double ? "POWD" : "POW", "", "power");
            return;
        }

        if (operand?.Kind == IrScalar.Double && b.Op is IrBinaryOp.Add or IrBinaryOp.Sub or IrBinaryOp.Mul or IrBinaryOp.Div)
        {
            // double arithmetic (X16): ADDF SUDF MUDF DIDF on two LREALs (two levels each)
            Ins(b.Op switch { IrBinaryOp.Add => "ADDF", IrBinaryOp.Sub => "SUDF", IrBinaryOp.Mul => "MUDF", _ => "DIDF" });
            return;
        }

        if (operand is { IsWide: true })
        {
            // DATE / DATE_AND_TIME: LREAL comparisons (X13: EQDF, LTDF; NEG negates the comparison result)
            switch (b.Op)
            {
                case IrBinaryOp.Eq: Ins("EQDF"); break;
                case IrBinaryOp.Ne: Ins("EQDF"); Ins("NEG"); break;
                case IrBinaryOp.Lt: Ins("LTDF"); break;
                case IrBinaryOp.Gt: Ins("GTDF"); break;
                case IrBinaryOp.Le: Ins("GTDF"); Ins("NEG", "", "<="); break;
                case IrBinaryOp.LeByEqualFlag: Ins("LTDF"); Ins("LD", "%S0.0", "equality flag of LTDF (D-062)"); Ins("OR", "", "<="); break;
                case IrBinaryOp.GeByEqualFlag: Ins("GTDF"); Ins("LD", "%S0.0", "equality flag of GTDF (D-062)"); Ins("OR", "", ">="); break;
                case IrBinaryOp.Ge: Ins("LTDF"); Ins("NEG", "", ">="); break;
                default: Error(NotSupported, At, $"operator {b.Op} on {operand}"); break;
            }

            return;
        }

        if (operand?.Kind == IrScalar.Float)
        {
            switch (b.Op)
            {
                case IrBinaryOp.Add: Ins("ADF"); break;
                case IrBinaryOp.Sub: Ins("SUF"); break;
                case IrBinaryOp.Mul: Ins("MUF"); break;
                case IrBinaryOp.Div: Ins("DIF"); break;
                case IrBinaryOp.Eq: Ins("EQF"); break;
                case IrBinaryOp.Ne: Ins("EQF"); Ins("NEG"); break;
                case IrBinaryOp.Lt: Ins("LTF"); break;
                case IrBinaryOp.Gt: Ins("GTF"); break;
                case IrBinaryOp.Le: Ins("GTF"); Ins("NEG", "", "<="); break;
                case IrBinaryOp.LeByEqualFlag: Ins("LTF"); Ins("LD", "%S0.0", "equality flag of LTF (D-062)"); Ins("OR", "", "<="); break;
                case IrBinaryOp.GeByEqualFlag: Ins("GTF"); Ins("LD", "%S0.0", "equality flag of GTF (D-062)"); Ins("OR", "", ">="); break;
                case IrBinaryOp.Ge: Ins("LTF"); Ins("NEG", "", ">="); break;
                default: Error(NotSupported, At, $"operator {b.Op} on float"); break;
            }

            return;
        }

        // R3-01: byte and ushort compute like int, so that a negative intermediate stays negative.
        var signed = operand?.ComputesSigned ?? false;
        switch (b.Op)
        {
            case IrBinaryOp.Add: Ins("ADD"); break;
            case IrBinaryOp.Sub: Ins("SUB"); break;
            case IrBinaryOp.Mul: Ins(signed ? "MULS" : "MUL"); break;
            case IrBinaryOp.Div: Ins(signed ? "DIVS" : "DIVL"); break;
            case IrBinaryOp.Rem: Ins(signed ? "MODS" : "MOD"); break;
            case IrBinaryOp.Eq: Ins("EQ"); break;
            case IrBinaryOp.Ne: Ins("EQ"); Ins("NEG"); break;
            case IrBinaryOp.Lt: Ins(signed ? "LTS" : "LT"); break;
            case IrBinaryOp.Gt: Ins(signed ? "GTS" : "GT"); break;
            case IrBinaryOp.Le: Ins(signed ? "GTS" : "GT"); Ins("NEG", "", "<="); break;
            case IrBinaryOp.Ge: Ins(signed ? "LTS" : "LT"); Ins("NEG", "", ">="); break;
            case IrBinaryOp.Xor: Ins("XOR"); break;
            case IrBinaryOp.Shl: Ins("SHL", "", "count modulo 32"); Mask(b.Type); break;
            case IrBinaryOp.Shr: Ins("SHR", "", "logical, count modulo 32"); break;
            case IrBinaryOp.And: Ins("AND"); break;
            case IrBinaryOp.Or: Ins("OR"); break;
        }
    }

    /// <summary>Implicit widening (D-016). Integers are already 32-bit on the stack; only int → real needs code.</summary>
    private void Convert(IrType from, IrType to)
    {
        if (to is IrScalarType { Kind: IrScalar.Double } && from is IrScalarType { IsWide: false } f)
        {
            // D-053: every integer and float widen to double
            if (f.Kind == IrScalar.Float) Ins("FDF", "", "real -> lreal");
            else Ins(f.ComputesSigned ? "ILDF" : "ULDF", "", f.ComputesSigned ? "dint -> lreal" : "udint -> lreal");
            return;
        }

        if (to is not IrScalarType { Kind: IrScalar.Float }) return;
        var signed = from is IrScalarType { ComputesSigned: true };
        Ins(signed ? "ILF" : "ULF", "", signed ? "dint -> real" : "udint -> real");
    }

    /// <summary>Mask of an unsigned type narrower than 32 bits (byte, ushort, word), else null (D-048).</summary>
    private static string? NarrowMask(IrType type) => type switch
    {
        IrScalarType { Kind: IrScalar.Byte } => "udint $000000FF",
        IrScalarType { Kind: IrScalar.UShort or IrScalar.Word } => "udint $0000FFFF",
        _ => null,
    };

    /// <summary>Clears the bits above the width of a narrow unsigned type, so that the 32-bit stack form stays zero-extended (D-030).</summary>
    private void Mask(IrType type)
    {
        if (NarrowMask(type) is not { } mask) return;
        Ins("LD", mask);
        Ins("AND", "", "keep the width of the type");
    }

    /// <summary>
    /// Explicit conversion T(x) (D-045). Integers are 32-bit on the stack (narrow signed ones sign-extended, narrow
    /// unsigned ones zero-extended, D-030), so a narrow target keeps its low bits and re-extends them (wrap-around);
    /// 32-bit integers and time only change their interpretation. REAL → integer: IFL/UFL truncate toward zero (verified on F2).
    /// </summary>
    private void ConvertExplicit(IrScalarType from, IrScalarType to)
    {
        // The static type does not constrain the width of an arithmetic intermediate.
        if (from.Kind == to.Kind && !to.IsNarrowInteger) return;
        if (from.Kind == IrScalar.Double || to.Kind == IrScalar.Double)
        {
            ConvertDouble(from, to);
            return;
        }

        if (from.IsWide || to.IsWide)
        {
            ConvertCalendar(from, to);
            return;
        }

        if (to.Kind == IrScalar.Float)
        {
            Ins(from.ComputesSigned ? "ILF" : "ULF", "", from.ComputesSigned ? "dint -> real" : "udint -> real");
            return;
        }

        if (from.Kind == IrScalar.Float)
        {
            if (to.Kind == IrScalar.UInt)
            {
                Ins("UFL", "", "real -> udint (toward zero)");
                return;
            }

            Ins("IFL", "", "real -> dint (toward zero)");
        }

        switch (to.Kind)
        {
            case IrScalar.SByte:
                // R3-03: on F2 an EXTB right after EXTW has no effect, (sbyte)(short)1050 stayed 1050. EXTB reads only
                // the low 8 bits, so no sign extension of a short just before it is needed. There can be more than one:
                // (sbyte)((short)s) of a short s extends after the load and again for (short) (TaktFuzz N-001).
                while (RemoveLast("EXTW")) { }
                Ins("EXTB", "", "low 8 bits with sign");
                break;
            case IrScalar.Short:
                Ins("EXTW", "", "low 16 bits with sign");
                break;
            case IrScalar.Byte:
                Ins("LD", "udint $000000FF");
                Ins("AND", "", "low 8 bits");
                break;
            case IrScalar.UShort or IrScalar.Word:
                Ins("LD", "udint $0000FFFF");
                Ins("AND", "", "low 16 bits");
                break;
        }
    }

    /// <summary>
    /// Explicit conversions of double (D-053, X16): float FDF / DFF, integers ILDF / ULDF; double → integer truncates
    /// toward zero like float → integer (IDFL / UDFL, then the narrowing of <see cref="ConvertExplicit"/>).
    /// </summary>
    private void ConvertDouble(IrScalarType from, IrScalarType to)
    {
        if (to.Kind == IrScalar.Double)
        {
            Convert(from, to);
            return;
        }

        if (to.Kind == IrScalar.Float)
        {
            Ins("DFF", "", "lreal -> real");
            return;
        }

        if (to.Kind == IrScalar.UInt)
        {
            Ins("UDFL", "", "lreal -> udint");
            return;
        }

        Ins("IDFL", "", "lreal -> dint");
        ConvertExplicit(IrTypes.Int, to);
    }

    /// <summary>
    /// Conversions of DATE / DATE_AND_TIME (D-047; LREAL seconds since 1970, X13). Integer → seconds ILDF/ULDF; a date
    /// keeps the day only: floor(x / 86400) * 86400 (FLOD), also dt → date; seconds → integer rounds (RNDD, like
    /// DATE_TO_UDINT of the ST compiler), then IDFL/UDFL and the usual narrowing; dt → tod is the ST conversion
    /// DT_TO_TOD (SCNV $3234); date → dt changes nothing.
    /// </summary>
    private void ConvertCalendar(IrScalarType from, IrScalarType to)
    {
        if (from.IsWide && to.IsWide)
        {
            if (to.Kind == IrScalar.Date) DayOf();
            return;
        }

        if (to.IsWide)
        {
            Ins(from.ComputesSigned ? "ILDF" : "ULDF", "", from.ComputesSigned ? "dint -> lreal" : "udint -> lreal");
            if (to.Kind == IrScalar.Date) DayOf();
            return;
        }

        if (to.Kind == IrScalar.TimeOfDay)
        {
            Ins("SCNV", "$3234", "DT_TO_TOD");
            return;
        }

        Ins("RNDD", "", "round to whole seconds");
        if (to.Kind == IrScalar.UInt)
        {
            Ins("UDFL", "", "lreal -> udint");
            return;
        }

        Ins("IDFL", "", "lreal -> dint");
        ConvertExplicit(IrTypes.Int, to);

        void DayOf()
        {
            Ins("LDQ", "lreal 86400");
            Ins("DIDF", "", "days since 1970");
            Ins("FLOD", "", "whole days");
            Ins("LDQ", "lreal 86400");
            Ins("MUDF", "", "midnight of the day");
        }
    }

    /// <summary>
    /// D-064: the caller's expression has nothing waiting on the current stack bank (the first thing evaluated in a
    /// statement or an argument), so the arguments need no bank of their own: <c>NXT</c> and <c>PRV</c> are left out.
    /// </summary>
    private bool _bottom;

    private void Call(IrCall c, bool bottom = false)
    {
        var target = _functions[c.Function];
        if (target.StackArguments > 0)
        {
            _bottom = bottom;
            foreach (var argument in c.Arguments)
            {
                EmitExpr(argument);
                _bottom = false;
            }

            Address(c.Receiver!);
            Ins("CAL", EntryLabel(target), c.Function);
            return;
        }

        var written = Written(c.Arguments.Length, c.AtRest);
        if (written.Count > 0)
        {
            var names = BlockParameters(target);
            var block = BlockName(target);
            if (!bottom) Ins("NXT", "", "arguments on the next user stack");
            foreach (var i in written)
            {
                WriteArgument(c.Arguments[i], $"{_names.ParamBlockInstance(block)}~{_names.Param(block, names[i])}", ParameterType(target, i));
            }

            if (!bottom) Ins("PRV");
        }

        if (target.Kind == IrFunctionKind.Function)
        {
            Ins("LEA", _names.ParamBlockInstance(target.Name));
        }
        else
        {
            Address(c.Receiver!);
        }

        Ins("CAL", EntryLabel(target), c.Function + (c.Type is IrVoidType ? "" : ", result in A0"));
    }

    /// <summary>Dispatch through an interface reference (verified in X4): this, label number of the slot, CAI.</summary>
    private void InterfaceCall(IrInterfaceCall ic, bool bottom = false)
    {
        var method = _interfaceMethods[ic.Method];
        var written = Written(ic.Arguments.Length, ic.AtRest);
        if (written.Count > 0)
        {
            if (!bottom) Ins("NXT", "", "arguments on the next user stack");
            foreach (var i in written)
            {
                WriteArgument(ic.Arguments[i], $"{_names.ParamBlockInstance(ic.Method)}~{_names.Param(ic.Method, method.Parameters[i].Name)}", method.Parameters[i].Type);
            }

            if (!bottom) Ins("PRV");
        }

        if (Direct(ic.Reference) is { } r)
        {
            Ins("LD" + r.Mode, $"{r.Operand}~this", "this");
            Ins("LD" + r.Mode, $"{r.Operand}~{_names.InterfaceSlot(ic.Interface, method.Name)}", $"label number of {method.Name}");
        }
        else if (ic.Reference is IrDerefPlace d)
        {
            EmitExpr(d.Pointer);
            Ins("LDIL", "", "this");
            EmitExpr(d.Pointer);
            Ins("ADD", Num(4 * (ic.Slot + 1)));
            Ins("LDIL", "", $"label number of {method.Name}");
        }
        else
        {
            Error(NotSupported, At, $"interface call through {IrPrinter.Place(ic.Reference)}");
            return;
        }

        if (ic.BiasedLabel) Ins("SUB", Num(1), "decode computed input label");
        Ins("CAI", "", $"{ic.Method} (implementation chosen at run time)");
    }

    private void IecFbCall(IrIecFbCall fb)
    {
        if (fb.InstanceAddress is { } address)
        {
            if (!fb.Inputs.IsEmpty)
            {
                // the offset of an input in the instance is the same in every instance of the block: it is taken from one with a fixed address
                if (FixedLayoutPlace(fb.Instance) is not { } layout)
                {
                    Error(NotSupported, At, $"writing inputs of {IrPrinter.Place(fb.Instance)}");
                    return;
                }

                foreach (var (input, value) in fb.Inputs)
                {
                    EmitExpr(value);
                    Address(new IrFieldPlace(layout, input, value.Type));
                    EmitExpr(address);
                    Address(layout);
                    Ins("SUB", "", "byte offset from instance in element 0");
                    if (value.Type is IrScalarType { Kind: IrScalar.Bool }) Ins("MUL", "8", "bool member: bit address");
                    Ins("ADD");
                    Ins(IndirectOp("WRI", value.Type), "", "write IEC function block input");
                }
            }

            EmitExpr(address);
        }
        else
        {
            foreach (var (input, value) in fb.Inputs)
            {
                EmitExpr(value);
                Store(new IrFieldPlace(fb.Instance, input, value.Type));
            }

            Address(fb.Instance);
        }

        Ins("CAL", $"{fb.Pou}_L0", $"IEC function block {fb.Pou}");
    }

    /// <summary>
    /// A place with a fixed address and the same layout as <paramref name="p"/>: element 0 of every array with a run-time index
    /// (<c>rooms[i].timers[j]</c> → <c>rooms[0].timers[0]</c>), behind a reference in the sample instance of its type. Null without one.
    /// </summary>
    private IrPlace? FixedLayoutPlace(IrPlace p)
    {
        var root = p;
        while (root is IrFieldPlace or IrElementPlace) root = root is IrFieldPlace f ? f.Base : ((IrElementPlace)root).Array;
        if (root is IrDerefPlace { Type: IrStructType { IsIec: false, IsData: false } st } deref)
        {
            if (SampleInstance(st.Name) is not { } sample) return null;
            // the code names the sample instance, so the root must be declared before the methods (MosaicL)
            if (sample.StartsWith(XProNames.RootInstance + "~", StringComparison.Ordinal)) _usesRootPlace = true;
            p = WithRoot(p, deref, new IrExternPlace(sample, st));
        }

        var place = AtElementsZero(p)?.Place ?? p;
        return Direct(place) is null ? null : place;

        static IrPlace WithRoot(IrPlace place, IrPlace target, IrPlace replacement) => place switch
        {
            _ when ReferenceEquals(place, target) => replacement,
            IrFieldPlace f => f with { Base = WithRoot(f.Base, target, replacement) },
            IrElementPlace e => e with { Array = WithRoot(e.Array, target, replacement) },
            _ => place,
        };
    }

    // --- places ---------------------------------------------------------------------------------------

    /// <summary>Operand addressing a place without run-time computation: (instruction suffix, operand).</summary>
    private (string Mode, string Operand)? Direct(IrPlace p)
    {
        switch (p)
        {
            case IrGlobalPlace g:
                return ("", _names.Global(g.Name));
            case IrRootPlace:
                _usesRootPlace = true;
                return ("", XProNames.RootInstance);
            case IrExternPlace x:
                return ("", x.PlcSymbol);
            case IrPublicPlace pp:
                if (pp.Type is IrStructType or IrArrayType)
                {
                    Error(NotSupported, pp.Location, $"the published struct or array '{Takt.Compiler.Exports.PublicExports.Format(pp.Path)}' as a whole (assign, pass or bind its members one by one)");
                }

                return ("", PublicOperand(pp.Path));
            case IrPublicArrayPlace pa:
                Error(NotSupported, pa.Location, $"the published array '{Takt.Compiler.Exports.PublicExports.Format(pa.Elements[0])}' as a whole (use a constant or run-time index and a member)");
                return ("", "<error>");
            case IrStructZeroPlace z:
                return ("", ZeroInstance(z.Type));
            case IrLocalPlace l:
                return ("Y", LocalName(_fn, l.Name));
            case IrParamPlace pa when _fn.Kind == IrFunctionKind.Function:
                return ("X", _names.Param(pa.Function, pa.Name));
            case IrParamPlace pa:
                return ("", $"{_names.ParamBlockInstance(pa.Function)}~{_names.Param(pa.Function, pa.Name)}");
            case IrFieldPlace f:
            {
                var member = MemberName(f);
                if (f.Base is IrThisPlace) return ("X", member);
                return Direct(f.Base) is { } b ? (b.Mode, $"{b.Operand}~{member}") : null;
            }
            case IrElementPlace { Index: IrConst { Value: long i } } e when e.Array.Type is not IrSliceType && e.Type is not IrStringType:
                return Direct(e.Array) is { } a ? (a.Mode, $"{a.Operand}[{Num(i)}]") : null;
            default:
                return null;
        }
    }

    private string MemberName(IrFieldPlace f) => f.Base.Type switch
    {
        IrStructType { IsIec: true } => f.Field,
        IrStructType st when _structs.ContainsKey(st.Name) => _names.Field(st.Name, f.Field),
        IrInterfaceRefType r when f.Field != "this" => _names.InterfaceSlot(r.Interface, f.Field[2..]),   // IR names slots m_<method>
        _ => f.Field, // interface reference (this) and slice (data, count) members
    };

    // D-051: an element of a string array is never an operand name[i] (that would be the i-th character of the block)
    // D-091: an element of a component array in a full block is reached through the pointer of its owner (address + index × size)
    // N-012: the storage of a group (A13) is this itself, so an unrolled element has no name to put in an operand
    private static bool NeedsElementAddress(IrElementPlace place) =>
        place.Array is IrConstArrayPlace or IrDerefPlace or IrThisPlace || place.Array.Type is IrSliceType || place.Index is not IrConst || place.Type is IrStringType;

    private void Load(IrPlace p)
    {
        switch (p)
        {
            case IrDerefPlace d:
                EmitExpr(d.Pointer);
                Ins(IndirectOp("LDI", d.Type), "", "read through reference");
                Extend(d.Type);
                return;
            case IrElementPlace e when NeedsElementAddress(e):
                ElementAddress(e);
                Ins(IndirectOp("LDI", e.Type), "", "read array element");
                Extend(e.Type);
                return;
        }

        if (Direct(p) is { } a)
        {
            Ins("LD" + a.Mode, a.Operand);
            Extend(p.Type);
            return;
        }

        if (IndirectMemberAddress(p))
        {
            Ins(IndirectOp("LDI", p.Type), "", "read member of the element");
            Extend(p.Type);
            return;
        }

        UnsupportedPlace(p, "reading");
    }

    /// <summary>16-bit signed values are sign-extended after loading, like the ST compiler (X0: LDX i / EXTW).</summary>
    private void Extend(IrType type)
    {
        if (type is IrScalarType { Kind: IrScalar.Short }) Ins("EXTW", "", "int -> 32 bit with sign");
        if (type is IrScalarType { Kind: IrScalar.SByte }) Ins("EXTB", "", "sint -> 32 bit with sign");
    }

    private void Store(IrPlace p)
    {
        switch (p)
        {
            case IrDerefPlace d:
                EmitExpr(d.Pointer);
                Ins(IndirectOp("WRI", d.Type), "", "write through reference (value below address)");
                return;
            case IrElementPlace e when NeedsElementAddress(e):
                ElementAddress(e);
                Ins(IndirectOp("WRI", e.Type), "", "write array element");
                return;
        }

        if (Direct(p) is { } a)
        {
            Ins("WR" + a.Mode, a.Operand);
            return;
        }

        if (IndirectMemberAddress(p))
        {
            Ins(IndirectOp("WRI", p.Type), "", "write member of the element (value below address)");
            return;
        }

        UnsupportedPlace(p, "writing");
    }

    private void Address(IrPlace p)
    {
        switch (p)
        {
            case IrThisPlace when _fn.Kind != IrFunctionKind.Function:
                // D-042 (X9): LINK moved this from A0 into base X; A0 after LINK holds something else (D-031).
                Ins("LEAX", "byte %X0", "this = byte address of base X");
                return;
            case IrThisPlace:
                Error(NotSupported, At, "taking the address of this here");
                return;
            case IrDerefPlace d:
                EmitExpr(d.Pointer);
                return;
            case IrElementPlace e when NeedsElementAddress(e):
                ElementAddress(e);
                return;
            case IrConstArrayPlace table:
                if (!_constArrays.TryGetValue(table.Name, out var known))
                {
                    known = (_names.ConstArray(table.Name), table);
                    _constArrays[table.Name] = known;
                }

                Ins("LEA", $"__Const__{known.Base}", "constant array in code memory (D-080)");
                return;
        }

        // D-074 phase B: the address of a published struct (a root or an element with a constant index) is the address of its ST
        // variable; the layout of the Takt struct is the layout of the mirror structure (rule verified by ProbePublicLayout).
        if (p is IrPublicPlace { Type: IrStructType } published)
        {
            Ins("LEA", PublicOperand(published.Path), published.Type is IrStructType { IsData: false } ? "block of a full instance (D-091)" : "published struct (D-074)");
            return;
        }

        if (p is IrPublicPlace { Type: IrArrayType { Element: IrStructType { IsData: false } } } block)
        {
            Ins("LEA", PublicOperand(block.Path), "block of a full component array (D-091)");
            return;
        }

        if (Direct(p) is { } a)
        {
            Ins("LEA" + a.Mode, a.Operand);
            return;
        }

        if (IndirectMemberAddress(p)) return;

        UnsupportedPlace(p, "address of");
    }

    private void UnsupportedPlace(IrPlace place, string operation)
    {
        var indices = 0;
        var root = place;
        while (root is IrFieldPlace or IrElementPlace)
        {
            if (root is IrElementPlace { Index: not IrConst }) indices++;
            root = root is IrFieldPlace field ? field.Base : ((IrElementPlace)root).Array;
        }

        var what = indices switch
        {
            > 1 => "an access path with multiple run-time indices before a member",
            1 when root is IrDerefPlace => "a run-time index before a member in an access path through a reference",
            _ => null,
        };
        if (what is null)
        {
            Error(NotSupported, At, $"{operation} {IrPrinter.Place(place)}");
            return;
        }

        Error(NotSupported, place.Location.StartLine > 0 ? place.Location : At, what);
    }

    /// <summary>
    /// Address of a member of an array element with a run-time index (<c>lights[i].state</c>, <c>timers[i].Q</c>):
    /// the address of the member in element 0 (constant, <c>LEAX lights[0]~state</c>) + index × element size, × 8 for a bool
    /// member (bit address, D-003; the ST compiler converts the element address the same way: <c>MUL 8</c> before
    /// <c>WRIB</c>, X0). No member offsets are needed. The place may end in an element with a constant index
    /// (<c>lights[i].bits[1]</c>), and every run-time index on the way to it adds its own offset
    /// (<c>rooms[i].lights[j].state</c>: element 0 of both, + i × room size + j × light size), in path order.
    /// Behind a reference the member in element 0 is addressed over the reference (offset cell or layout constant).
    /// </summary>
    private bool IndirectMemberAddress(IrPlace p)
    {
        if (p is IrElementPlace && MemberOverReference(p)) return true;   // ref.array[2]
        if (p is IrFieldPlace field)
        {
            if (field.Base.Type is IrInterfaceRefType reference)
            {
                Address(field.Base);
                if (field.Field != "this")
                {
                    var method = _interfaceMethods[$"{reference.Interface}.{field.Field[2..]}"];
                    var slot = _interfaces[reference.Interface].Methods.IndexOf(method);
                    Ins("ADD", Num(4 * (slot + 1)), "interface method slot");
                }

                return true;
            }

            if (MemberOverReference(field)) return true;
        }
        else if (p is not IrElementPlace { Index: IrConst, Array.Type: IrArrayType })
        {
            return false;
        }

        if (AtElementsZero(p) is not { } zero) return false;
        if (Direct(zero.Place) is { } a) Ins("LEA" + a.Mode, a.Operand, "member in element 0");
        // behind a reference (grid.rows[i].x, c.ds[j].f in an O06 loop): the member in element 0 over the reference (D-043)
        else if (!MemberOverReference(zero.Place)) return false;

        // A bool member and a bool array member are addressed in bits (D-003): the element offsets are in bits as well.
        var bits = p.Type is IrScalarType { Kind: IrScalar.Bool } or IrArrayType { Element: IrScalarType { Kind: IrScalar.Bool } };
        foreach (var element in zero.Elements)
        {
            EmitExpr(element.Index);
            if (!element.IndexInRange) Ins("RCHK", Num(((IrArrayType)element.Array.Type).Length - 1), "range check");
            Ins("MUL", ElementSize(element.Type), "element size");
            if (bits) Ins("MUL", "8", "bool member: bit address");
            Ins("ADD");
        }

        return true;
    }

    /// <summary>
    /// Member of an instance reached through a reference (<c>ref Meter meter; meter.value = 42</c>, TKT-09): instance address
    /// from the reference + offset of the member. The offset is taken from a static instance of the same type (all instances
    /// share one layout): <c>LEA sample~member - LEA sample</c>, the pattern of D-040 with a reference instead of element 0.
    /// For a bool member or bool array everything is a bit address (× 8, D-003). Constant indices on the way are allowed;
    /// an array member reached this way can then take one run-time index (ElementAddress adds index × size to its address).
    /// </summary>
    private bool MemberOverReference(IrPlace field)
    {
        IrPlace q = field;
        while (q is IrFieldPlace or IrElementPlace)
        {
            if (q is IrElementPlace { Index: not IrConst } || q is IrElementPlace { Array.Type: IrSliceType }) return false;
            q = q is IrFieldPlace f ? f.Base : ((IrElementPlace)q).Array;
        }

        // D-091: an element of a component array in a full block: the element address (pointer + index × size) is the root
        if (ElementOverReference(field) is { } element) return element;
        if (q is not IrDerefPlace { Type: IrStructType st } deref) return false;
        // D-049: a data structure (Takt or IEC) takes its offsets from its zero instance
        if (!st.IsData && (st.IsIec || !_structs.ContainsKey(st.Name))) return false;
        if ((st.IsData ? ZeroInstance(st) : SampleInstance(st.Name)) is not { } sample) return false;

        // D-075: the offset is a constant of the layout rule (checked after the Mosaic compile), no cell and no code in P58
        if (_options.ConstantOffsets && st.IsData && _layout.OffsetOf(field, out var layoutRoot) is { } constant && ReferenceEquals(layoutRoot, deref))
        {
            var bits = field.Type is IrScalarType { Kind: IrScalar.Bool } or IrArrayType { Element: IrScalarType { Kind: IrScalar.Bool } };
            EmitReferenceAddress(deref, bits);
            var offset = bits ? constant.Byte * 8 + (constant.Bit ?? 0) : constant.Byte;
            if (offset != 0) Ins("ADD", Num(offset), $"offset in {st.Name}{(bits ? " (bits)" : "")}, layout rule D-075");
            _layoutSamples[st.Name] = sample;
            return true;
        }

        var root = new IrExternPlace(sample, st);   // Direct() spells the absolute operand of the sample instance
        if (Direct(ReplaceRoot(field, deref, root)) is not { Mode: "" } member) return false;

        // bool members and bool arrays are addressed in bits (D-003, D-030): a run-time index adds to a bit address
        var isBool = field.Type is IrScalarType { Kind: IrScalar.Bool } or IrArrayType { Element: IrScalarType { Kind: IrScalar.Bool } };
        var index = _offsetCells.FindIndex(c => c.Member == member.Operand && c.Bit == isBool);
        if (index < 0)
        {
            _offsetCells.Add((_names.OffsetCell($"O_{(st.IsIec ? st.Name : _names.Struct(st.Name))}"), member.Operand, sample, isBool));
            index = _offsetCells.Count - 1;
        }

        EmitReferenceAddress(deref, isBool);
        Ins("LD", _offsetCells[index].Cell, $"offset of {member.Operand[(sample.Length + 1)..]} in {st.Name}{(isBool ? " (bits)" : "")}");
        Ins("ADD");
        return true;

        static IrPlace ReplaceRoot(IrPlace place, IrPlace target, IrPlace replacement) => place switch
        {
            _ when ReferenceEquals(place, target) => replacement,
            IrFieldPlace f => f with { Base = ReplaceRoot(f.Base, target, replacement) },
            IrElementPlace e => e with { Array = ReplaceRoot(e.Array, target, replacement) },
            _ => place,
        };
    }

    private void EmitReferenceAddress(IrDerefPlace deref, bool bits)
    {
        if (bits && deref.BitPointer is { } cached)
        {
            EmitExpr(cached);
            return;
        }
        EmitExpr(deref.Pointer);
        if (bits) Ins("MUL", "8", "instance address -> bit address");
    }

    /// <summary>
    /// D-091: a member below an element of a component array reached through a pointer (<c>pokoje[1].pulses</c>, the array lies in a
    /// full block): the address of the element, then the offset of the member taken from a static instance of the element type
    /// (<c>LEA sample~member - LEA sample</c> in P 58, as for a reference). Null when the place has another shape.
    /// </summary>
    private bool? ElementOverReference(IrPlace field)
    {
        IrPlace q = field;
        while (q is IrFieldPlace f) q = f.Base;
        if (ReferenceEquals(q, field) || q is not IrElementPlace { Array: IrDerefPlace { Type: IrArrayType { Element: IrStructType { IsIec: false, IsData: false } st } } } element)
        {
            return null;
        }

        if (SampleInstance(st.Name) is not { } sample) return false;
        IrPlace Replace(IrPlace place) => ReferenceEquals(place, element) ? new IrExternPlace(sample, st) : ((IrFieldPlace)place) with { Base = Replace(((IrFieldPlace)place).Base) };
        if (Direct(Replace(field)) is not { Mode: "" } member) return false;
        var isBool = field.Type is IrScalarType { Kind: IrScalar.Bool } or IrArrayType { Element: IrScalarType { Kind: IrScalar.Bool } };
        var index = _offsetCells.FindIndex(c => c.Member == member.Operand && c.Bit == isBool);
        if (index < 0)
        {
            _offsetCells.Add((_names.OffsetCell($"O_{_names.Struct(st.Name)}"), member.Operand, sample, isBool));
            index = _offsetCells.Count - 1;
        }

        Address(element);
        if (isBool) Ins("MUL", "8", "element address -> bit address");
        Ins("LD", _offsetCells[index].Cell, $"offset of {member.Operand[(sample.Length + 1)..]} in {st.Name}{(isBool ? " (bits)" : "")}");
        Ins("ADD");
        return true;
    }

    /// <summary>Absolute operand of some static instance of a Takt type in the program tree (breadth first), or null.</summary>
    private string? SampleInstance(string structName)
    {
        if (_samples.TryGetValue(structName, out var known)) return known;
        var queue = new Queue<(string Path, string Struct)>([(XProNames.RootInstance, _m.Root)]);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? found = null;
        while (found is null && queue.Count > 0)
        {
            var (path, name) = queue.Dequeue();
            if (!seen.Add(name) || !_structs.TryGetValue(name, out var s)) continue;
            foreach (var f in s.Fields)
            {
                var (child, element) = f.Type switch
                {
                    IrStructType { IsIec: false } t => (t.Name, ""),
                    IrArrayType { Element: IrStructType { IsIec: false } t } => (t.Name, "[0]"),
                    _ => (null, ""),
                };
                if (child is null) continue;
                var childPath = $"{path}~{_names.Field(name, f.Name)}{element}";
                if (child == structName) { found = childPath; break; }
                queue.Enqueue((childPath, child));
            }
        }

        found ??= _layoutInstances.GetValueOrDefault(structName);   // D-091: every instance of the type lies in a full block
        _samples[structName] = found;
        return found;
    }

    /// <summary>
    /// The run-time indexed elements on the path of <paramref name="p"/> (from the root, all of fixed arrays) and the same
    /// path with each of them at element 0. Null without a run-time index.
    /// </summary>
    private static (List<IrElementPlace> Elements, IrPlace Place)? AtElementsZero(IrPlace p)
    {
        var elements = new List<IrElementPlace>();
        for (IrPlace? q = p; q is IrFieldPlace or IrElementPlace; q = q is IrFieldPlace f ? f.Base : ((IrElementPlace)q).Array)
        {
            if (q is IrElementPlace { Index: not IrConst } e)
            {
                if (e.Array.Type is not IrArrayType) return null;
                elements.Insert(0, e);
            }
        }

        return elements.Count == 0 ? null : (elements, Zero(p));

        IrPlace Zero(IrPlace place) => place switch
        {
            IrFieldPlace f => f with { Base = Zero(f.Base) },
            IrElementPlace { Index: not IrConst } e => e with { Array = Zero(e.Array), Index = new IrConst(IrTypes.Int, 0L) },
            IrElementPlace e => e with { Array = Zero(e.Array) },
            _ => place,
        };
    }

    /// <summary>
    /// Address of an element with a run-time index (X0, ST compiler pattern): base address, index, range check,
    /// × element size, ADD. Bool arrays are bit arrays: the bit address + index. Slices take their data pointer.
    /// </summary>
    private void ElementAddress(IrElementPlace e)
    {
        switch (e.Array.Type)
        {
            // O06 in the body of a group (A13): the first element is at this
            case IrArrayType when e is { Array: IrThisPlace, Index: IrConst { Value: 0L }, IndexInRange: true }:
                Address(e.Array);
                return;
            // O06: the next element after a pointer (incremental addressing): pointer + element size
            case IrArrayType when e is { Array: IrDerefPlace or IrThisPlace, Index: IrConst { Value: 1L }, IndexInRange: true }
                                  && e.Type is not IrScalarType { Kind: IrScalar.Bool }:
                Address(e.Array);
                Ins("ADD", ElementSize(e.Type), "next element");
                return;
            case IrArrayType a:
                Address(e.Array);
                EmitExpr(e.Index);
                if (!e.IndexInRange) Ins("RCHK", Num(a.Length - 1), "range check");
                break;
            case IrSliceType:
                Load(new IrFieldPlace(e.Array, "data", IrTypes.Pointer));
                EmitExpr(e.Index);
                // Compare as unsigned so that a negative index also fails. Preserve the index for address calculation.
                // PSHL rotates it off the operand stack; POP -1 exposes the same value again for the comparison.
                Ins("PSHL");
                Ins("POP", "-1");
                Load(new IrFieldPlace(e.Array, "count", IrTypes.UInt));
                Ins("LT");
                Ins("NEG");
                Ins("AND", "1");
                Ins("RCHK", "0", "trap when the slice index is out of range");
                Ins("POP", "1");
                Ins("POPL");
                break;
            default:
                Error(NotSupported, At, $"indexing {IrPrinter.Place(e.Array)}");
                return;
        }

        if (e.Type is not IrScalarType { Kind: IrScalar.Bool })
        {
            Ins("MUL", ElementSize(e.Type), "element size");
        }

        Ins("ADD");
    }

    private string ElementSize(IrType type) => type switch
    {
        IrScalarType { Kind: IrScalar.Byte or IrScalar.SByte } => "1",
        IrScalarType { IsWide: true } => "8",
        IrScalarType { Kind: IrScalar.Short or IrScalar.UShort or IrScalar.Word } => "2",
        IrScalarType or IrPointerType => "4",
        IrStringType s => Num(StringStorageSize(s)),   // strings follow each other with their complete storage
        _ => $"__sizeof({TypeName(type, At)})",
    };

    /// <summary>LDIB/WRIB for bool (bit address, D-003), LDI/LDIW/LDIL by size otherwise.</summary>
    private static string IndirectOp(string op, IrType type) => type switch
    {
        IrScalarType { Kind: IrScalar.Bool } => op + "B",
        IrScalarType { Kind: IrScalar.Byte or IrScalar.SByte } => op,
        IrScalarType { IsWide: true } => op + "Q",
        IrScalarType { Kind: IrScalar.Short or IrScalar.UShort or IrScalar.Word } => op + "W",
        _ => op + "L",
    };

    // --- processes -------------------------------------------------------------------------------------

    private void EmitProcesses()
    {
        Line(_usesRootPlace ? "; ---- processes" : "; ---- program instance and processes");
        if (!_usesRootPlace) Line(RootDeclaration());
        if (_m.IsLibrary)
        {
            // D-057: the task configuration of the Mosaic project runs the ST programs that call the exported types; Takt
            // only initialises in P 58 (several P 58 sections of different files run one after another, X17).
            if ((_options.IecPrograms ?? []).Count > 0)
            {
                Error(NotSupported, SourceSpan.None, "\"iecPrograms\" in a library project (the task configuration of the Mosaic project runs the ST programs, D-057)");
            }

            Line("; library (D-057): no cyclic process - the task configuration of the Mosaic project runs the ST programs");
        }
        else
        {
            if (_m.Processes.ContainsKey(0) || _m.CycleStart is not null || _m.CycleEnd is not null ||
                !_m.CycleBefore.IsEmpty || !_m.CycleAfter.IsEmpty || _m.FirstCycle is not null ||
                _m.CycleDelta is not null || _m.CycleCount is not null || (_options.IecPrograms ?? []).Count != 0)
                EmitCycle();

            foreach (var (process, methods) in _m.Processes)
            {
                if (process == 0) continue;
                Line();
                Line($"P     {Num(process)}");
                foreach (var method in methods) EmitRootCall(method);
                if (process == 64) EmitCycleFinal();
                Line($"E     {Num(process)}");
            }

            if (!_m.CycleFinal.IsEmpty && !_m.Processes.ContainsKey(64))
            {
                Line();
                Line("P     64                           ; end of the cycle (after every process)");
                EmitCycleFinal();
                Line("E     64");
            }
        }

        EmitInit();
    }

    private string RootDeclaration() => $"#reg {_names.Struct(_m.Root)} {XProNames.RootInstance}" + LayoutInstanceDeclarations();

    private void EmitCycle()
    {
        foreach (var prg in _options.IecPrograms ?? [])
        {
            Line($"#reg {prg} __iec_{prg}                ; ST program of the Mosaic project (called after program.Takt())");
        }

        Line();
        Line(_m.Entry is { } entry && _m.Processes[0].Length == 1 && _functions[entry].Name.EndsWith(".Takt", StringComparison.Ordinal)
            ? "P     0                            ; cyclic process: program.Takt() once per cycle"
            : "P     0                            ; cyclic process");
        CallRestingDefaults("D-063: an online change need not run P 58");
        if (_m.FirstCycle is { } first)
        {
            Ins("LD", _names.Global(first.Pending.Name));
            Ins("WR", _names.Global(first.Active.Name), "firstCycle() for this cycle");
            Const(new IrConst(IrTypes.Bool, false));
            Ins("WR", _names.Global(first.Pending.Name));
        }

        EmitCycleClock();
        foreach (var f in _m.CycleBefore)
        {
            EmitRootCall(f, f.EndsWith(".<commands>", StringComparison.Ordinal)
                ? "commands of Home Assistant and the web: mailboxes, dispatcher (D-090)"
                : "web view: commands from the page (D-041)");
        }

        if (_m.CycleStart is { } start) EmitRootCall(start, "[CycleStart]");
        if (_m.Processes.TryGetValue(0, out var cycle))
            foreach (var method in cycle) EmitRootCall(method);
        if (_m.CycleEnd is { } end) EmitRootCall(end, "[CycleEnd]");
        foreach (var prg in _options.IecPrograms ?? [])
        {
            Ins("LEA", $"__iec_{prg}");
            Ins("CAL", $"{prg}_L0", $"ST program {prg}");
        }

        foreach (var f in _m.CycleAfter)
        {
            EmitRootCall(f, "web view: states packed for the page (D-041)");
        }
        if (_m.FirstCycle is { } last)
        {
            Const(new IrConst(IrTypes.Bool, false));
            Ins("WR", _names.Global(last.Active.Name), "clear firstCycle() outside the cyclic process");
        }
        Line("E     0");
    }

    /// <summary>D-082: Cycle.Delta and Cycle.Count, once at the start of the cycle and only when they are read.</summary>
    private void EmitCycleClock()
    {
        if (_m.CycleDelta is { } clock)
        {
            Ins("LD", "%SL52", "Cycle.Delta: 1 ms counter, refreshed between two cycles");
            Ins("LD", _names.Global(clock.Previous.Name));
            Ins("SUB");
            Ins("LD", _names.Global(clock.Running.Name));
            Ins("AND", "", "0 in the first cycle");
            Ins("WR", _names.Global(clock.Delta.Name));
            Ins("LD", "%SL52");
            Ins("WR", _names.Global(clock.Previous.Name));
            Ins("LD", "udint 4294967295");
            Ins("WR", _names.Global(clock.Running.Name));
        }

        if (_m.CycleCount is { } count)
        {
            Ins("LD", _names.Global(count.Name), "Cycle.Count");
            Ins("LD", "udint 1");
            Ins("ADD");
            Ins("WR", _names.Global(count.Name));
        }
    }

    /// <summary>D-089: the export at the end of the cycle (P 64), after the [EndCycle] methods: copies, then change markers.</summary>
    private void EmitCycleFinal()
    {
        foreach (var f in _m.CycleFinal) EmitRootCall(f, "export: materialized properties and change markers (D-089)");
    }

    private void EmitRootCall(string function, string? comment = null)
    {
        Ins("LEA", XProNames.RootInstance);
        Ins("CAL", _names.Function(function), comment);
    }

    private void EmitInit()
    {
        var inits = _m.Globals.Where(g => g.Initial is not null && !g.Retain).ToList();
        var iecPrograms = _options.IecPrograms ?? [];
        if (inits.Count == 0 && _m.RootInit is null && _m.Startup is null && iecPrograms.Count == 0 &&
            EffectiveRevision is null && _offsetCells.Count == 0 && _resting.Count == 0) return;

        Line();
        Line("P     58                           ; initialisation before the first cycle: initial values, reference bindings");
        _fn = new IrFunction("<P58>", IrFunctionKind.Init, null, IrTypes.Void, [], [], [], SourceSpan.None);
        CallRestingDefaults("D-063: before any call, from the init code too");
        if (EffectiveRevision is { } revision)
        {
            Ins("LD", $"udint {Num(revision)}", $"build number {revision:x8} = revision of entities.json (D-039)");
            Ins("WR", RevisionSymbol);
        }

        // Member offsets for access through references (TKT-09): member - instance in a sample instance of the type.
        foreach (var c in _offsetCells)
        {
            Ins("LEA", c.Member);
            Ins("LEA", c.Sample);
            if (c.Bit) Ins("MUL", "8", "byte -> bit address (the member is a bool)");
            Ins("SUB");
            Ins("WR", c.Cell);
        }

        foreach (var g in inits)
        {
            if (g.Type is IrStringType s)
            {
                var initial = new IrConst(g.Type, g.Initial!);
                if (s.IsTracked) BuildTrackedString(() => Ins("LEA", _names.Global(g.Name)), s, initial);
                else BuildString(() => Ins("LEA", _names.Global(g.Name)), s.Capacity, initial);
                continue;
            }

            Const(new IrConst(g.Type, g.Initial!));
            Ins("WR", _names.Global(g.Name));
        }

        if (_m.RootInit is not null)
        {
            EmitRootCall(_m.RootInit);
        }

        var withInit = IecProgramsWithInit();
        foreach (var prg in iecPrograms)
        {
            // Without a configuration file nobody else runs the ST initialisation (initial values, nil references).
            // The ST compiler generates it only for some declarations (X11, TKT-14); a missing label would not link.
            if (!withInit(prg))
            {
                Line($"; ST program {prg}: no __InstanceInit__ (no initial value, pointer or FB/STRUCT with an init declared, X11)");
                continue;
            }

            Ins("LEA", $"__iec_{prg}");
            Ins("CAL", $"{prg}__InstanceInit__", $"initial values of ST program {prg}");
        }

        if (_m.Startup is { } startup) EmitRootCall(startup, "[Startup]");
        Line("E     58");
    }

    /// <summary>
    /// Whether an ST program of the project has <c>__InstanceInit__</c> (X11): from the declarations of the ST sources and the
    /// generated adapters. A program not found there is called as before (its init is assumed).
    /// </summary>
    private Func<string, bool> IecProgramsWithInit()
    {
        var pous = StDeclarations.Parse([_st.ToString(), .. _options.IecSourceTexts ?? []]);
        var library = _options.LibraryFbInit ?? new Dictionary<string, bool>();
        return StDeclarations.ProgramsWithInstanceInit(pous, type => library.TryGetValue(type, out var init) ? init : null);
    }
}
