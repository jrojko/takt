using System.Collections.Immutable;
using Takt.Compiler.Analysis;
using Takt.Compiler.Binding;
using Takt.Compiler.Exports;
using Takt.Compiler.Iec;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;

namespace Takt.Compiler.IR;

/// <summary>
/// Lowers an error-free <see cref="Compilation"/> to <see cref="IrModule"/>.
/// Control flow becomes labels and jumps; calls nested inside larger expressions are evaluated
/// into temporaries first, left to right (D-027), so that a backend only sees calls at the root of a
/// statement. Constructs outside the implemented subset are reported as TK9001 instead of being guessed.
/// </summary>
public sealed partial class IrLowering
{
    public static readonly DiagnosticDescriptor NotSupportedYet =
        new("TK9001", DiagnosticSeverity.Error, "{0} is not supported by the code generator yet");

    private readonly Compilation _c;
    private readonly DiagnosticBag _d = new();
    private readonly Dictionary<ComponentTypeSymbol, string?> _initNames = [];
    private readonly List<IrFunction> _functions = [];
    private readonly Dictionary<IrType, IrInterface> _inputAccessors = [];
    private (IrGlobalPlace Active, IrGlobalPlace Pending)? _firstCycle;
    private (IrGlobalPlace Delta, IrGlobalPlace Previous, IrGlobalPlace Running)? _cycleDelta;
    private IrGlobalPlace? _cycleCount;

    /// <summary>Hidden storage for inferred reference arrays and instance-local state.</summary>
    private readonly Dictionary<ComponentTypeSymbol, List<IrField>> _hiddenFields = [];

    /// <summary>PUBLIC/PUBLIC_API and HA exports (D-034): indirect fields and mirror cells.</summary>
    private readonly PublicExports _publics;

    /// <summary>Pointer tables for run-time indexes into published arrays (D-074): one for every array and leaf member in use.</summary>
    private readonly List<(string Name, ImmutableArray<ImmutableArray<PathSegment>> Elements, IrType Leaf)> _publicTables = [];

    internal RealComparisonMode RealComparisons => _c.Options.RealComparisons;

    internal TargetPlatform Target => _c.Options.Target;

    private HashSet<Symbol>? _reentrant;

    /// <summary>R3-02: can <paramref name="method"/> be active twice at once (in different instances)?</summary>
    internal bool IsReentrant(MethodSymbol method) => (_reentrant ??= _c.CallGraph.Reentrant()).Contains(method);

    /// <summary>O15: a shared routine is one more level of the init chain; a program at the limit is lowered again without them.</summary>
    private bool SharingExceedsCallDepth => _initRoutines > 0
        && _d.Items.Any(d => d.Code == SemanticErrors.CallDepth.Code || d.Code == SemanticErrors.CallDepthUnknown.Code);

    private IrLowering(Compilation compilation, IReadOnlySet<(string Instance, string Name)>? scattered = null, bool shareInitializers = true)
    {
        _c = compilation;
        _shareInitializers = shareInitializers && compilation.Options.Optimizations.HasFlag(OptimizationPasses.SharedInitializers);
        _scattered = scattered ?? new HashSet<(string, string)>();
        Report = new OptimizationReport(compilation.Options.Optimizations);
        _publics = PublicExports.Compute(compilation);
        PlanExport();   // D-089: before any layout, the export decides which fields are indirect
        PlanCommands();   // D-090: command table and mailboxes of the exported instances
    }

    public static (IrModule? Module, IReadOnlyList<Diagnostic> Diagnostics) Lower(Compilation compilation, string moduleName,
        IReadOnlyList<WebViewSpec>? webViews = null, IReadOnlySet<(string Instance, string Name)>? scattered = null)
    {
        if (compilation.HasErrors)
        {
            throw new InvalidOperationException("Programs with errors are never lowered.");
        }

        var lowering = new IrLowering(compilation, scattered);
        var module = lowering.Run(moduleName, webViews ?? []);
        if (lowering.SharingExceedsCallDepth)
        {
            lowering = new IrLowering(compilation, scattered, shareInitializers: false);
            module = lowering.Run(moduleName, webViews ?? []);
        }

        var diagnostics = lowering._d.ToSortedList();
        return (diagnostics.Any(d => d.IsError) ? null : module, diagnostics);
    }

    /// <summary>Adds generated entry points to a snapshot of an error-free semantic graph.</summary>
    public static DependencyGraph CompleteDependencies(Compilation compilation, string moduleName,
        IReadOnlyList<WebViewSpec> webViews, IReadOnlyList<string> iecPrograms,
        IReadOnlyList<string>? iecSourceTexts = null)
    {
        if (compilation.HasErrors || compilation.Dependencies is not { } semantic)
            throw new InvalidOperationException("Generated dependencies require a valid semantic analysis.");

        var graph = new DependencyGraph();
        foreach (var node in semantic.Nodes) graph.NodesById.Add(node.Id, node);
        graph.EdgeList.AddRange(semantic.Edges);
        graph.Entries.AddRange(semantic.EntryPoints);
        var lowering = new IrLowering(compilation);
        var module = lowering.Run(moduleName, webViews);
        if (lowering.SharingExceedsCallDepth)
        {
            lowering = new IrLowering(compilation, shareInitializers: false);
            module = lowering.Run(moduleName, webViews);
        }

        AddGeneratedDependencies(graph, module, compilation, iecPrograms, iecSourceTexts);
        graph.GeneratedEntriesAvailable = lowering._d.Items.All(d => !d.IsError || d.Code == SemanticErrors.CallDepth.Code);
        return graph;
    }

    private static void AddGeneratedDependencies(DependencyGraph graph, IrModule module, Compilation compilation,
        IReadOnlyList<string> iecPrograms, IReadOnlyList<string>? iecSourceTexts)
    {
        var initializers = module.Functions.Where(function => function.Kind == IrFunctionKind.Init)
            .ToDictionary(function => function.Name, StringComparer.Ordinal);
        var generated = module.CycleBefore.Concat(module.CycleAfter).Concat(module.CycleFinal).ToHashSet(StringComparer.Ordinal);
        foreach (var function in module.Functions.Where(function => initializers.ContainsKey(function.Name) || generated.Contains(function.Name)))
        {
            var id = "generated:" + function.Name;
            graph.NodesById.TryAdd(id, new(id, "generated", function.Name, function.Location, 1));
            foreach (var statement in function.Body)
            {
                if (statement is IrEval { Expression: IrCall call } && initializers.ContainsKey(call.Function))
                    graph.Connect(id, "generated:" + call.Function, "call", function.Location);
                if (statement is IrEval { Expression: IrIecInstanceInit iec })
                    graph.Connect(id, AddIec(iec.Pou + ".__InstanceInit__", "stFunctionBlock"), "call", function.Location);
            }
        }

        var declared = graph.EntryPoints.ToLookup(entry => entry.Process);
        graph.Entries.Clear();
        foreach (var function in module.CycleBefore)
            graph.Entries.Add(new("generated:" + function, "P 0", compilation.Options.MaxCallDepth));
        graph.Entries.AddRange(declared["P 0"]);
        var programs = iecPrograms.Distinct(IecNameComparer.Instance).ToArray();
        foreach (var program in programs)
            graph.Entries.Add(new(AddIec(program, "stProgram"), "P 0", compilation.Options.MaxCallDepth));
        foreach (var function in module.CycleAfter)
            graph.Entries.Add(new("generated:" + function, "P 0", compilation.Options.MaxCallDepth));

        foreach (var group in declared.Where(group => group.Key is not ("P 0" or "P 58")))
            graph.Entries.AddRange(group);
        foreach (var function in module.CycleFinal)
            graph.Entries.Add(new("generated:" + function, "P 64", compilation.Options.MaxCallDepth));
        if (module.RootInit is { } init && graph.NodesById.ContainsKey("generated:" + init))
            graph.Entries.Add(new("generated:" + init, "P 58", compilation.Options.MaxInitCallDepth));

        // Standalone ST program initializers are emitted by the ST compiler, not by the
        // Takt IR. Keep their P58 branches in the graph using the same X11 declaration rule
        // as XProEmitter (including transitive FB/STRUCT initialization).
        if (programs.Length != 0)
        {
            var pous = StDeclarations.Parse(iecSourceTexts ?? []);
            var libraryInit = compilation.Iec.Catalog.FunctionBlocksWithInstanceInit();
            var knownLibraryFbs = compilation.Iec.Catalog.Pous.Where(pou => pou.Kind == IecPouKind.FunctionBlock)
                .Select(pou => pou.Name).ToHashSet(IecNameComparer.Instance);
            var withInit = StDeclarations.ProgramsWithInstanceInit(pous,
                type => knownLibraryFbs.Contains(type) ? libraryInit.Contains(type) : null);
            foreach (var program in programs.Where(withInit))
                graph.Entries.Add(new(AddIec(program + ".__InstanceInit__", "stProgramInit"), "P 58", compilation.Options.MaxInitCallDepth));
        }
        graph.Entries.AddRange(declared["P 58"]);

        DependencyAnalysis.Run(graph, compilation.Options);

        string AddIec(string name, string kind)
        {
            var id = kind + ":" + IecNameComparer.Fold(name);
            graph.NodesById.TryAdd(id, new(id, kind, name, SourceSpan.None, 1, Opaque: true));
            return id;
        }
    }

