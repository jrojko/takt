using System.Collections.Immutable;
using Takt.Compiler.Exports;
using Takt.Syntax.Text;

namespace Takt.Compiler.IR;

// ---------------------------------------------------------------------------
// Takt intermediate representation (IR).
//
// Separates language semantics from the xPRO instruction set: no stack, no instructions,
// no mangled names. A backend maps
//   * IrStruct  → instance layout (one per Takt type/program),
//   * IrFunction → subroutine (method: implicit `this`; init routine; free function),
//   * places    → addressing (absolute, relative to `this`, frame, parameter block, through a reference),
//   * linear statements with labels and conditional jumps → control flow.
// Names are Takt names (qualified for types/functions); uniqueness is guaranteed by the lowering,
// adapting them to a case-insensitive assembler is the backend's job (D-008).
// ---------------------------------------------------------------------------

public enum IrScalar
{
    Bool,
    Byte,
    SByte,
    Short,
    UShort,
    Int,
    UInt,
    Float,
    Time,
    Word,
    DWord,
    Date,
    TimeOfDay,
    DateAndTime,
    Double,
}

public abstract record IrType;

public sealed record IrScalarType(IrScalar Kind) : IrType
{
    public bool IsNarrowInteger => Kind is IrScalar.Byte or IrScalar.SByte or IrScalar.Short or IrScalar.UShort or IrScalar.Word;

    public bool IsSigned => Kind is IrScalar.SByte or IrScalar.Short or IrScalar.Int or IrScalar.Time or IrScalar.TimeOfDay;

    /// <summary>
    /// The value on the stack is a signed 32-bit integer (D-030, R3-01): signed types, and byte and ushort as well, whose
    /// arithmetic keeps a C#-like int intermediate (1 - 2 = -1). A stored byte or ushort is zero-extended, so it is the
    /// same number read either way.
    /// </summary>
    public bool ComputesSigned => IsSigned || Kind is IrScalar.Byte or IrScalar.UShort;

    /// <summary>DATE, DATE_AND_TIME and double: 64-bit LREAL, two levels of the operand stack (D-047, D-053).</summary>
    public bool IsWide => Kind is IrScalar.Date or IrScalar.DateAndTime or IrScalar.Double;

    /// <summary>float (REAL) or double (LREAL).</summary>
    public bool IsReal => Kind is IrScalar.Float or IrScalar.Double;

    public override string ToString() => Kind.ToString().ToLowerInvariant();
}

/// <summary>A reference (address of a scalar or instance). References to bool hold a bit address (D-003).</summary>
public sealed record IrPointerType(IrType Target) : IrType
{
    public override string ToString() => $"ref {Target}";
}

/// <summary>Instance of a Takt type (<see cref="IrStruct"/>) or of an IEC function block (<paramref name="IsIec"/>).</summary>
/// <param name="IsData">A data structure with value semantics (D-049): a Takt struct (<see cref="IrStruct.IsData"/>) or,
/// with <paramref name="IsIec"/>, an IEC STRUCT; assignment copies it as a block.</param>
public sealed record IrStructType(string Name, bool IsIec = false, bool IsData = false) : IrType
{
    public override string ToString() => (IsData ? "struct " : "") + (IsIec ? $"iec {Name}" : Name);
}

/// <summary>Zero-terminated text, with a leading loss flag for a tracked string.</summary>
public sealed record IrStringType(int Capacity, bool IsTracked = false) : IrType
{
    public override string ToString() => $"string[{Capacity}{(IsTracked ? " tracked" : "")}]";
}

public sealed record IrVoidType : IrType
{
    public override string ToString() => "void";
}

public sealed record IrArrayType(IrType Element, int Length) : IrType
{
    public override string ToString() => $"{Element}[{Length}]";
}

/// <summary>
/// Reference to an object through an interface (D-006 revised, verified in X4): the object address plus the
/// label number of the implementation of every interface method, in interface order (slot k).
/// </summary>
public sealed record IrInterfaceRefType(string Interface) : IrType
{
    public override string ToString() => $"iref {Interface}";
}

