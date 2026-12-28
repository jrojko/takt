using Takt.Compiler.Analysis;
using Takt.Compiler.Binding;
using Takt.Compiler.Iec;
using Takt.Compiler.Symbols;
using Takt.Syntax;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using Takt.Syntax.Text;

namespace Takt.Compiler;

public enum TargetPlatform
{
    /// <summary>Foxtrot 2 (CP-2000, series I) – command-line compiler and stand-alone simulator.</summary>
    F2,

    /// <summary>Foxtrot CP-1000 (series K) – GUI compiler only, built-in simulator.</summary>
    K,

    /// <summary>Foxtrot CP-1001 (series L) – GUI compiler only, built-in simulator.</summary>
    L,
}

/// <summary>How <c>&gt;</c> and <c>&gt;=</c> of <c>float</c> and <c>double</c> treat NaN (D-062).</summary>
public enum RealComparisonMode
{
    /// <summary>IEEE 754: every ordered comparison with NaN is false.</summary>
    Ieee,

    /// <summary>The instructions of the ST compiler. On K and L and on F2 before the fix of GTF/GTDF <c>&gt;</c> and
    /// <c>&gt;=</c> with NaN are true; on F2 the forms of the new ST compiler, which follow IEEE 754 there.</summary>
    Platform,
}

[Flags]
public enum OptimizationPasses
{
    None = 0,
    InlineScalarReturns = 1,
    StaticReferences = 2,
    InstanceSpecialization = 4,
    ConstantPropagation = 8,
    LoopUnrolling = 16,
    CommonSubexpressions = 32,
    Devirtualization = 64,
    Peephole = 128,
    SharedInitializers = 256,
    SharedTimers = 512,
}

public sealed record CompilationOptions(TargetPlatform Target = TargetPlatform.F2)
{
    /// <summary>Collect semantic symbol data for editor features without changing diagnostics or binding.</summary>
    public bool IncludeEditorSymbols { get; init; }
    public IReadOnlySet<int> OccupiedIecProcesses { get; init; } = new HashSet<int>();

    /// <summary>Behaviour of the comparisons of reals at run time. Constants are always folded by IEEE 754.</summary>
    public RealComparisonMode RealComparisons { get; init; } = RealComparisonMode.Ieee;

    /// <summary>Independently selectable optimization passes for controlled comparisons.</summary>
    public OptimizationPasses Optimizations { get; init; }

    public string? StringLiteralEncoding { get; init; }

    /// <summary>D-089: the <c>"export"</c> section of the project (strategy of device types, segments of the export root).</summary>
    public Exports.ExportOptions Export { get; init; } = Exports.ExportOptions.Default;
    public Exports.EntityContracts Contracts { get; init; } = Exports.EntityContracts.Standard;

    /// <summary>Case-sensitive project symbols enabled initially in every source file.</summary>
    public IReadOnlyCollection<string> Defines { get; init; } = [];

    public IReadOnlyCollection<string> GetPreprocessorDefines() => Target switch
    {
        TargetPlatform.F2 => [.. Defines, "FOXTROT_2"],
        TargetPlatform.K => [.. Defines, "FOXTROT_K"],
        TargetPlatform.L => [.. Defines, "FOXTROT_L"],
        _ => Defines,
    };

    /// <summary>
    /// Maximum nesting of calls counted from the cyclic process (P0 → program.Takt() = 1).
    /// Measured in research (memory-model.md): F2 17 levels OK / 18 overflow; K simulator 16 OK / 32 overflow,
    /// exact limit unknown → 16 is the verified safe value. L (X12, built-in simulator): the call chain Takt generates
    /// (parameters, frames, calls through interfaces) runs at 24 levels and overflows at 25.
    /// </summary>
    public int MaxCallDepth => Target switch
    {
        TargetPlatform.F2 => 17,
        TargetPlatform.L => 24,
        _ => 16,
    };

    /// <summary>
    /// Maximum nesting of the generated init chain from P 58 (P 58 → root init = 1). Experiment X12 (F2 simulator): a chain of
    /// CAL + LINK – the pattern of the init routines, frames up to 400 bytes – runs at 24 levels and overflows at 25, from P 58
    /// as from P 0. The L simulator has the same limit for this chain (frames of 100 bytes run at 24 levels, frames of
    /// 200 bytes overflow its smaller stack). K is not measured: its cyclic limit (16) is used.
    /// </summary>
    public int MaxInitCallDepth => Target == TargetPlatform.K ? 16 : 24;
}