    private IrModule Run(string moduleName, IReadOnlyList<WebViewSpec> webViews)
    {
        var program = _c.Program;
        if (program is null && !_c.IsLibrary) throw new InvalidOperationException("no program");
        var types = OrderedTypes();

        PlanTimers(types);
        foreach (var t in types) CollectHiddenFields(t);
        // D-049: Takt structs as data layouts (#struct), before the component layouts that contain them
        var structs = _c.Structs
            .OrderBy(s => s.Location.FilePath, StringComparer.Ordinal).ThenBy(s => s.Location.StartOffset)
            .Select(s => new IrStruct(s.FullName, [.. s.Fields.Select(f => new IrField(f.Name, MapType(f.Type, f.Location)))], s.Location, IsData: true))
            .Concat(_timerSlots.Count > 0 ? [TimerLayout()] : [])
            .Concat(types.Select(LowerStruct))
            .ToImmutableArray();
        var globals = _c.Globals.Where(g => !g.IsExtern && !_publics.Globals.ContainsKey(g)).Select(LowerGlobal).ToImmutableArray()
            .AddRange(ExportGlobals());
        foreach (var g in _c.Globals.Where(g => g.IsRetain))
        {
            if (_publics.Globals.ContainsKey(g))
            {
                Error(g.Location, "a published retain global (the PUBLIC mirror is not remanent)");
            }
            else if (g.Initializer is not null || HasDefaults(g.Type))
            {
                var source = g.Initializer is not null ? "explicit initializer" : "struct member defaults";
                Error(g.Location, $"initialization of retain global '{g.Name}' from its {source} (restart semantics are unverified, spec § 11.4)");
            }
        }

        var publics = _publics.Cells.Select(c => new IrPublicCell(c.Path, MapType(c.Type, c.Location), c.Public, c.Api, c.Location, c.Out)).ToImmutableArray();
        var interfaces = _c.Interfaces
            .OrderBy(i => i.Location.FilePath, StringComparer.Ordinal).ThenBy(i => i.Location.StartOffset)
            .Select(LowerInterface);

        foreach (var t in types)
        {
            foreach (var m in t.Methods)
            {
                _functions.Add(new FunctionLowering(this, m, t).Lower());
            }

            if (!t.IsProgram) InitName(t);   // the program's init binds the pointer tables of published arrays: last
        }

        foreach (var f in _c.Functions)
        {
            _functions.Add(new FunctionLowering(this, f, null).Lower());
        }

        if (_firstCycle is { } flags)
        {
            globals = globals
                .Add(new IrGlobal(flags.Active.Name, flags.Active.Type, false, false, SourceSpan.None))
                .Add(new IrGlobal(flags.Pending.Name, flags.Pending.Type, false, true, SourceSpan.None));
        }

        // D-082: zero in P 58 (a [Startup] method reads 0); 'Previous' is written before it is used.
        if (_cycleDelta is { } clock)
        {
            globals = globals
                .Add(new IrGlobal(clock.Delta.Name, clock.Delta.Type, false, 0L, SourceSpan.None))
                .Add(new IrGlobal(clock.Previous.Name, clock.Previous.Type, false, null, SourceSpan.None))
                .Add(new IrGlobal(clock.Running.Name, clock.Running.Type, false, 0L, SourceSpan.None));
        }

        if (_cycleCount is { } count) globals = globals.Add(new IrGlobal(count.Name, count.Type, false, 0L, SourceSpan.None));

        string rootName;
        string? rootInit;
        if (program is not null)
        {
            if (webViews.Count > 0) LowerWebViews(webViews, program);
            LowerCommands(program);
            LowerExportEnd(program);
            CheckInitDepth(program);
            rootName = program.FullName;
            rootInit = InitName(program);
        }
        else
        {
            // D-057: library – no program, no cyclic process. An empty synthetic root carries the init of the globals (P 58).
            foreach (var view in webViews)
            {
                _d.Add(WebViewError.Create(new SourceSpan(view.File, 1, 1, 1, 1, 0, 0), view.Name,
                    "web views need a 'program' (paths and the cyclic process); a library project (D-057) has none"));
            }

            rootName = LibraryRoot;
            structs = structs.Add(new IrStruct(LibraryRoot, [], SourceSpan.None));
            var body = ImmutableArray.CreateBuilder<IrStmt>();
            // initial values of published globals (their cells are in the PUBLIC mirror, D-034) and of struct/array globals
            foreach (var cell in _publics.Cells)
            {
                if (cell.Owner is GlobalSymbol g && (g.Initializer as BoundValueInitializer)?.Value is { ConstantValue: not null } v)
                {
                    body.Add(new IrAssign(new IrPublicPlace(cell.Path, MapType(cell.Type, cell.Location)), Constant(v, g.Location)));
                }
            }

            InitStructGlobals(body);
            BindPublicTables(body);
            rootInit = null;
            if (body.Count > 0)
            {
                rootInit = $"{LibraryRoot}.<init>";
                _functions.Add(new IrFunction(rootInit, IrFunctionKind.Init, LibraryRoot, IrTypes.Void, [], [], body.ToImmutable(), SourceSpan.None));
            }
        }

        globals = globals.AddRange(_publicTables.Select(t => new IrGlobal(t.Name,
            new IrArrayType(new IrPointerType(t.Leaf), t.Elements.Length), false, null, SourceSpan.None)));
        if (_c.Options.Optimizations.HasFlag(OptimizationPasses.ConstantPropagation))
            for (var i = 0; i < _functions.Count; i++)
                _functions[i] = IrLocalOptimizer.PropagateConstants(_functions[i], Report);

        if (_c.Options.Optimizations.HasFlag(OptimizationPasses.CommonSubexpressions))
            for (var i = 0; i < _functions.Count; i++)
                _functions[i] = IrLocalOptimizer.CommonSubexpressions(_functions[i], Report);

        StoreGlobalsInExport(ref globals, ref structs);

        var files = _c.Units.Select(u => u.FilePath).Distinct(StringComparer.Ordinal).ToImmutableArray();
        return new IrModule(moduleName, globals, structs,
            [.. _functions.OrderBy(f => f.Location.FilePath, StringComparer.Ordinal).ThenBy(f => f.Location.StartOffset).ThenBy(f => f.Kind)],
            rootName, _c.ProcessMethods.GroupBy(entry => entry.Process).ToImmutableSortedDictionary(
                group => group.Key, group => group.Select(entry => MethodName(entry.Method)).ToImmutableArray()),
            rootInit, files, [.. interfaces, .. _inputAccessors.Values],
            [.. publics, .. _webCells, .. _exportCells, .. _commandCells])
        {
            Startup = program?.Startup is { } startup ? MethodName(startup) : null,
            CycleBefore = [.. _cycleBefore],
            CycleStart = program?.CycleStart is { } start ? MethodName(start) : null,
            CycleEnd = program?.CycleEnd is { } end ? MethodName(end) : null,
            CycleAfter = [.. _cycleAfter],
            FirstCycle = _firstCycle,
            CycleDelta = _cycleDelta,
            CycleCount = _cycleCount,
            WebViews = [.. _webLayouts],
            Export = _export,
            CycleFinal = [.. _cycleFinal],
            Commands = _commands,
            Optimization = Report,
        };
    }

    /// <summary>Name of the synthetic root struct of a library (D-057); no Takt identifier contains '&lt;'.</summary>
    internal const string LibraryRoot = "<library>";

