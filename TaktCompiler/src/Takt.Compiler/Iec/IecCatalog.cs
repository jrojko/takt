using Takt.Compiler.Symbols;

namespace Takt.Compiler.Iec;

// ---------------------------------------------------------------------------
// Model of symbols provided by the IEC/Mosaic side. Independent of file formats:
// Takt.Interop.Mosaic fills it from .mlb (__DECL) and from symbol catalogs.
// All IEC names are compared with IecNameComparer (ASCII case-insensitive).
// ---------------------------------------------------------------------------

public enum IecPouKind
{
    Function,
    FunctionBlock,
}

public enum IecParameterDirection
{
    Input,
    Output,
    InOut,
}

/// <summary>Parameter (VAR_INPUT / VAR_OUTPUT / VAR_IN_OUT) of an IEC POU.</summary>
/// <param name="Type">IEC type name as declared, e.g. <c>bool</c>, <c>TIME</c>, <c>R_TRIG</c>.</param>
/// <param name="IsEdge">Declared <c>R_EDGE</c>/<c>F_EDGE</c> (the callee computes the edge itself).</param>
public sealed record IecParameter(string Name, string Type, IecParameterDirection Direction, bool IsEdge = false);

/// <summary>An IEC FUNCTION or FUNCTION_BLOCK.</summary>
/// <param name="Library">Library name without version (e.g. <c>StdLib</c>), or null for project POUs.</param>
/// <param name="ReturnType">IEC result type of a FUNCTION; null for FUNCTION_BLOCK.</param>
/// <param name="HasInstanceInit">The declaration contains initial values (<c>:=</c>), so Mosaic generates
/// <c>&lt;POU&gt;__InstanceInit__</c> (research: pou-calling-convention.md). Nested FB types are resolved by the backend.</param>
/// <param name="InternalTypes">Types of internal VAR members (needed to decide __InstanceInit__ transitively).</param>
public sealed record IecPou(
    string Name,
    IecPouKind Kind,
    string? Library,
    string? ReturnType,
    IReadOnlyList<IecParameter> Parameters,
    bool HasInstanceInit,
    IReadOnlyList<string> InternalTypes);

public enum IecAccess
{
    ReadWrite,
    ReadOnly,
}

/// <summary>An IEC global variable (VAR_GLOBAL) or a physical I/O symbol.</summary>
/// <param name="Name">Name visible in Takt. For I/O a dotted path below <c>IO</c> (<c>Pracovna.TlacitkoHlavni</c>).</param>
/// <param name="PlcSymbol">Symbol name in the PLC program (what generated xPRO references).</param>
/// <param name="Public">Exported to .pub by the Mosaic project itself (IOConfigurator flag), D-037/D-038.</param>
public sealed record IecVariable(string Name, string Type, IecAccess Access, string PlcSymbol, bool Public = false);

/// <summary>Member of an IEC STRUCT (D-049). <paramref name="Length"/>: element count of <c>ARRAY[Lower..] OF Type</c>.</summary>
public sealed record IecStructMember(string Name, string Type, int? Length = null, int Lower = 0);

/// <summary>
/// An IEC STRUCT (<c>TYPE Name : STRUCT … END_STRUCT</c>) of a library or of the project's ST sources (D-049).
/// <paramref name="HasInitialValues"/>: a member has <c>:=</c>, so Mosaic initialises instances by <c>Name__InstanceInit__</c>.
/// </summary>
public sealed record IecStruct(string Name, IReadOnlyList<IecStructMember> Members, bool HasInitialValues, string? Library);

/// <summary>All IEC-side symbols known to a compilation.</summary>
public sealed class IecCatalog
{
    public static IecCatalog Empty { get; } = new([], [], [], []);

    public IecCatalog(
        IReadOnlyList<IecPou> pous,
        IReadOnlyList<IecVariable> globals,
        IReadOnlyList<IecVariable> io,
        IReadOnlyList<string> libraries,
        IReadOnlyList<IecStruct>? structs = null)
    {
        Pous = pous;
        Globals = globals;
        Io = io;
        Libraries = libraries;
        Structs = structs ?? [];
    }

    /// <summary>STRUCT types (D-049).</summary>
    public IReadOnlyList<IecStruct> Structs { get; }

    public IReadOnlyList<IecPou> Pous { get; }

    /// <summary>VAR_GLOBAL symbols visible without qualification.</summary>
    public IReadOnlyList<IecVariable> Globals { get; }

    /// <summary>I/O symbols, reachable only as <c>IO.&lt;path&gt;</c>.</summary>
    public IReadOnlyList<IecVariable> Io { get; }

    /// <summary>Library names (usable in <c>using</c> and as qualifiers).</summary>
    public IReadOnlyList<string> Libraries { get; }

    /// <summary>
    /// Function blocks that get <c>__InstanceInit__</c>: own initial values or a nested FB type with one (D-019, X11).
    /// </summary>
    public IReadOnlySet<string> FunctionBlocksWithInstanceInit() => StDeclarations.WithInstanceInit(
        [.. Pous.Where(p => p.Kind == IecPouKind.FunctionBlock)
            .Select(p => new StDeclarations.Pou("FUNCTION_BLOCK", p.Name, p.HasInstanceInit, p.InternalTypes.Select(t => IecArray.Parse(t)?.Element ?? t).ToList()))
            .Concat(Structs.Select(s => new StDeclarations.Pou("STRUCT", s.Name, s.HasInitialValues, s.Members.Select(m => IecArray.Parse(m.Type)?.Element ?? m.Type).ToList())))],
        _ => false);   // like IrLowering.IecHasInstanceInit: only __DECL initial values and nested library FBs count

    public static IecCatalog Merge(IEnumerable<IecCatalog> catalogs)
    {
        var list = catalogs.ToList();
        return new IecCatalog(
            list.SelectMany(c => c.Pous).ToList(),
            list.SelectMany(c => c.Globals).ToList(),
            list.SelectMany(c => c.Io).ToList(),
            list.SelectMany(c => c.Libraries).Distinct(IecNameComparer.Instance).ToList(),
            list.SelectMany(c => c.Structs).ToList());
    }
}