/// <summary>
/// A semantically analysed Takt program: symbols, bound bodies and diagnostics.
/// Programs with errors are never passed to a backend.
/// </summary>
public sealed class Compilation
{
    internal Compilation(CompilationOptions options, IecScope iec)
    {
        Options = options;
        Iec = iec;
    }

    public CompilationOptions Options { get; }

    public IReadOnlyList<ProgramProcessMethod> ProcessMethods { get; internal set; } = [];

    /// <summary>
    /// Whether a key of <see cref="SourceTexts"/> is a runtime source which the compiler adds by itself (JSON scanner,
    /// calendar, tangent), not a file of the project.
    /// </summary>
    public bool IsBuiltInSource(string path) => _runtimes.Keys.Any(unit => unit.FilePath == path);

    // Trust the parser result we added, never a caller-supplied path or structural AST equality.
    private readonly Dictionary<CompilationUnit, RuntimeKind> _runtimes = new(ReferenceEqualityComparer.Instance);
    internal RuntimeKind RuntimeOf(CompilationUnit unit) => _runtimes.GetValueOrDefault(unit);

    private void AddRuntime(RuntimeKind kind, SourceText source, Func<SourceText, CompilationUnit> parse)
    {
        // Keep the user's spelling and source text even in case of a diagnostic name collision.
        var key = source.FilePath;
        for (var n = 1; Units.Any(unit => unit.FilePath.Equals(key, StringComparison.OrdinalIgnoreCase)); n++)
            key = $"{source.FilePath}.builtin{n}";
        if (key != source.FilePath) source = new SourceText(key, source.Content);
        var unit = parse(source);
        _runtimes.Add(unit, kind);
        Units.Add(unit);
        SourceTexts.Add(key, source.Content);
    }

    /// <summary>Member name which editor support inserts at the cursor to learn the receiver type.</summary>
    public const string EditorProbeName = "__taktProbe__";

    /// <summary>Receiver of <see cref="EditorProbeName"/>; <c>IsStatic</c> for access through a type name.</summary>
    public (TypeSymbol Type, bool IsStatic)? EditorProbe { get; internal set; }

    /// <summary>True when <see cref="EditorProbeName"/> follows the <c>json</c> namespace.</summary>
    public bool EditorProbeJson { get; internal set; }

    /// <summary>True when <see cref="EditorProbeName"/> follows <c>Cycle</c>.</summary>
    public bool EditorProbeCycle { get; internal set; }

    public string? EditorProbeTasks { get; internal set; }

    /// <summary>Visible unqualified symbols at an editor name probe.</summary>
    public IReadOnlyList<Symbol> EditorScopeSymbols { get; internal set; } = [];

    /// <summary>Members visible at a qualified editor probe.</summary>
    public IReadOnlyList<Symbol> EditorProbeSymbols { get; internal set; } = [];

    /// <summary>Name-only source spans and the symbols they resolved to.</summary>
    public List<EditorSymbolUse> EditorSymbolUses { get; } = [];

    /// <summary>The probed member access is on a local signal.</summary>
    public bool EditorProbeSignal { get; internal set; }

    /// <summary>Resolved uses of built-in members (see <see cref="Builtins.BuiltinMembers"/>).</summary>
    public List<Builtins.BuiltinMemberUse> BuiltinMemberUses { get; } = [];

    public NamespaceSymbol GlobalNamespace { get; } = new("<global>", null);

    public IecScope Iec { get; }

    public List<CompilationUnit> Units { get; } = [];

    /// <summary>Source text per file path (for comments and line information in generated code).</summary>
    public Dictionary<string, string> SourceTexts { get; } = new(StringComparer.Ordinal);

    public List<ComponentTypeSymbol> Types { get; } = [];

    public List<InterfaceSymbol> Interfaces { get; } = [];

    public List<FunctionSymbol> Functions { get; } = [];

    public List<GlobalSymbol> Globals { get; } = [];

    public List<EnumTypeSymbol> Enums { get; } = [];

    public List<StructTypeSymbol> Structs { get; } = [];

    /// <summary>The root program (null if missing or ambiguous).</summary>
    public ComponentTypeSymbol? Program { get; internal set; }