    internal IrExpr ReadFirstCycle()
    {
        _firstCycle ??= (new IrGlobalPlace("<firstCycleActive>", IrTypes.Bool),
            new IrGlobalPlace("<firstCyclePending>", IrTypes.Bool));
        return new IrLoad(_firstCycle.Value.Active);
    }

    /// <summary>D-082: the time since the previous start of the cycle, computed once at the start of the cycle.</summary>
    internal IrExpr ReadCycleDelta()
    {
        _cycleDelta ??= (new IrGlobalPlace("<cycleDelta>", IrTypes.Time),
            new IrGlobalPlace("<cyclePrevious>", IrTypes.Time),
            new IrGlobalPlace("<cycleRunning>", IrTypes.UInt));
        return new IrLoad(_cycleDelta.Value.Delta);
    }

    /// <summary>D-082: the number of the cycle, 1 in the first one.</summary>
    internal IrExpr ReadCycleCount()
    {
        _cycleCount ??= new IrGlobalPlace("<cycleCount>", IrTypes.UInt);
        return new IrLoad(_cycleCount);
    }

    /// <summary>
    /// Types in source order (file, offset): deterministic output. Group adapters come first, in the order of their
    /// first use: a type that binds one refers to its __indx(V_…) labels, which the assembler resolves backwards only.
    /// </summary>
    private List<ComponentTypeSymbol> OrderedTypes() =>
        _c.Types.OrderBy(t => t.Group is null)
            .ThenBy(t => t.Group is null ? t.Location.FilePath : "", StringComparer.Ordinal)
            .ThenBy(t => t.Group is null ? t.Location.StartOffset : 0)
            .ToList();

    /// <summary>The array which the <c>this</c> of a group adapter points to (A13/A14).</summary>
    internal IrType GroupStorageType(Binding.GroupAdapterInfo group)
    {
        var at = group.Interface.Location;
        var element = group.ByReference ? ReferenceType(group.Array.Element, at) : MapType(group.Array.Element, at);
        return group.Array.Length is { } length ? new IrArrayType(element, length) : new IrSliceType(element);
    }

    internal void Error(SourceSpan span, string what) => _d.Add(NotSupportedYet.Create(span, what));

    internal static string MethodName(MethodSymbol m) => $"{TypeName(m.Owner)}.{m.Name}";

    internal static string TypeName(TypeSymbol t) => t switch
    {
        ComponentTypeSymbol c => c.FullName,
        InterfaceSymbol i => i.FullName,
        _ => t.Name,
    };

    /// <summary>
    /// Name of the synthetic init function of a type. It contains characters that no Takt identifier can have, so a user
    /// method (e.g. <c>__init</c>) never collides with it (TKT-13). The xPRO label is <c>I_&lt;type&gt;</c> (XProNames).
    /// </summary>
    internal static string InitFunctionName(ComponentTypeSymbol t) => $"{t.FullName}.<init>";

    // --- Types -------------------------------------------------------------------------

    internal IrType MapType(TypeSymbol type, SourceSpan at)
    {
        switch (type)
        {
            case BuiltinTypeSymbol b:
                return b.Kind switch
                {
                    BuiltinKind.Bool => IrTypes.Bool,
                    BuiltinKind.Byte => new IrScalarType(IrScalar.Byte),
                    BuiltinKind.SByte => new IrScalarType(IrScalar.SByte),
                    BuiltinKind.Short => new IrScalarType(IrScalar.Short),
                    BuiltinKind.UShort => new IrScalarType(IrScalar.UShort),
                    BuiltinKind.Int => IrTypes.Int,
                    BuiltinKind.UInt => IrTypes.UInt,
                    BuiltinKind.Float => IrTypes.Float,
                    BuiltinKind.Double => IrTypes.Double,
                    BuiltinKind.Time => IrTypes.Time,
                    BuiltinKind.Word => new IrScalarType(IrScalar.Word),
                    BuiltinKind.DWord => new IrScalarType(IrScalar.DWord),
                    BuiltinKind.Date => new IrScalarType(IrScalar.Date),
                    BuiltinKind.TimeOfDay => new IrScalarType(IrScalar.TimeOfDay),
                    BuiltinKind.DateAndTime => new IrScalarType(IrScalar.DateAndTime),
                    BuiltinKind.Void => IrTypes.Void,
                    _ => Unsupported($"type '{b.Name}'"),
                };
            case EnumTypeSymbol e:
                return MapType(e.Underlying, at);
            case NominalScalarTypeSymbol nominal:
                return MapType(nominal.Underlying, at);
            case StructTypeSymbol s:
                return StructType(s);
            case StringTypeSymbol str:
                return new IrStringType(str.Capacity, str.IsTracked);
            case ComponentTypeSymbol c:
                return new IrStructType(c.FullName);
            case IecFbTypeSymbol fb:
                return new IrStructType(fb.Pou.Name, IsIec: true);
            case InterfaceSymbol i:
                return new IrInterfaceRefType(i.FullName);
            case ArrayTypeSymbol { Length: { } n } a:
                return new IrArrayType(MapType(a.Element, at), n);
            default:
                return Unsupported($"type '{type.DisplayName}'");
        }

        IrType Unsupported(string what)
        {
            Error(at, what);
            return IrTypes.Int;
        }
    }

    /// <summary>Type of the slot holding one reference to <paramref name="target"/>.</summary>
    internal IrType ReferenceType(TypeSymbol target, SourceSpan at) =>
        target is InterfaceSymbol i ? new IrInterfaceRefType(i.FullName) : new IrPointerType(MapType(target, at));

    /// <summary>
    /// Layout type of a port: reference to a scalar/instance (pointer), interface reference, fixed array of references,
    /// or slice of references when the length is inferred per instance (D-005, D-020).
    /// </summary>
    internal IrType PortType(PortSymbol p) => p.Type switch
    {
        ArrayTypeSymbol { Length: { } n } a => new IrArrayType(PortSlotType(p, a.Element), n),
        ArrayTypeSymbol a => new IrSliceType(PortSlotType(p, a.Element)),
        var t => PortSlotType(p, t),
    };

    private IrType PortSlotType(PortSymbol port, TypeSymbol type) => port.CanBeComputed
        ? new IrInterfaceRefType(InputAccessor(MapType(type, port.Location)).Name)
        : ReferenceType(type, port.Location);

    // Each result type shares the existing one-slot, zero-argument virtual call ABI.
    internal IrInterface InputAccessor(IrType type)
    {
        if (_inputAccessors.TryGetValue(type, out var accessor)) return accessor;
        var name = $"<input{_inputAccessors.Count + 1}>";
        var result = type is IrStringType ? ImmutableArray.Create(new IrVariable(FunctionLowering.ResultSlot, type)) : [];
        accessor = new IrInterface(name, [new IrInterfaceMethod("get", name + ".get", result, type)]);
        _inputAccessors.Add(type, accessor);
        return accessor;
    }

    internal bool IsInputAccessor(IrType type) =>
        type is IrInterfaceRefType reference && reference.Interface.StartsWith("<input", StringComparison.Ordinal);

    private void CollectHiddenFields(ComponentTypeSymbol owner)
    {
        var list = new List<IrField>();
        foreach (var field in owner.Fields)
        {
            if (field.Type is not ComponentTypeSymbol || field.Initializer is not BoundObjectInitializer oi) continue;
            foreach (var mi in oi.Members)
            {
                if (mi.Member is PortSymbol { Type: ArrayTypeSymbol { Length: null } at } port && mi.Value is BoundArrayInitializer arr)
                {
                    list.Add(new IrField(StorageName(field, port), new IrArrayType(PortSlotType(port, at.Element), Math.Max(1, arr.Elements.Length))));
                }
            }
        }

        // A15: the elements of a 'ref T[]' member of the root program live in the program.
        foreach (var port in owner.Ports)
        {
            if (port is { Type: ArrayTypeSymbol { Length: null } at, Initializer: BoundArrayInitializer arr })
            {
                list.Add(new IrField(ProgramStorageName(port), new IrArrayType(PortSlotType(port, at.Element), Math.Max(1, arr.Elements.Length))));
            }
        }

        for (int slot = 0; slot < owner.StateTypes.Count; slot++)
        {
            if (!_timerSlots.TryGetValue((owner.FullName, slot), out var timer))
                list.Add(new IrField(StateFieldName(slot), MapType(owner.StateTypes[slot], owner.Location)));
            else if (timer.Timer == slot)
                list.Add(new IrField($"<timer{slot}>", new IrStructType(TimerStruct)));
        }
        _hiddenFields[owner] = list;
    }