/// <summary>Reference array with length inferred per instance (D-005): { pointer data; udint count }.</summary>
public sealed record IrSliceType(IrType Element) : IrType
{
    public override string ToString() => $"{Element}[]";
}

public static class IrTypes
{
    public static readonly IrVoidType Void = new();
    public static readonly IrScalarType Bool = new(IrScalar.Bool);
    public static readonly IrScalarType Int = new(IrScalar.Int);
    public static readonly IrScalarType UInt = new(IrScalar.UInt);
    public static readonly IrScalarType Time = new(IrScalar.Time);
    public static readonly IrScalarType Float = new(IrScalar.Float);
    public static readonly IrScalarType Double = new(IrScalar.Double);
    public static readonly IrPointerType Pointer = new(Void);
}

// --- Module structure --------------------------------------------------------------

public enum IrPortKind
{
    In,
    Out,
    Ref,
}

/// <param name="Port">Set for reference members (ports); in/out ports of an [IecExport] type form the IEC interface.</param>
public sealed record IrField(string Name, IrType Type, IrPortKind? Port = null);

/// <summary>Layout of a component instance; field order = Takt declaration order.</summary>
/// <param name="IecExportName">Name of the IEC FUNCTION_BLOCK when the type is marked [IecExport] (D-029): its layout is the
/// one the ST compiler makes from the generated adapter.</param>
/// <param name="IsData">Takt struct (D-049): emitted as <c>#struct</c>, not as an instance layout.</param>
public sealed record IrStruct(string Name, ImmutableArray<IrField> Fields, SourceSpan Location, string? IecExportName = null, bool IsData = false);

/// <summary>Global variable owned by the Takt program (<c>global</c>).</summary>
public sealed record IrGlobal(string Name, IrType Type, bool Retain, object? Initial, SourceSpan Location);

public sealed record IrVariable(string Name, IrType Type);

public enum IrFunctionKind
{
    /// <summary>Method: called with the instance address (this).</summary>
    Method,

    /// <summary>Initializer of an instance: binds references and sets initial values (run before the first cycle).</summary>
    Init,

    /// <summary>Stand-alone function without instance.</summary>
    Function,
}

/// <param name="ParamBlock">Function whose static parameter block holds the parameters: the function itself, or – for a
/// method implementing an interface method – that interface method, so that callers through the interface need not know
/// the implementation (verified in X4).</param>
/// <param name="IsVirtual">The method implements an interface method and can be called through an interface reference.</param>
public sealed record IrFunction(
    string Name,
    IrFunctionKind Kind,
    string? Owner,
    IrType? ReturnType,
    ImmutableArray<IrVariable> Parameters,
    ImmutableArray<IrVariable> Locals,
    ImmutableArray<IrStmt> Body,
    SourceSpan Location,
    string? ParamBlock = null,
    bool IsVirtual = false)
{
    public bool IsInputGetter { get; init; }

    /// <summary>
    /// O15: the first locals whose values the caller leaves on the operand stack below the address of the instance, the last one
    /// on top. Such a routine has no parameters.
    /// </summary>
    public int StackArguments { get; init; }

    /// <summary>
    /// The body starts by copying the parameters from the block into the frame (<see cref="IsVirtual"/>, or a method that
    /// can be active twice at once in different instances, R3-02). The block's resting defaults are restored right after.
    /// </summary>
    public bool SavesParameters { get; init; }
}

/// <summary>Interface method: slot order and parameter block shared by all implementations.</summary>
public sealed record IrInterfaceMethod(string Name, string FullName, ImmutableArray<IrVariable> Parameters, IrType ReturnType);

public sealed record IrInterface(string Name, ImmutableArray<IrInterfaceMethod> Methods);