    /// <summary>
    /// Library mode (D-057): no Takt program, at least one [IecExport] type. The exported types are function blocks for ST
    /// programs that the task configuration of the Mosaic project runs; Takt generates no cyclic process.
    /// </summary>
    public bool IsLibrary { get; internal set; }

    /// <summary>
    /// Device types and instances selected for the web and Home Assistant (D-088); computed by semantic analysis,
    /// <see cref="Exports.DeviceExports.Empty"/> before it.
    /// </summary>
    public Exports.DeviceExports DeviceExports { get; internal set; } = Exports.DeviceExports.Empty;
    internal Exports.ContractBindings? ContractBindings { get; set; }

    /// <summary>Instance-aware graph produced by semantic analysis, including on graph diagnostic errors.</summary>
    public DependencyGraph? Dependencies { get; internal set; }

    private CallGraph? _callGraph;
    internal IReadOnlyList<DependencySite> DependencySites { get; set; } = [];

    /// <summary>Type-level call information for existing consumers. Recursion checks use <see cref="Dependencies"/>.</summary>
    public CallGraph CallGraph => LazyInitializer.EnsureInitialized(ref _callGraph, () => new CallGraph(DependencySites, Types));

    public IReadOnlyList<Diagnostic> Diagnostics { get; internal set; } = [];

    public bool HasErrors => Diagnostics.Any(d => d.IsError);

    /// <summary>Analyses already parsed compilation units.</summary>
    public static Compilation Create(IEnumerable<CompilationUnit> units, IecCatalog? catalog = null, CompilationOptions? options = null)
    {
        var compilation = new Compilation(options ?? new CompilationOptions(), new IecScope(catalog ?? IecCatalog.Empty));
        compilation.Units.AddRange(units);
        if (compilation.Units.Any(unit => unit.ReadsJson))
            compilation.AddRuntime(RuntimeKind.Json, JsonScanner.Source(), JsonScanner.Parse);

        if (compilation.Units.Any(unit => unit.ComposesCalendar))
            compilation.AddRuntime(RuntimeKind.Calendar, CalendarRuntime.Source(), CalendarRuntime.Parse);

        if (compilation.Units.Any(unit => unit.UsesTangent))
            compilation.AddRuntime(RuntimeKind.Tangent, TangentRuntime.Source(), TangentRuntime.Parse);

        var diagnostics = new DiagnosticBag();
        new SemanticAnalyzer(compilation, diagnostics).Run();
        compilation.Diagnostics = diagnostics.ToSortedList();
        return compilation;
    }

    /// <summary>
    /// Parses and analyses source files. Syntax errors are returned and semantic analysis is skipped
    /// for the whole program (a partial program would produce misleading follow-up errors).
    /// </summary>
    public static (Compilation? Compilation, IReadOnlyList<Diagnostic> Diagnostics) FromSources(
        IEnumerable<Syntax.Text.SourceText> sources, IecCatalog? catalog = null, CompilationOptions? options = null)
    {
        options ??= new CompilationOptions();
        foreach (var symbol in options.Defines)
        {
            if (!SyntaxParser.IsUserDefine(symbol))
            {
                return (null, [SyntaxErrors.PreprocessorDirective.Create(SourceSpan.None,
                    $"invalid or reserved build symbol '{symbol}'")]);
            }
        }
        var defines = options.GetPreprocessorDefines();

        var sourceList = sources.ToList();
        var results = sourceList.Select(source => SyntaxParser.Parse(source, defines)).ToList();
        var syntaxDiagnostics = results.SelectMany(r => r.Diagnostics).ToList();
        if (syntaxDiagnostics.Any(d => d.IsError) || results.Any(r => r.Root is null))
        {
            return (null, syntaxDiagnostics);
        }

        var compilation = Create(results.Select(r => r.Root!), catalog, options);
        foreach (var source in sourceList)
        {
            compilation.SourceTexts[source.FilePath] = source.Content;
        }

        compilation.Diagnostics = [.. syntaxDiagnostics, .. compilation.Diagnostics];
        return (compilation, compilation.Diagnostics);
    }
}

/// <summary>A resolved symbol use whose source span contains only the identifier.</summary>
public sealed record EditorSymbolUse(SourceSpan Span, Symbol Symbol);

/// <summary>Editor representation for enum entries, which are synthesized values rather than declared symbols.</summary>
public sealed class EditorSyntheticSymbol(string name, string kindName, SourceSpan location) : Symbol(name, location)
{
    public override string KindName => kindName;
}