    private static string StorageName(FieldSymbol field, PortSymbol port) => $"{field.Name}.{port.Name}";

    private static string ProgramStorageName(PortSymbol port) => $"<ref>.{port.Name}";

    private static string StateFieldName(int slot) => $"<state{slot}>";

    /// <summary>
    /// Storage of a sampled value (prev, changed): narrow integers keep their 32-bit intermediate (D-030, R3-01),
    /// so that <c>prev(a - b)</c> returns the value of the expression and not its stored width.
    /// </summary>
    internal static IrType SampleStorage(IrType type) =>
        type is IrScalarType { Kind: IrScalar.Byte or IrScalar.SByte or IrScalar.Short or IrScalar.UShort } ? IrTypes.Int : type;

    private IrStruct LowerStruct(ComponentTypeSymbol type)
    {
        var fields = ImmutableArray.CreateBuilder<IrField>();
        foreach (var member in type.Members)
        {
            switch (member)
            {
                case PortSymbol p:
                    fields.Add(new IrField(p.Name, PortType(p), p.RefKind switch
                    {
                        RefKind.In => IrPortKind.In,
                        RefKind.Out => IrPortKind.Out,
                        _ => IrPortKind.Ref,
                    }));
                    break;
                case FieldSymbol f:
                    // A published field lives in the PUBLIC mirror; the instance holds a reference to its cell (D-034).
                    fields.Add(new IrField(f.Name, IsIndirect(f) ? new IrPointerType(MapType(f.Type, f.Location)) : MapType(f.Type, f.Location)));
                    break;
            }
        }

        fields.AddRange(_hiddenFields[type]);
        // The adapter of a 'ref T[]' member views its slice: operands relative to 'this' need these members by name.
        if (type.Group is { Array.Length: null })
        {
            fields.Add(new IrField("data", IrTypes.Pointer));
            fields.Add(new IrField("count", IrTypes.UInt));
        }
        var export = !type.IsProgram && SemanticAnalyzer.HasAttribute(type.Attributes, SemanticAnalyzer.IecExportAttribute) ? type.Name : null;
        // Instances created by ST code have no Takt path, so nothing in an exported type can be published.
        if (export is not null && type.Fields.FirstOrDefault(f => IsIndirect(f) || f.Attributes.Any(a =>
                a.Name.FullName is SemanticAnalyzer.PublicAttribute or SemanticAnalyzer.PublicApiAttribute or SemanticAnalyzer.PublicOutAttribute
                || SemanticAnalyzer.HaAttributes.Contains(a.Name.FullName))) is { } published)
        {
            Error(published.Location, $"a published field ([Public], [PublicApi], Home Assistant) in the [IecExport] type '{type.Name}'");
        }

        return new IrStruct(type.FullName, fields.ToImmutable(), type.Location, export);
    }

    private IrGlobal LowerGlobal(GlobalSymbol g)
    {
        var initial = (g.Initializer as BoundValueInitializer)?.Value.ConstantValue;
        if (g.Initializer is BoundArrayInitializer && g.Type is not ArrayTypeSymbol { Element: StructTypeSymbol or { IsValue: true } })
        {
            Error(g.Location, "array initializers of globals");
        }

        return new IrGlobal(g.FullName, MapType(g.Type, g.Location), g.IsRetain, initial, g.Location);
    }

    internal bool IsIndirect(FieldSymbol f) => _publics.IndirectFields.Contains(f) || _exportIndirect.Contains(f);

    /// <summary>Place of a data member: in the instance, or – published – the mirror cell its reference designates.</summary>
    internal IrPlace FieldPlace(IrPlace instance, FieldSymbol f, SourceSpan at)
    {
        var type = MapType(f.Type, at);
        if (!IsIndirect(f)) return new IrFieldPlace(instance, f.Name, type);
        return new IrDerefPlace(new IrLoad(new IrFieldPlace(instance, f.Name, new IrPointerType(type))), type);
    }

    /// <summary>
    /// The program's own init routine first makes every reference of an indirect field point to its mirror cell, for the
    /// whole instance tree (paths are unique only from the root), and sets the initial values of published globals.
    /// </summary>
    private void BindPublicCells(ImmutableArray<IrStmt>.Builder body, ComponentTypeSymbol program)
    {
        var self = new IrThisPlace(new IrStructType(program.FullName));
        BindFullBlocks(body, program);   // D-091: paths through instances of strategy full need their pointers first
        foreach (var cell in _publics.Cells)
        {
            var type = MapType(cell.Type, cell.Location);
            if (cell.Owner is GlobalSymbol g)
            {
                if ((g.Initializer as BoundValueInitializer)?.Value is { ConstantValue: not null } v)
                {
                    body.Add(new IrAssign(new IrPublicPlace(cell.Path, type), Constant(v, g.Location)));
                }

                continue;
            }

            IrPlace place = self;
            ComponentTypeSymbol owner = program;
            for (var k = 1; k < cell.Path.Length; k++)
            {
                var segment = cell.Path[k];
                var field = owner.Fields.Single(f => f.Name == segment.Name);
                if (k == cell.Path.Length - 1)
                {
                    place = new IrFieldPlace(place, field.Name, new IrPointerType(type));
                    break;
                }

                switch (field.Type)
                {
                    case ComponentTypeSymbol child:
                        place = FieldPlace(place, field, field.Location);   // D-091: through the pointer of a full block
                        owner = child;
                        break;
                    case ArrayTypeSymbol { Element: ComponentTypeSymbol child }:
                        place = Element(FieldPlace(place, field, field.Location), segment.Index ?? 0, new IrStructType(child.FullName));
                        owner = child;
                        break;
                }
            }

            body.Add(new IrAssign(place, new IrAddressOf(new IrPublicPlace(cell.Path, type))));
        }

        BindExportCells(body, program);
        BindPublicTables(body);
    }

    // --- published structs and arrays (D-074) ---------------------------------------------------------

    internal bool IsPublished(GlobalSymbol global) => _publics.Globals.ContainsKey(global);

    private static bool IsAggregate(IrType type) => type is IrStructType or IrArrayType;

    /// <summary>Place of a published global: the cell, or - for an array whose elements have own names - its element paths.</summary>
    internal IrPlace PublicRoot(PublicGlobal global, IrType type) =>
        global.HasNamedElements ? new IrPublicArrayPlace(global.Elements, null, type) : new IrPublicPlace(global.Path, type);

    /// <summary>Member <paramref name="name"/> of a struct place; of a published struct it is the cell of the member.</summary>
    internal IrPlace FieldOf(IrPlace owner, string name, IrType type) => owner switch
    {
        IrPublicPlace pp => new IrPublicPlace(pp.Path.Add(new PathSegment(name)), type),
        IrPublicArrayPlace { Index: not null } pa => ResolvePublic(new IrPublicArrayPlace(
            [.. pa.Elements.Select(p => p.Add(new PathSegment(name)))], pa.Index, type, new IrFieldPlace(pa.Over ?? pa, name, type))),
        _ => new IrFieldPlace(owner, name, type),
    };

    /// <summary>Element <paramref name="index"/> of an array place; a constant index of a published array is the cell of the element.</summary>
    internal IrPlace ElementOf(IrPlace array, IrExpr index, IrType type, SourceSpan at)
    {
        switch (array)
        {
            case IrPublicPlace { Type: IrArrayType shape } pp when pp.Path[^1].Index is null:
            {
                PathSegment At(int i) => new(pp.Path[^1].Name, i);
                if (index is IrConst { Value: long c })
                {
                    return new IrPublicPlace(pp.Path.SetItem(pp.Path.Length - 1, At((int)c)), type);
                }

                return ResolvePublic(new IrPublicArrayPlace(
                    [.. Enumerable.Range(0, shape.Length).Select(i => pp.Path.SetItem(pp.Path.Length - 1, At(i)))], index, type));
            }

            case IrPublicPlace:
                Error(at, "an array inside an array element of a published variable");
                return array;

            case IrPublicArrayPlace { Index: null } pa:
                if (index is IrConst { Value: long k })
                {
                    if (k >= 0 && k < pa.Elements.Length) return new IrPublicPlace(pa.Elements[(int)k], type);
                    Error(at, "an index out of the range of a published array");
                    return pa;
                }

                return ResolvePublic(new IrPublicArrayPlace(pa.Elements, index, type));

            case IrPublicArrayPlace { Index: not null } nested when index is IrConst { Value: long j }:
                return ResolvePublic(new IrPublicArrayPlace(
                    [.. nested.Elements.Select(p => p.SetItem(p.Length - 1, new PathSegment(p[^1].Name, (int)j)))], nested.Index, type,
                    new IrElementPlace(nested.Over ?? nested, index, type)));

            // a second run-time index: the element chosen by the first one through a table of pointers to the elements, then an
            // ordinary path behind a reference (member in element 0 + index × size, D-043)
            case IrPublicArrayPlace { Index: not null } nested when nested.Type is IrArrayType:
                return new IrElementPlace(ThroughElementTable(nested.Over ?? nested), index, type);

            default:
                return new IrElementPlace(array, index, type);
        }
    }