/// <summary>
/// Cell of the PUBLIC mirror (D-034): storage of a published variable outside the instance, exported to <c>.pub</c>
/// (<see cref="Public"/>) and/or <c>TecoApi.pub</c> (<see cref="Api"/>). Cells of unpublished instances of an indirect
/// field have neither flag.
/// </summary>
public sealed record IrPublicCell(ImmutableArray<PathSegment> Path, IrType Type, bool Public, bool Api, SourceSpan Location = default, bool Out = false)
{
    /// <summary>D-089: a member of the 8-byte header of an export segment; the backend gives the constant ones their initial value.</summary>
    public IrExportHeader? Header { get; init; }
}

/// <summary>Members of the header of an export segment (D-089): marker, outer length, tag <c>01 02</c>, inner length.</summary>
public enum IrExportHeader
{
    Mark,
    Length,
    Tag,
    InnerLength,
}

/// <summary>A segment of the export root (D-089) in project order; only segments with data exist.</summary>
public sealed record IrExportSegment(string Name, int Period);

/// <summary>A readable property of an exported instance: the cell that holds its value and how the value gets there.</summary>
/// <param name="Full">D-091: the instance has strategy <c>full</c>. A property with <see cref="ExportStorage.Field"/> then lies inside the
/// instance block <see cref="Cell"/>: member <see cref="Member"/> of element <see cref="Element"/> (null for a single instance).</param>
public sealed record IrExportProperty(string Instance, string Property, string Segment, ImmutableArray<PathSegment> Cell, IrType Type,
    ExportStorage Storage, ExportTargets Targets, bool Full = false, int? Element = null, string? Member = null);

/// <summary>
/// D-091: the block of an exported declaration of strategy <c>full</c> in its segment: the instance (or the whole component array)
/// itself, moved out of its owner into the cell <see cref="Cell"/>; the owner keeps a pointer to it (as D-034 does for a field).
/// </summary>
/// <param name="Instance">The declaration as in <c>.pub</c> (<c>House.pokoje</c>); <see cref="Elements"/> are its instances.</param>
/// <param name="Type">The struct of the instance type, or an array of it.</param>
public sealed record IrExportInstance(string Instance, string Segment, ImmutableArray<PathSegment> Cell, IrType Type, string TypeName,
    ImmutableArray<string> Elements);

/// <summary>
/// The shared web / Home Assistant export (D-089): segments of the root <see cref="ExportLayout.Root"/> and the properties in them.
/// The cells are part of <see cref="IrModule.Publics"/>; the backend computes the offsets (<see cref="ExportLayout"/>).
/// </summary>
public sealed record IrExport(ImmutableArray<IrExportSegment> Segments, ImmutableArray<IrExportProperty> Properties)
{
    /// <summary>D-091: blocks of the instances of strategy <c>full</c>, in layout order.</summary>
    public ImmutableArray<IrExportInstance> Instances { get; init; } = [];
}

/// <summary>
/// The command channel (D-090): the mailboxes in the order the PLC serves them (Home Assistant, then the web; none when the clients write
/// every command themselves, D-107), the number of argument members of a mailbox and the command table. The mailbox cells are part of <see cref="IrModule.Publics"/> (root
/// <see cref="CommandMailbox.Root"/>); the backend computes the offsets (<see cref="CommandLayout"/>).
/// </summary>
public sealed record IrCommands(ImmutableArray<string> Mailboxes, int Arguments, ImmutableArray<CommandEntry> Commands);

/// <summary>D-106: one value of a direct write: the parameter of the command, or the constant as the PLC stores it.</summary>
public sealed record IrDirectValue(IrPlace Place, string? Parameter, object? Constant);