    /// <summary>
    /// A member of the element chosen at run time is reached through a table of pointers to the cells (D-074): the table is global,
    /// bound with the init of the program, and every use costs one indexed load of the pointer.
    /// </summary>
    private IrPlace ResolvePublic(IrPublicArrayPlace place)
    {
        if (place.Index is null || IsAggregate(place.Type)) return place;
        return TableSlot(place.Elements, place.Index, place.Type);
    }

    /// <summary>The element <paramref name="index"/> of <paramref name="elements"/> through a global table of pointers to them.</summary>
    private IrDerefPlace TableSlot(ImmutableArray<ImmutableArray<PathSegment>> elements, IrExpr index, IrType leaf)
    {
        var table = _publicTables.FirstOrDefault(t => t.Elements.SequenceEqual(elements, PathListComparer.Instance));
        if (table.Name is null)
        {
            var first = string.Join(".", elements[0].Select(s => s.Name));
            var name = $"<pub_{first.Replace('.', '_')}>";
            for (var suffix = _publicTables.Count; _publicTables.Any(t => t.Name == name); suffix++)
                name = $"<pub_{first.Replace('.', '_')}_{suffix}>";
            table = (name, elements, leaf);
            _publicTables.Add(table);
        }

        var pointer = new IrPointerType(leaf);
        var slot = new IrElementPlace(new IrGlobalPlace(table.Name, new IrArrayType(pointer, table.Elements.Length)), index, pointer);
        return new IrDerefPlace(new IrLoad(slot), leaf);
    }

    /// <summary>
    /// A place whose address can be taken: a published struct (or a struct member of it) chosen at run time (<c>ref d[i]</c>)
    /// is the element dereferenced from the table of pointers to the elements; any other place is itself.
    /// </summary>
    internal IrPlace Addressable(IrPlace place) =>
        place is IrPublicArrayPlace { Index: not null } published ? ThroughElementTable(published.Over ?? published) : place;

    /// <summary>The place spelled over a published element chosen at run time, with that element dereferenced from a table of pointers.</summary>
    private IrPlace ThroughElementTable(IrPlace place) => place switch
    {
        IrPublicArrayPlace { Index: { } index, Over: null } root => TableSlot(root.Elements, index, root.Type),
        IrFieldPlace f => f with { Base = ThroughElementTable(f.Base) },
        IrElementPlace e => e with { Array = ThroughElementTable(e.Array) },
        _ => throw new InvalidOperationException(place.GetType().Name),
    };

    private sealed class PathListComparer : IEqualityComparer<ImmutableArray<PathSegment>>
    {
        public static readonly PathListComparer Instance = new();

        public bool Equals(ImmutableArray<PathSegment> x, ImmutableArray<PathSegment> y) => x.SequenceEqual(y);

        public int GetHashCode(ImmutableArray<PathSegment> p) => p.Length;
    }

    private void BindPublicTables(ImmutableArray<IrStmt>.Builder body)
    {
        foreach (var (name, elements, leaf) in _publicTables)
        {
            var pointer = new IrPointerType(leaf);
            for (var i = 0; i < elements.Length; i++)
            {
                body.Add(new IrAssign(
                    new IrElementPlace(new IrGlobalPlace(name, new IrArrayType(pointer, elements.Length)), new IrConst(IrTypes.Int, (long)i), pointer),
                    new IrAddressOf(new IrPublicPlace(elements[i], leaf))));
            }
        }
    }

    private IrInterface LowerInterface(InterfaceSymbol i) =>
        new(i.FullName, [.. i.Methods.Select(m => new IrInterfaceMethod(
            m.Name, $"{i.FullName}.{m.Name}",
            [.. m.Parameters.Select(p => new IrVariable(p.Name, ParameterType(p)))],
            MapType(m.ReturnType, m.Location)))]);

    internal IrType ParameterType(ParameterSymbol p)
    {
        var type = MapType(p.Type, p.Location);
        return p.RefKind is RefKind.Ref or RefKind.Out ? new IrPointerType(type) : type;
    }

    /// <summary>
    /// Interface method implemented by <paramref name="m"/> (its parameters live in the interface's parameter block),
    /// or null. The xPRO target check ensures there is at most one interface for each implementation.
    /// </summary>
    internal MethodSymbol? ImplementedInterfaceMethod(MethodSymbol m)
    {
        if (m.Owner is not ComponentTypeSymbol owner) return null;
        return owner.Interfaces.Select(i => i.LookupMethod(m.Name)).OfType<MethodSymbol>().FirstOrDefault();
    }

    // --- Init routines ----------------------------------------------------------------------

    /// <summary>Name of the init routine of <paramref name="type"/>, or null when it has nothing to do.</summary>
    internal string? InitName(ComponentTypeSymbol type)
    {
        if (_initNames.TryGetValue(type, out var name)) return name;
        _initNames[type] = null; // cycle guard (instance cycles are rejected earlier)

        var body = ImmutableArray.CreateBuilder<IrStmt>();
        var self = new IrThisPlace(new IrStructType(type.FullName));
        // The memory is zero after every restart, so only another value is stored (D-110). An instance which IEC code declares may
        // be retained or temporary: its state is always set.
        var external = ExternalInstantiationPossible(type);
        for (int slot = 0; slot < type.StateTypes.Count; slot++)
        {
            var startsTrue = type.StateStartsTrue.Contains(slot);
            if (!startsTrue && !external) continue;
            var storage = MapType(type.StateTypes[slot], type.Location);
            var value = storage switch
            {
                IrStringType => new IrConst(storage, ""),
                IrScalarType { Kind: IrScalar.Bool } => new IrConst(storage, startsTrue),
                IrScalarType { Kind: IrScalar.Float } or IrScalarType { IsWide: true } => new IrConst(storage, 0.0),
                _ => new IrConst(storage, 0L),
            };
            body.Add(new IrAssign(StatePlace(self, slot, storage), value));
        }
        if (type.IsProgram) BindPublicCells(body, type);
        if (type.IsProgram) InitStructGlobals(body);
        // In declaration order: program references (A15) may be copied by the initializers which follow them.
        foreach (var member in type.Members)
        {
            if (member is PortSymbol { Initializer: { } binding } programReference)
            {
                BindPort(body, self, programReference, binding, self, ProgramStorageName(programReference),
                    programReference.Location);
                continue;
            }

            if (member is not FieldSymbol field) continue;
            var place = FieldPlace(self, field, field.Location);
            switch (field.Type)
            {
                case { IsValue: true } when field.Initializer is BoundValueInitializer v:
                    body.Add(new IrAssign(place, Constant(v.Value, field.Location)));
                    break;

                case ArrayTypeSymbol { Element: { IsValue: true } el } when field.Initializer is BoundArrayInitializer values:
                    for (var i = 0; i < values.Elements.Length; i++)
                    {
                        if (values.Elements[i] is BoundValueInitializer ev)
                        {
                            body.Add(new IrAssign(Element(place, i, MapType(el, field.Location)), Constant(ev.Value, field.Location)));
                        }
                    }

                    break;

                case StructTypeSymbol st:
                    InitStruct(body, place, st, field.Initializer, defaults: true, field.Location);
                    break;

                case ArrayTypeSymbol { Element: StructTypeSymbol st, Length: { } length }:
                    InitStructArray(body, place, st, length, field.Initializer as BoundArrayInitializer, defaults: true, field.Location);
                    break;

                case ComponentTypeSymbol child:
                    InitInstance(body, place, child, field.Initializer as BoundObjectInitializer, self, field);
                    break;

                case ArrayTypeSymbol { Element: ComponentTypeSymbol child, Length: { } n }:
                    var inits = (field.Initializer as BoundArrayInitializer)?.Elements;
                    var instances = new List<(IrPlace, ImmutableArray<IrStmt>)>();
                    for (var i = 0; i < n; i++)
                    {
                        var element = Element(place, i, new IrStructType(child.FullName));
                        var statements = ImmutableArray.CreateBuilder<IrStmt>();
                        InitInstance(statements, element, child, inits is { } list && i < list.Length ? list[i] as BoundObjectInitializer : null, self, field);
                        instances.Add((element, statements.ToImmutable()));
                    }

                    AddInstances(body, child, instances);
                    break;

                case IecFbTypeSymbol fb when IecHasInstanceInit(fb.Pou):
                    body.Add(new IrEval(new IrIecInstanceInit(place, fb.Pou.Name)));
                    break;

                case ArrayTypeSymbol { Element: IecFbTypeSymbol fb, Length: { } count } when IecHasInstanceInit(fb.Pou):
                    for (var i = 0; i < count; i++)
                    {
                        body.Add(new IrEval(new IrIecInstanceInit(Element(place, i, new IrStructType(fb.Pou.Name, IsIec: true)), fb.Pou.Name)));
                    }

                    break;
            }
        }

        if (body.Count == 0) return null;

        name = InitFunctionName(type);
        _initNames[type] = name;
        _functions.Add(new IrFunction(name, IrFunctionKind.Init, type.FullName, IrTypes.Void, [], [], body.ToImmutable(), type.Location));
        return name;
    }