/// <summary>Whole program. <see cref="Root"/> is the program struct; the PLC calls <see cref="Entry"/> every cycle.</summary>
public sealed record IrModule(
    string Name,
    ImmutableArray<IrGlobal> Globals,
    ImmutableArray<IrStruct> Structs,
    ImmutableArray<IrFunction> Functions,
    string Root,
    ImmutableSortedDictionary<int, ImmutableArray<string>> Processes,
    string? RootInit,
    ImmutableArray<string> SourceFiles,
    ImmutableArray<IrInterface> Interfaces = default,
    ImmutableArray<IrPublicCell> Publics = default)
{
    /// <summary>
    /// Library mode (D-057): no program and no cyclic process. <see cref="Root"/> is then an empty synthetic struct whose
    /// init routine (<see cref="RootInit"/>) sets the initial values of the globals in P 58.
    /// </summary>
    public bool IsLibrary => Root == IrLowering.LibraryRoot;

    public string? Entry => Processes.TryGetValue(0, out var cycle) ? cycle[0] : null;

    /// <summary>Optional program method called after generated initialization in P 58.</summary>
    public string? Startup { get; init; }

    /// <summary>O13: counters of the optional passes, completed by the backend during emission.</summary>
    public OptimizationReport? Optimization { get; init; }

    /// <summary>Program methods called every cycle before <see cref="Entry"/> (web view command dispatchers, D-041).</summary>
    public ImmutableArray<string> CycleBefore { get; init; } = [];

    /// <summary>Optional user methods called immediately before and after <see cref="Entry"/>.</summary>
    public string? CycleStart { get; init; }
    public string? CycleEnd { get; init; }

    /// <summary>Program methods called every cycle after <see cref="Entry"/> and the IEC programs (packing of web view states).</summary>
    public ImmutableArray<string> CycleAfter { get; init; } = [];

    /// <summary>Hidden flags for firstCycle(), allocated only when a lowered expression reads the active flag.</summary>
    public (IrGlobalPlace Active, IrGlobalPlace Pending)? FirstCycle { get; init; }

    /// <summary>D-082: variables of <c>Cycle.Delta</c>, allocated only when a lowered expression reads it.</summary>
    public (IrGlobalPlace Delta, IrGlobalPlace Previous, IrGlobalPlace Running)? CycleDelta { get; init; }

    /// <summary>D-082: the variable of <c>Cycle.Count</c>, allocated only when a lowered expression reads it.</summary>
    public IrGlobalPlace? CycleCount { get; init; }

    /// <summary>Layouts of the web views (D-041): fields, bits and command codes for <c>&lt;name&gt;.web.json</c>.</summary>
    public ImmutableArray<WebViewLayout> WebViews { get; init; } = [];

    /// <summary>D-089: the export root (segments, properties), or null when no instance is exported.</summary>
    public IrExport? Export { get; init; }

    /// <summary>
    /// Program methods called at the end of every cycle in P 64, after the [EndCycle] methods: materialized properties and change markers
    /// of the export (D-089).
    /// </summary>
    public ImmutableArray<string> CycleFinal { get; init; } = [];

    /// <summary>D-090: the command channel (mailboxes, command table), or null when no exported instance has a command.</summary>
    public IrCommands? Commands { get; init; }
}

// --- Places (assignable locations) ---------------------------------------------------

public abstract record IrPlace(IrType Type)
{
    public SourceSpan Location { get; init; }

    // Distinct source occurrences can name the same storage location.
    public virtual bool Equals(IrPlace? other) =>
        other is not null && EqualityContract == other.EqualityContract && Equals(Type, other.Type);

    public override int GetHashCode() => HashCode.Combine(EqualityContract, Type);
}

public sealed record IrGlobalPlace(string Name, IrType Type) : IrPlace(Type);

/// <summary>Variable provided by IEC/Mosaic (VAR_GLOBAL or I/O symbol), referenced by its PLC symbol name.</summary>
public sealed record IrExternPlace(string PlcSymbol, IrType Type) : IrPlace(Type);

/// <summary>Cell of the PUBLIC mirror, addressed by its path (D-034).</summary>
public sealed record IrPublicPlace(ImmutableArray<PathSegment> Path, IrType Type) : IrPlace(Type);

/// <summary>
/// Elements of a published array whose elements have their own mirror paths (D-074), or - with <see cref="Index"/> - the element
/// chosen at run time. Only the lowering handles it: it turns a leaf into a cell (constant index) or a table dereference.
/// <see cref="Over"/> is the same place spelled over the element chosen at run time (members and constant indices below it), null for
/// that element itself: a second run-time index reaches the element through a table of pointers to the elements.
/// </summary>
public sealed record IrPublicArrayPlace(ImmutableArray<ImmutableArray<PathSegment>> Elements, IrExpr? Index, IrType Type, IrPlace? Over = null)
    : IrPlace(Type);

/// <summary>The current instance (<c>this</c>).</summary>
public sealed record IrThisPlace(IrType Type) : IrPlace(Type);

/// <summary>The singleton root program instance.</summary>
public sealed record IrRootPlace(IrType Type) : IrPlace(Type);

public sealed record IrFieldPlace(IrPlace Base, string Field, IrType Type) : IrPlace(Type);

/// <summary>Local variable of the current function (frame).</summary>
public sealed record IrLocalPlace(string Name, IrType Type) : IrPlace(Type);

/// <summary>Parameter of <paramref name="Function"/> (static parameter block, D-004).</summary>
public sealed record IrParamPlace(string Function, string Name, IrType Type) : IrPlace(Type);

/// <summary>
/// A static, never written instance of a data structure: all zero (D-049). Copying it clears a local struct; the backend
/// also takes member offsets for access through references from it.
/// </summary>
public sealed record IrStructZeroPlace(IrType Type) : IrPlace(Type);

/// <summary>
/// A constant array in code memory (D-080): <c>#data byte</c> with the little endian image of <paramref name="Values"/>, read only.
/// <paramref name="Name"/> is unique in the module (one table per constant, not per instance).
/// </summary>
public sealed record IrConstArrayPlace(string Name, IrType Type, ImmutableArray<IrConst> Values) : IrPlace(Type)
{
    public IrArrayType Array => (IrArrayType)Type;
}

/// <summary>Target of a reference (implicit dereference of ports, ref locals, ref parameters).</summary>
public sealed record IrDerefPlace(IrExpr Pointer, IrType Type) : IrPlace(Type)
{
    /// <summary>Optional cached bit address of the same immutable data reference.</summary>
    public IrExpr? BitPointer { get; init; }
}

public sealed record IrElementPlace(IrPlace Array, IrExpr Index, IrType Type) : IrPlace(Type)
{
    /// <summary>The compiler has proved that the index is within the fixed array dimensions.</summary>
    public bool IndexInRange { get; init; }
}

// --- Expressions ------------------------------------------------------------------------

public abstract record IrExpr(IrType Type);

/// <summary>Constant: bool, long (integers, time in ms) or double.</summary>
public sealed record IrConst(IrType Type, object Value) : IrExpr(Type);

public sealed record IrLoad(IrPlace Place) : IrExpr(Place.Type);

/// <summary>Address of a place (creates a reference).</summary>
public sealed record IrAddressOf(IrPlace Place) : IrExpr(new IrPointerType(Place.Type));

public enum IrUnaryOp
{
    Not,
    Negate,
    /// <summary>~ (D-048): complement within the width of the type.</summary>
    BitNot,
    RoundDouble,
    FloorDouble,
    IsNaN,
    IsFinite,
    IsInfinity,
    /// <summary>D-072: one xPRO instruction of the real type of the operand (SIN/SIND, COS/COSD, TAN/TAND, ASN/ASND, ACS/ACSD, ATN/ATND, SQR/SQRD).</summary>
    Sin,
    Cos,
    Tan,
    Asin,
    Acos,
    Atan,
    Sqrt,
    Exp,
    Ln,
    /// <summary>Base 10 logarithm (LOG/LOGD).</summary>
    Log,
    /// <summary>ABS/ABSD of a real, ABSL of an int.</summary>
    Abs,
    /// <summary>D-082: <c>elapsed()</c>: the unsigned minimum of the 32-bit difference and 2147483647 (MIN).</summary>
    LimitElapsed,
}

public sealed record IrUnary(IrUnaryOp Op, IrExpr Operand, IrType Type) : IrExpr(Type);