    private IrPlace Element(IrPlace array, int index, IrType type) =>
        ElementOf(array, new IrConst(IrTypes.Int, (long)index), type, SourceSpan.None);

    // --- structs (D-049) ----------------------------------------------------------------------

    /// <summary>IR type of a Takt struct (layout <c>#struct</c> of the module) or of an IEC STRUCT (layout from Mosaic).</summary>
    internal static IrStructType StructType(StructTypeSymbol s) => new(s.IsIec ? s.Name : s.FullName, IsIec: s.IsIec, IsData: true);

    /// <summary>
    /// Initial value of a struct at <paramref name="place"/>, whose memory is zero: the default of every field
    /// (<paramref name="defaults"/>) with the fields named in <paramref name="init"/> overriding it. Only non-zero work is
    /// emitted. IEC STRUCT fields have no defaults here (a Takt variable of an IEC STRUCT with initial values is rejected).
    /// </summary>
    internal void InitStruct(ImmutableArray<IrStmt>.Builder body, IrPlace place, StructTypeSymbol st, BoundInitializer? init,
        bool defaults, SourceSpan at)
    {
        var overrides = (init as BoundStructInitializer)?.Fields.ToDictionary(f => f.Field, f => f.Value) ?? [];
        foreach (var field in st.Fields)
        {
            var value = overrides.GetValueOrDefault(field) ?? (defaults ? field.Initializer : null);
            if (value is null && !(defaults && HasDefaults(field.Type))) continue;
            var fieldPlace = FieldOf(place, field.Name, MapType(field.Type, at));
            switch (field.Type)
            {
                case { IsValue: true } when value is BoundValueInitializer v:
                    body.Add(new IrAssign(fieldPlace, Constant(v.Value, at)));
                    break;

                case StructTypeSymbol inner:
                    InitStruct(body, fieldPlace, inner, value, defaults, at);
                    break;

                case ArrayTypeSymbol { Element: StructTypeSymbol inner, Length: { } length }:
                    InitStructArray(body, fieldPlace, inner, length, value as BoundArrayInitializer, defaults, at);
                    break;

                case ArrayTypeSymbol { Element: { IsValue: true } element } when value is BoundArrayInitializer values:
                    for (var i = 0; i < values.Elements.Length; i++)
                    {
                        if (values.Elements[i] is BoundValueInitializer ev)
                        {
                            body.Add(new IrAssign(Element(fieldPlace, i, MapType(element, at)), Constant(ev.Value, at)));
                        }
                    }

                    break;
            }
        }
    }

    internal void InitStructArray(ImmutableArray<IrStmt>.Builder body, IrPlace array, StructTypeSymbol st, int length,
        BoundArrayInitializer? init, bool defaults, SourceSpan at)
    {
        if (init is null && !(defaults && HasDefaults(st))) return;
        for (var i = 0; i < length; i++)
        {
            var element = init is { } list && i < list.Elements.Length ? list.Elements[i] : null;
            InitStruct(body, Element(array, i, StructType(st)), st, element, defaults, at);
        }
    }

    /// <summary>Does this type declare a struct field initializer, including in nested fields or array elements?</summary>
    internal static bool HasDefaults(TypeSymbol type) => type switch
    {
        StructTypeSymbol s => s.Fields.Any(f => f.Initializer is not null || HasDefaults(f.Type)),
        ArrayTypeSymbol a => HasDefaults(a.Element),
        _ => false,
    };

    /// <summary>Statements that give a zeroed struct its defaults (a local struct after it was cleared).</summary>
    internal ImmutableArray<IrStmt> StructDefaults(IrPlace place, StructTypeSymbol st, SourceSpan at)
    {
        var body = ImmutableArray.CreateBuilder<IrStmt>();
        InitStruct(body, place, st, null, defaults: true, at);
        return body.ToImmutable();
    }