public enum IrBinaryOp
{
    Add,
    Sub,
    Mul,
    Div,
    Rem,
    Eq,
    Ne,
    Lt,
    Le,
    Gt,
    Ge,
    And,
    Or,
    Xor,
    /// <summary>Shift of the left operand (unsigned integer or bit string) by the right operand (D-048).</summary>
    Shl,
    Shr,
    /// <summary>D-072: POW/POWD, both operands real of the same type.</summary>
    Pow,
    /// <summary>
    /// D-062: <c>a &lt;= b</c> of two <c>float</c> or two <c>double</c> on F2 in the mode <c>ieee</c>: LTF/LTDF, then OR with
    /// the equality flag %S0.0 which the comparison sets, as the ST compiler builds it since the fix of GTF/GTDF.
    /// </summary>
    LeByEqualFlag,
    /// <summary>
    /// D-062: <c>a &gt;= b</c> of two <c>float</c> or two <c>double</c> on F2 in the mode <c>platform</c>: GTF/GTDF, then OR
    /// with the equality flag %S0.0, as the ST compiler builds it since the fix of GTF/GTDF.
    /// </summary>
    GeByEqualFlag,
}

/// <summary>Binary operation; both operands have the same type, whose signedness selects the instruction.</summary>
public sealed record IrBinary(IrBinaryOp Op, IrExpr Left, IrExpr Right, IrType Type) : IrExpr(Type);

/// <summary>
/// Conversion. Implicit (D-016): widening, or reinterpretation of a 32-bit intermediate. <paramref name="Explicit"/>
/// (D-045): value conversion – a narrow integer target wraps around (sign/zero extension of the low bits), REAL → integer
/// truncates toward zero, integer → REAL rounds.
/// </summary>
public sealed record IrConvert(IrExpr Operand, IrType Type, bool Explicit = false) : IrExpr(Type);

/// <summary>Index of one dimension, checked to be 0 .. <paramref name="Length"/> − 1 at run time (RCHK, D-054).</summary>
public sealed record IrIndexCheck(IrExpr Operand, int Length) : IrExpr(IrTypes.Int);

/// <summary>
/// Rising edge of <paramref name="Operand"/> (D-066): the instruction LETX with one stored bit, <paramref name="State"/>, a
/// member of this instance. The result is the operand and not the stored bit; the stored bit becomes the operand.
/// </summary>
public sealed record IrEdge(IrExpr Operand, IrFieldPlace State) : IrExpr(IrTypes.Bool);


/// <summary>
/// Concatenation of strings (D-050). Every part is a string constant or a load of a string place; the parts of an
/// untracked template (<paramref name="Direct"/>, X10) may also be conversions of scalars, which write straight into the
/// destination.
/// </summary>
public sealed record IrStringConcat(ImmutableArray<IrExpr> Parts, bool IsTracked = false, bool Direct = false)
    : IrExpr(new IrStringType(255, IsTracked));

/// <summary>
/// IEC string function (D-050): LEFT, RIGHT, MID, INSERT, DELETE, REPLACE (string result) or LEN, FIND (integer). String
/// arguments are constants or loads of string places; positions are 1-based as in IEC, or start at 0 with
/// <paramref name="ZeroBased"/> (the built-in string methods).
/// </summary>
public sealed record IrStringOp(string Function, ImmutableArray<IrExpr> Arguments, IrType Type, bool ZeroBased = false) : IrExpr(Type);

/// <summary>
/// The text of the string operand <paramref name="Source"/> from byte <paramref name="Offset"/> (0 .. length) up to its
/// terminator, without a copy. It is only valid as an operand of a comparison.
/// </summary>
public sealed record IrStringSuffix(IrExpr Source, IrExpr Offset, IrStringType TextType) : IrExpr(TextType);

/// <summary>Call of a Takt function. <see cref="Receiver"/> = instance for methods/init routines.</summary>
public sealed record IrCall(string Function, IrPlace? Receiver, ImmutableArray<IrExpr> Arguments, IrType Type) : IrExpr(Type)
{
    /// <summary>
    /// Indexes of omitted arguments whose default is the resting value of the parameter block (D-063): the block holds
    /// it already, so the caller need not write it. <see cref="Arguments"/> still carries the constant.
    /// </summary>
    public ImmutableArray<int> AtRest { get; init; } = [];
}

/// <summary>
/// Call of an IEC FUNCTION_BLOCK instance: assign named inputs, then run its body.
/// When <see cref="InstanceAddress"/> is supplied, <see cref="Instance"/> describes the layout only.
/// </summary>
public sealed record IrIecFbCall(IrPlace Instance, string Pou, ImmutableArray<(string Input, IrExpr Value)> Inputs,
    IrExpr? InstanceAddress = null) : IrExpr(IrTypes.Void);

/// <summary>Label number (<c>__indx</c>) of the interface entry of a method – value of an interface-reference slot.</summary>
public sealed record IrMethodLabel(string Function) : IrExpr(IrTypes.UInt);

/// <summary>
/// Call through an interface reference stored at <see cref="Reference"/>: this + label number of slot <see cref="Slot"/>
/// → <c>CAI</c> (X4). Arguments go to the parameter block of the interface method <see cref="Method"/>.
/// </summary>
public sealed record IrInterfaceCall(IrPlace Reference, string Interface, string Method, int Slot, ImmutableArray<IrExpr> Arguments, IrType Type) : IrExpr(Type)
{
    /// <inheritdoc cref="IrCall.AtRest"/>
    public ImmutableArray<int> AtRest { get; init; } = [];
    /// <summary>Computed inputs reserve zero for a data address, so the stored label is biased by one.</summary>
    public bool BiasedLabel { get; init; }
}

/// <summary>Runs <c>&lt;POU&gt;__InstanceInit__</c> of an IEC FB instance whose declaration has initial values.</summary>
public sealed record IrIecInstanceInit(IrPlace Instance, string Pou) : IrExpr(IrTypes.Void);

/// <summary>Call of an IEC FUNCTION with its inputs in declaration order.</summary>
public sealed record IrIecFnCall(string Pou, ImmutableArray<(string Input, IrExpr Value)> Arguments, IrType Type) : IrExpr(Type)
{
    /// <summary>Declared type of every input (a pointer for VAR_IN_OUT); empty when not known.</summary>
    public ImmutableArray<IrType> InputTypes { get; init; } = [];
}

// --- Statements ---------------------------------------------------------------------------

public abstract record IrStmt;

public sealed record IrAssign(IrPlace Target, IrExpr Value) : IrStmt;

/// <summary>Appends a constant at the existing terminator. The caller has checked that the string has room.</summary>
public sealed record IrAppendStringLiteral(IrPlace Target, IrLocalPlace PrefixLength, IrConst Suffix) : IrStmt;

/// <summary>Appends a string from disjoint storage after the caller has checked that the target has room.</summary>
public sealed record IrAppendStringVariable(IrPlace Target, IrLocalPlace PrefixLength, IrPlace Source) : IrStmt;

/// <summary>Appends a string value (a concatenation or a conversion) which does not read the target, at its terminator.</summary>
public sealed record IrAppendStringValue(IrPlace Target, IrLocalPlace PrefixLength, IrExpr Value) : IrStmt;

/// <summary>Expression evaluated for its effect (a call).</summary>
public sealed record IrEval(IrExpr Expression) : IrStmt;

public sealed record IrLabel(int Id) : IrStmt;

public sealed record IrJump(int Target) : IrStmt;

public sealed record IrJumpIfFalse(IrExpr Condition, int Target) : IrStmt;

public sealed record IrReturn(IrExpr? Value) : IrStmt;

/// <summary>
/// Sets a local array to its start value: the constant <see cref="Values"/> (element order) or – empty – zero
/// (D-017, D-036). Executed where the declaration stands, so again in every loop iteration.
/// </summary>
public sealed record IrInitArray(IrLocalPlace Target, ImmutableArray<IrConst> Values) : IrStmt;

/// <summary>Position in the Takt source for comments and debugger line information.</summary>
public sealed record IrSourceLine(string File, int Line, string Text) : IrStmt;