    /// <summary>Struct and array global initializers for the application or library init routine (P 58).</summary>
    private void InitStructGlobals(ImmutableArray<IrStmt>.Builder body)
    {
        foreach (var g in _c.Globals.Where(g => !g.IsExtern && !g.IsRetain))
        {
            var place = _publics.Globals.TryGetValue(g, out var published)
                ? PublicRoot(published, MapType(g.Type, g.Location))
                : new IrGlobalPlace(g.FullName, MapType(g.Type, g.Location));
            switch (g.Type)
            {
                case StructTypeSymbol st:
                    InitStruct(body, place, st, g.Initializer, defaults: true, g.Location);
                    break;
                case ArrayTypeSymbol { Element: StructTypeSymbol st, Length: { } length }:
                    InitStructArray(body, place, st, length, g.Initializer as BoundArrayInitializer, defaults: true, g.Location);
                    break;
                // D-051: start values of a global array (scalars, strings) are set here too
                case ArrayTypeSymbol { Element: { IsValue: true } element } when g.Initializer is BoundArrayInitializer values:
                    for (var i = 0; i < values.Elements.Length; i++)
                    {
                        if (values.Elements[i] is BoundValueInitializer ev)
                        {
                            body.Add(new IrAssign(Element(place, i, MapType(element, g.Location)), Constant(ev.Value, g.Location)));
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// Call depth of the generated init chain (TKT-11). P 58 calls the root init (level 1); every init of a nested instance
    /// is one level deeper and an IEC <c>__InstanceInit__</c> counts as one level, like an IEC call from P 0 (D-023). The
    /// limit is measured for this pattern (X12: F2 24); K is not measured and uses its cyclic limit 16.
    /// </summary>
    private void CheckInitDepth(ComponentTypeSymbol program)
    {
        if (InitName(program) is not { } root) return;
        var inits = _functions.Where(f => f.Kind == IrFunctionKind.Init).ToDictionary(f => f.Name, StringComparer.Ordinal);
        var memo = new Dictionary<string, (int Depth, List<string> Path, bool Iec)>(StringComparer.Ordinal);

        (int Depth, List<string> Path, bool Iec) Deepest(string name)
        {
            if (memo.TryGetValue(name, out var known)) return known;
            var best = (Depth: 0, Path: new List<string>(), Iec: false);
            foreach (var stmt in inits[name].Body)
            {
                var callee = stmt switch
                {
                    IrEval { Expression: IrCall c } when inits.ContainsKey(c.Function) => Deepest(c.Function),
                    IrEval { Expression: IrIecInstanceInit iec } => (Depth: 1, Path: [$"{iec.Pou}.__InstanceInit__"], Iec: true),
                    _ => (Depth: 0, Path: new List<string>(), Iec: false),
                };
                if (callee.Depth > best.Depth) best = callee;
            }

            var result = (best.Depth + 1, (List<string>)[name, .. best.Path], best.Iec);
            memo[name] = result;
            return result;
        }

        var (depth, path, iec) = Deepest(root);
        var limit = _c.Options.MaxInitCallDepth;
        var shown = "P 58 -> " + string.Join(" -> ", path);
        if (depth > limit)
        {
            _d.Add(SemanticErrors.CallDepth.Create(program.Location, depth, limit, _c.Options.Target, shown));
        }
        else if (iec && depth + 2 > limit)
        {
            _d.Add(SemanticErrors.CallDepthUnknown.Create(program.Location, depth));
        }
    }

    /// <summary>Binds the instance's ports, runs the type's init routine, and applies instance-specific data.</summary>
    private void InitInstance(ImmutableArray<IrStmt>.Builder body, IrPlace instance, ComponentTypeSymbol child,
        BoundObjectInitializer? oi, IrThisPlace self, FieldSymbol declaringField)
    {
        var members = oi?.Members ?? [];
        foreach (var mi in members.Where(m => m.Member is PortSymbol))
        {
            if (mi.Member is not PortSymbol port
                || !BindPort(body, instance, port, mi.Value, self, StorageName(declaringField, port), mi.Syntax.Span))
            {
                Error(mi.Syntax.Span, $"initializer of '{child.Name}.{mi.Member.Name}'");
            }
        }

        // Descendants may forward this instance's ports. The type's defaults run before the overrides below.
        if (InitName(child) is { } childInit)
        {
            body.Add(new IrEval(new IrCall(childInit, instance, [], IrTypes.Void)));
        }

        foreach (var mi in members.Where(m => m.Member is not PortSymbol))
        {
            switch (mi.Member, mi.Value)
            {
                case (FieldSymbol f, BoundValueInitializer v):
                    body.Add(new IrAssign(FieldPlace(instance, f, f.Location), Constant(v.Value, mi.Syntax.Span)));
                    break;

                case (FieldSymbol { Type: ArrayTypeSymbol { Element: { IsValue: true } el } } f, BoundArrayInitializer values):
                    for (var i = 0; i < values.Elements.Length; i++)
                    {
                        if (values.Elements[i] is BoundValueInitializer ev)
                        {
                            body.Add(new IrAssign(Element(new IrFieldPlace(instance, f.Name, MapType(f.Type, f.Location)), i, MapType(el, f.Location)),
                                Constant(ev.Value, mi.Syntax.Span)));
                        }
                    }

                    break;

                // D-049: the child's init routine has set the struct defaults; only the named fields are overridden
                case (FieldSymbol { Type: StructTypeSymbol st } f, BoundStructInitializer si):
                    InitStruct(body, FieldPlace(instance, f, f.Location), st, si, defaults: false, mi.Syntax.Span);
                    break;

                case (FieldSymbol { Type: ArrayTypeSymbol { Element: StructTypeSymbol st, Length: { } length } } f, BoundArrayInitializer values):
                    InitStructArray(body, FieldPlace(instance, f, f.Location), st, length, values, defaults: false, mi.Syntax.Span);
                    break;

                default:
                    Error(mi.Syntax.Span, $"initializer of '{child.Name}.{mi.Member.Name}'");
                    break;
            }
        }
    }

    /// <summary>
    /// Binds one reference member of <paramref name="instance"/>; targets are relative to <paramref name="self"/>, which
    /// also holds the elements of a slice in its member <paramref name="storageName"/> (D-005). False when unsupported.
    /// </summary>
    private bool BindPort(ImmutableArray<IrStmt>.Builder body, IrPlace instance, PortSymbol port, BoundInitializer value,
        IrThisPlace self, string storageName, SourceSpan at)
    {
        switch (port.Type, value)
        {
            case (_, BoundReferenceInitializer or BoundComputedInput):
                BindPortSlot(body, new IrFieldPlace(instance, port.Name, PortType(port)), port.Type, value, self, at);
                return true;

            case (ArrayTypeSymbol array, BoundArrayInitializer arr):
            {
                var portPlace = new IrFieldPlace(instance, port.Name, PortType(port));
                var elementType = PortSlotType(port, array.Element);
                IrPlace storage = portPlace;
                if (array.Length is null)
                {
                    // Slice: the elements live in a hidden member of the declaring instance (D-005).
                    storage = new IrFieldPlace(self, storageName, new IrArrayType(elementType, Math.Max(1, arr.Elements.Length)));
                    if (instance is not (IrThisPlace or IrFieldPlace { Base: IrThisPlace }))
                    {
                        Error(at, "reference arrays with inferred length in array elements");
                    }
                }

                for (var i = 0; i < arr.Elements.Length; i++)
                {
                    var element = arr.Elements[i];
                    BindPortSlot(body, Element(storage, i, elementType), array.Element, element, self, element.Syntax.Span);
                }

                if (array.Length is null)
                {
                    body.Add(new IrAssign(new IrFieldPlace(portPlace, "data", IrTypes.Pointer), new IrAddressOf(storage)));
                    body.Add(new IrAssign(new IrFieldPlace(portPlace, "count", IrTypes.UInt), new IrConst(IrTypes.UInt, (long)arr.Elements.Length)));
                }

                return true;
            }

            default:
                return false;
        }
    }

    private void BindPortSlot(ImmutableArray<IrStmt>.Builder body, IrPlace slot, TypeSymbol type,
        BoundInitializer value, IrThisPlace self, SourceSpan at)
    {
        if (!IsInputAccessor(slot.Type))
        {
            BindReference(body, slot, type, ((BoundReferenceInitializer)value).Target, self, at);
            return;
        }

        IrExpr pointer;
        IrExpr selector;
        if (value is BoundComputedInput computed)
        {
            pointer = new IrAddressOf(self);
            var shared = SharedInputGetter(computed.Getter);
            if (!ReferenceEquals(shared, computed.Getter))
            {
                if (!ReferenceEquals(SharedConstantGetter(computed.Getter), computed.Getter))
                    Report.Add("O09", "shared-constant-getter-bindings");
                else Report.Add("O07", "shared-getter-bindings");
            }
            selector = new IrBinary(IrBinaryOp.Add, new IrMethodLabel(MethodName(shared)),
                new IrConst(IrTypes.UInt, 1L), IrTypes.UInt);
        }
        else
        {
            var source = PlaceOf(((BoundReferenceInitializer)value).Target, self, null, at);
            if (IsInputAccessor(source.Type))
            {
                pointer = new IrLoad(InputPointer(source));
                selector = new IrLoad(InputSelector(source));
            }
            else
            {
                pointer = source is IrDerefPlace deref ? deref.Pointer : new IrAddressOf(source);
                selector = new IrConst(IrTypes.UInt, 0L);
            }
        }
        body.Add(new IrAssign(InputPointer(slot), pointer));
        body.Add(new IrAssign(InputSelector(slot), selector));
    }

    internal static IrFieldPlace InputPointer(IrPlace slot) => new(slot, "this", IrTypes.Pointer);

    internal static IrFieldPlace InputSelector(IrPlace slot) => new(slot, "m_get", IrTypes.UInt);

    /// <summary>Writes the reference to <paramref name="target"/> into <paramref name="slot"/> (pointer or interface reference).</summary>
    internal void BindReference(ImmutableArray<IrStmt>.Builder body, IrPlace slot, TypeSymbol referenceType, BoundExpression target, IrPlace self, SourceSpan at)
    {
        if (referenceType is not InterfaceSymbol iface)
        {
            body.Add(new IrAssign(slot, PointerTo(target, self, at)));
            return;
        }

        foreach (var stmt in BindInterface(slot, iface, target, self, null, at))
        {
            body.Add(stmt);
        }
    }

    /// <summary>
    /// Statements that make the interface reference at <paramref name="slot"/> designate <paramref name="target"/>:
    /// object address + label numbers of the implementing methods, or a copy of another interface reference.
    /// </summary>
    internal IEnumerable<IrStmt> BindInterface(IrPlace slot, InterfaceSymbol iface, BoundExpression target, IrPlace self,
        Func<VariableSymbol, IrPlace?>? locals, SourceSpan at)
    {
        if (target.Type is InterfaceSymbol)
        {
            var source = InterfacePlace(target, self, locals, at);
            yield return new IrAssign(new IrFieldPlace(slot, "this", IrTypes.Pointer), new IrLoad(new IrFieldPlace(source, "this", IrTypes.Pointer)));
            foreach (var m in iface.Methods)
            {
                yield return new IrAssign(new IrFieldPlace(slot, "m_" + m.Name, IrTypes.UInt), new IrLoad(new IrFieldPlace(source, "m_" + m.Name, IrTypes.UInt)));
            }

            yield break;
        }

        var instance = (ComponentTypeSymbol)target.Type;
        yield return new IrAssign(new IrFieldPlace(slot, "this", IrTypes.Pointer), PointerTo(target, self, at, locals));
        foreach (var m in iface.Methods)
        {
            var impl = (MethodSymbol)instance.LookupMember(m.Name)!;
            yield return new IrAssign(new IrFieldPlace(slot, "m_" + m.Name, IrTypes.UInt), new IrMethodLabel(MethodName(impl)));
        }
    }

    /// <summary>Place holding an interface reference (port, element of a reference array, ref local).</summary>
    internal IrPlace InterfacePlace(BoundExpression e, IrPlace self, Func<VariableSymbol, IrPlace?>? locals, SourceSpan at) =>
        PlaceOf(e, self, locals, at);

    /// <summary>
    /// Pointer value designating <paramref name="target"/> for a reference binding: the address of a variable,
    /// or – when the target is itself reached through a reference (port, ref local) – that reference's value.
    /// </summary>
    internal IrExpr PointerTo(BoundExpression target, IrPlace self, SourceSpan at, Func<VariableSymbol, IrPlace?>? locals = null) =>
        PlaceOf(target, self, locals, at) switch
        {
            IrDerefPlace d => d.Pointer,
            var p => new IrAddressOf(p),
        };

    internal IrPlace ReceiverPlace(BoundExpression? receiver, IrPlace self, SourceSpan at, Func<VariableSymbol, IrPlace?>? locals = null) =>
        receiver is null ? self : PlaceOf(receiver, self, locals, at);

    /// <summary>
    /// Place of a variable or element. References are dereferenced (ports and reference-array elements of scalar or
    /// instance type); interface references and reference arrays stay places of the reference itself.
    /// </summary>
    internal IrPlace PlaceOf(BoundExpression e, IrPlace self, Func<VariableSymbol, IrPlace?>? locals, SourceSpan at)
    {
        switch (e)
        {
            case BoundVariableAccess v:
            {
                if (locals?.Invoke(v.Variable) is { } local) return local;
                switch (v.Variable)
                {
                    case FieldSymbol f when v.Receiver is null && ExportedCell(f) is { } cell:
                        return cell with { Location = e.Syntax.Span };
                    case FieldSymbol f:
                        return FieldPlace(ReceiverPlace(v.Receiver, self, at, locals), f, at) with { Location = e.Syntax.Span };
                    case PortSymbol p:
                    {
                        if (locals is not null && _c.Options.Optimizations.HasFlag(OptimizationPasses.StaticReferences)
                            && ((v.Receiver is null ? ExportedPort(p) : null) ?? StaticPortTarget(v, p, self, at)) is { } direct)
                        {
                            Report.Add("O08", "direct-references");
                            return direct with { Location = e.Syntax.Span };
                        }
                        var slot = new IrFieldPlace(ReceiverPlace(v.Receiver, self, at, locals), p.Name, PortType(p)) { Location = e.Syntax.Span };
                        return slot.Type is IrPointerType ptr ? new IrDerefPlace(new IrLoad(slot), ptr.Target) : slot;
                    }
                    case IecFbMemberSymbol m:
                        return new IrFieldPlace(ReceiverPlace(v.Receiver, self, at, locals), m.Parameter.Name, MapType(m.Type, at)) { Location = e.Syntax.Span };
                    case StructFieldSymbol sf:
                        return FieldOf(ReceiverPlace(v.Receiver, self, at, locals), sf.Name, MapType(sf.Type, at)) with { Location = e.Syntax.Span };
                    case GlobalSymbol { IsExtern: true } g:
                        return new IrExternPlace(g.ExternTarget!.Variable.PlcSymbol, MapType(g.Type, at));
                    case GlobalSymbol g when _publics.Globals.TryGetValue(g, out var published):
                        return PublicRoot(published, MapType(g.Type, at));
                    case GlobalSymbol g:
                        return new IrGlobalPlace(g.FullName, MapType(g.Type, at));
                    case IecVariableSymbol iv:
                        return new IrExternPlace(iv.Variable.PlcSymbol, MapType(iv.Type, at));
                    default:
                        Error(at, $"access to {v.Variable.KindName} '{v.Variable.Name}' here");
                        return new IrGlobalPlace(v.Variable.Name, IrTypes.Int);
                }
            }

            // A13/A14: the adapter has no data of its own; it is the storage of the array it presents.
            case BoundGroupAdapter group:
                return PlaceOf(group.Items, self, locals, at);

            case BoundConstantArray constantArray:
                return ConstantArrayPlace(constantArray, at);

            case BoundElementAccess a:
            {
                var array = PlaceOf(a.Array, self, locals, at);
                IrExpr index;
                if (a.Index.ConstantValue is long c)
                {
                    index = new IrConst(IrTypes.Int, c);
                }
                else if (locals is not null && IndexExpression is { } lowerIndex)
                {
                    (array, index) = lowerIndex(array, a.Index);
                }
                else
                {
                    Error(at, "a non-constant index here");
                    index = new IrConst(IrTypes.Int, 0L);
                }

                var elementType = array.Type switch
                {
                    IrArrayType t => t.Element,
                    IrSliceType s => s.Element,
                    _ => IrTypes.Int,
                };
                var element = ElementOf(array, index, elementType, e.Syntax.Span) with { Location = e.Syntax.Span };
                return element is IrElementPlace && elementType is IrPointerType p ? new IrDerefPlace(new IrLoad(element), p.Target) : element;
            }

            default:
                Error(at, "this expression as a location");
                return new IrGlobalPlace("<error>", IrTypes.Int);
        }
    }

    private readonly Dictionary<ConstantSymbol, IrConstArrayPlace> _constantArrays = [];

    /// <summary>D-080: one table per constant, shared by every use and every instance of its type.</summary>
    private IrConstArrayPlace ConstantArrayPlace(BoundConstantArray e, SourceSpan at)
    {
        if (_constantArrays.TryGetValue(e.Constant, out var known)) return known with { Location = e.Syntax.Span };
        var type = (IrArrayType)MapType(e.Array, at);
        var values = ((ImmutableArray<object>)e.Constant.Value!)
            .Select(v => new IrConst(type.Element, type.Element is IrScalarType { IsReal: true } && v is long l ? (double)l : v))
            .ToImmutableArray();
        var name = e.Constant.Owner is { } owner ? $"{owner.FullName}.{e.Constant.Name}" : e.Constant.Name;
        var unique = name;
        for (var i = 2; _constantArrays.Values.Any(c => c.Name == unique); i++) unique = $"{name}_{i}";
        var place = new IrConstArrayPlace(unique, type, values);
        _constantArrays[e.Constant] = place;
        return place with { Location = e.Syntax.Span };
    }

    /// <summary>Set during function lowering to sequence a run-time index after its array place.</summary>
    internal Func<IrPlace, BoundExpression, (IrPlace Array, IrExpr Index)>? IndexExpression { get; set; }

    internal IrConst Constant(BoundExpression value, SourceSpan at)
    {
        var type = MapType(value.Type, at);
        var constant = value.ConstantValue ?? throw new InvalidOperationException("constant expected");
        return new IrConst(type, type is IrScalarType { IsReal: true } && constant is long l ? (double)l : constant);
    }

    /// <summary>
    /// Mosaic generates <c>&lt;POU&gt;__InstanceInit__</c> when the FB declaration (or a nested FB) has initial values
    /// (research: pou-calling-convention.md); calling a missing one is an assembler error.
    /// </summary>
    /// <summary>
    /// Whether an IEC FB has <c>__InstanceInit__</c>: own initial values or a nested FB type with one, at any depth (D-019,
    /// X11). A fixed point over the whole catalog; the former recursion stopped silently at depth 16 (O-05).
    /// </summary>
    internal bool IecHasInstanceInit(IecPou pou) =>
        (_fbsWithInit ??= _c.Iec.Catalog.FunctionBlocksWithInstanceInit()).Contains(pou.Name);

    private IReadOnlySet<string>? _fbsWithInit;

    internal Compilation Compilation => _c;

    /// <summary>O13: what the optional passes did in this lowering; the emitter completes it.</summary>
    internal OptimizationReport Report { get; }
}
