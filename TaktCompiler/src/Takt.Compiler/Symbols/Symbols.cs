using System.Collections.Immutable;
using System.Globalization;
using Takt.Compiler.Iec;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;

namespace Takt.Compiler.Symbols;

// ---------------------------------------------------------------------------
// Semantic symbols. Takt names compare ordinally (case-sensitive); IEC names with
// IecNameComparer. Symbols are created by the DeclarationBinder and completed in
// later passes (types of members, bound bodies), therefore some properties are settable
// internally. After Compilation.Create returns, the model is read-only.
// ---------------------------------------------------------------------------

public abstract class Symbol
{
    protected Symbol(string name, SourceSpan location)
    {
        Name = name;
        Location = location;
    }

    public string Name { get; }

    /// <summary>Span of the declaring identifier; <see cref="SourceSpan.None"/> for built-in/IEC symbols.</summary>
    public SourceSpan Location { get; }

    /// <summary>Short kind for diagnostics ("type", "field", "method", …).</summary>
    public abstract string KindName { get; }

    public override string ToString() => Name;
}

public sealed class ConstantSymbol(ConstantDefinition definition, LookupContext context, ComponentTypeSymbol? owner)
    : Symbol(definition.Name.Text, definition.Name.Span)
{
    public ConstantDefinition Definition { get; } = definition;
    public LookupContext Context { get; } = context;
    public ComponentTypeSymbol? Owner { get; } = owner;
    public TypeSymbol Type { get; internal set; } = ErrorTypeSymbol.Instance;
    public object? Value { get; internal set; }
    public override string KindName => "constant";
}

public sealed class TypeAliasSymbol(TypeAliasDeclaration declaration, LookupContext context)
    : Symbol(declaration.Name.Text, declaration.Name.Span)
{
    public TypeAliasDeclaration Declaration { get; } = declaration;
    public LookupContext Context { get; } = context;
    public TypeSymbol? Target { get; internal set; }

    // L38: an alias of a static path
    internal bool? IsValue { get; set; }
    internal bool? IsValidPath { get; set; }
    internal ComponentTypeSymbol? Owner { get; init; }
    /// <summary>The scopes visible at the declaration of a local alias.</summary>
    internal List<Dictionary<string, Symbol>>? Scopes { get; init; }
    public override string KindName => IsValue == true ? "alias" : "type alias";
}

// --- Namespaces ---------------------------------------------------------------

public sealed class NamespaceSymbol : Symbol
{
    private readonly Dictionary<string, Symbol> _members = new(StringComparer.Ordinal);

    public NamespaceSymbol(string name, NamespaceSymbol? parent) : base(name, SourceSpan.None)
    {
        Parent = parent;
    }

    public NamespaceSymbol? Parent { get; }

    /// <summary>First source declaration of this namespace, when declared in source.</summary>
    public SourceSpan EditorDeclarationLocation { get; internal set; } = SourceSpan.None;

    public bool IsGlobal => Parent is null;

    public string FullName => Parent is null || Parent.IsGlobal ? Name : $"{Parent.FullName}.{Name}";

    public override string KindName => "namespace";

    public IEnumerable<Symbol> Members => _members.Values.OrderBy(m => m.Name, StringComparer.Ordinal);

    public Symbol? Lookup(string name) => _members.GetValueOrDefault(name);

    internal bool TryAdd(Symbol symbol) => _members.TryAdd(symbol.Name, symbol);

    internal NamespaceSymbol GetOrAddNamespace(string name)
    {
        if (_members.TryGetValue(name, out var existing) && existing is NamespaceSymbol ns)
        {
            return ns;
        }

        var created = new NamespaceSymbol(name, this);
        _members.TryAdd(name, created); // if a non-namespace occupies the name, the caller reports it
        return created;
    }

    public override string ToString() => IsGlobal ? "<global>" : FullName;
}

/// <summary>
/// Container of IEC symbols reachable by qualification: a library (<c>StdLib.TON</c>) or a level of
/// the I/O tree (<c>IO.Pracovna.TlacitkoHlavni</c>). Lookup is ASCII case-insensitive.
/// </summary>
public sealed class IecContainerSymbol : Symbol
{
    private readonly Dictionary<string, List<Symbol>> _members = new(IecNameComparer.Instance);

    public IecContainerSymbol(string name, IecContainerSymbol? parent, bool isIo) : base(name, SourceSpan.None)
    {
        Parent = parent;
        IsIo = isIo;
    }

    public IecContainerSymbol? Parent { get; }

    public bool IsIo { get; }

    internal IEnumerable<Symbol> Members => _members.Values.SelectMany(x => x);

    public string FullName => Parent is null ? Name : $"{Parent.FullName}.{Name}";

    public override string KindName => IsIo ? "I/O group" : "IEC library";

    /// <summary>All symbols matching <paramref name="name"/> case-insensitively (more than one = ambiguous).</summary>
    public IReadOnlyList<Symbol> Lookup(string name) =>
        _members.TryGetValue(name, out var list) ? list : (IReadOnlyList<Symbol>)[];

    internal void Add(Symbol symbol)
    {
        if (!_members.TryGetValue(symbol.Name, out var list))
        {
            _members[symbol.Name] = list = [];
        }

        list.Add(symbol);
    }

    internal IecContainerSymbol GetOrAddChild(string name)
    {
        var existing = Lookup(name).OfType<IecContainerSymbol>().FirstOrDefault();
        if (existing is not null)
        {
            return existing;
        }

        var child = new IecContainerSymbol(name, this, IsIo);
        Add(child);
        return child;
    }
}

// --- Types --------------------------------------------------------------------

public abstract class TypeSymbol : Symbol
{
    protected TypeSymbol(string name, SourceSpan location) : base(name, location) { }

    public virtual bool IsError => false;

    /// <summary>Structural type identity (arrays compare by element and length).</summary>
    public virtual bool IsSameType(TypeSymbol other) => ReferenceEquals(this, other);

    public virtual string DisplayName => Name;

    /// <summary>
    /// Value of a built-in scalar, enum (D-046), or nominal scalar: usable as a parameter, return value, <c>in</c>/<c>out</c> port,
    /// extern or published variable.
    /// </summary>
    public bool IsScalar => this is BuiltinTypeSymbol { Kind: not BuiltinKind.Void and not BuiltinKind.String }
        or EnumTypeSymbol or NominalScalarTypeSymbol;

    /// <summary>A value of a scalar type or a string (D-050): parameters, ports, struct fields and externs allow both.</summary>
    public bool IsValue => IsScalar || this is StringTypeSymbol;

    /// <summary>Built-in type that represents the value without its nominal identity.</summary>
    public BuiltinTypeSymbol? Representation => this switch
    {
        BuiltinTypeSymbol b => b,
        EnumTypeSymbol e => e.Underlying,
        NominalScalarTypeSymbol nominal => nominal.Underlying,
        _ => null,
    };

    public override string ToString() => DisplayName;
}

internal sealed class NominalScalarTypeSymbol(NominalTypeDeclaration declaration, NamespaceSymbol ns, LookupContext context)
    : TypeSymbol(declaration.Name.Text, declaration.Name.Span)
{
    public NominalTypeDeclaration Declaration { get; } = declaration;
    public LookupContext Context { get; } = context;
    public BuiltinTypeSymbol Underlying { get; set; } = BuiltinTypeSymbol.Int;
    public override string KindName => "typedef";
    public override string DisplayName => ns.IsGlobal ? Name : $"{ns.FullName}.{Name}";
}

/// <summary>
/// <c>enum Name [: underlying] { … }</c> (D-046). Values are integer constants of the underlying type (default
/// <c>int</c>); the enum is a distinct type: only comparison works on it, conversions to and from integers are explicit.
/// </summary>
public sealed class EnumTypeSymbol : TypeSymbol
{
    private readonly Dictionary<string, long> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _ordinals = new(StringComparer.Ordinal);

    public EnumTypeSymbol(EnumDeclaration declaration, NamespaceSymbol ns, LookupContext context)
        : base(declaration.Name.Text, declaration.Name.Span)
    {
        Declaration = declaration;
        Namespace = ns;
        Context = context;
    }

    public EnumDeclaration Declaration { get; }

    public NamespaceSymbol Namespace { get; }

    public LookupContext Context { get; }

    public string FullName => Namespace.IsGlobal ? Name : $"{Namespace.FullName}.{Name}";

    public override string KindName => "enum";

    public override string DisplayName => FullName;

    /// <summary>Integer type that stores the value; set in pass 2.</summary>
    public BuiltinTypeSymbol Underlying { get; internal set; } = BuiltinTypeSymbol.Int;
    internal bool IsFlags { get; set; }

    /// <summary>Members in declaration order.</summary>
    public List<(string Name, long Value)> Members { get; } = [];

    public long? LookupValue(string name) => _values.TryGetValue(name, out var v) ? v : null;

    internal bool TryDeclareMember(string name, int ordinal) => _ordinals.TryAdd(name, ordinal);
    internal bool TryGetMemberOrdinal(string name, out int ordinal) => _ordinals.TryGetValue(name, out ordinal);

    internal bool TryAddMember(string name, long value)
    {
        if (!_values.TryAdd(name, value)) return false;
        Members.Add((name, value));
        return true;
    }
}

public enum BuiltinKind
{
    Void,
    Bool,
    Byte,
    SByte,
    Short,
    UShort,
    Int,
    UInt,
    Float,
    Double,
    Time,
    String,
    Date,
    TimeOfDay,
    DateAndTime,
    Word,
    DWord,
}

/// <summary>Built-in scalar type (spec § 3). <c>string</c> exists only to report it as unsupported.</summary>
public sealed class BuiltinTypeSymbol : TypeSymbol
{
    private BuiltinTypeSymbol(string name, BuiltinKind kind, string iecName, int size) : base(name, SourceSpan.None)
    {
        Kind = kind;
        IecName = iecName;
        Size = size;
    }

    public BuiltinKind Kind { get; }

    /// <summary>IEC type the Takt type maps to (spec § 3; byte = USINT, design decision D-016).</summary>
    public string IecName { get; }

    /// <summary>Size in bytes in a structure (bool = 1 byte inside #defpou/#struct, research memory-model.md).</summary>
    public int Size { get; }

    public override string KindName => "type";

    public bool IsInteger => Kind is BuiltinKind.Byte or BuiltinKind.SByte or BuiltinKind.Short or BuiltinKind.UShort or BuiltinKind.Int or BuiltinKind.UInt;

    public bool IsSigned => Kind is BuiltinKind.SByte or BuiltinKind.Short or BuiltinKind.Int;

    public bool IsNumeric => IsInteger || IsReal;

    /// <summary>float (REAL) or double (LREAL, D-053).</summary>
    public bool IsReal => Kind is BuiltinKind.Float or BuiltinKind.Double;

    /// <summary>WORD or DWORD: unsigned bit strings without arithmetic (D-048).</summary>
    public bool IsBitString => Kind is BuiltinKind.Word or BuiltinKind.DWord;

    internal bool SupportsBitSelection => Kind == BuiltinKind.Byte || IsBitString;

    /// <summary>Integer or bit string: a whole number with <see cref="IntegerRange"/>; bitwise operators work on it.</summary>
    public bool IsIntegral => IsInteger || IsBitString;

    /// <summary>Unsigned integer or bit string: the left operand of a shift (D-048).</summary>
    public bool IsUnsignedIntegral => IsIntegral && !IsSigned;

    /// <summary>DATE or DATE_AND_TIME: 64-bit LREAL seconds since 1970-01-01 (D-047, experiment X13).</summary>
    public bool IsCalendar => Kind is BuiltinKind.Date or BuiltinKind.DateAndTime;

    public (long Min, long Max) IntegerRange => Kind switch
    {
        BuiltinKind.Byte => (0, byte.MaxValue),
        BuiltinKind.SByte => (sbyte.MinValue, sbyte.MaxValue),
        BuiltinKind.Short => (short.MinValue, short.MaxValue),
        BuiltinKind.UShort => (0, ushort.MaxValue),
        BuiltinKind.Int or BuiltinKind.Time => (int.MinValue, int.MaxValue),
        BuiltinKind.UInt => (0, uint.MaxValue),
        BuiltinKind.Word => (0, ushort.MaxValue),
        BuiltinKind.DWord => (0, uint.MaxValue),
        _ => throw new InvalidOperationException($"{Name} is not an integer type"),
    };

    public static BuiltinTypeSymbol Void { get; } = new("void", BuiltinKind.Void, "", 0);
    public static BuiltinTypeSymbol Bool { get; } = new("bool", BuiltinKind.Bool, "BOOL", 1);
    public static BuiltinTypeSymbol Byte { get; } = new("byte", BuiltinKind.Byte, "USINT", 1);
    public static BuiltinTypeSymbol SByte { get; } = new("sbyte", BuiltinKind.SByte, "SINT", 1);
    public static BuiltinTypeSymbol Short { get; } = new("short", BuiltinKind.Short, "INT", 2);
    public static BuiltinTypeSymbol UShort { get; } = new("ushort", BuiltinKind.UShort, "UINT", 2);
    public static BuiltinTypeSymbol Int { get; } = new("int", BuiltinKind.Int, "DINT", 4);
    public static BuiltinTypeSymbol UInt { get; } = new("uint", BuiltinKind.UInt, "UDINT", 4);
    public static BuiltinTypeSymbol Float { get; } = new("float", BuiltinKind.Float, "REAL", 4);
    public static BuiltinTypeSymbol Double { get; } = new("double", BuiltinKind.Double, "LREAL", 8);
    public static BuiltinTypeSymbol Time { get; } = new("time", BuiltinKind.Time, "TIME", 4);
    public static BuiltinTypeSymbol String { get; } = new("string", BuiltinKind.String, "STRING", 0);
    public static BuiltinTypeSymbol Date { get; } = new("date", BuiltinKind.Date, "DATE", 8);
    public static BuiltinTypeSymbol TimeOfDay { get; } = new("tod", BuiltinKind.TimeOfDay, "TIME_OF_DAY", 4);
    public static BuiltinTypeSymbol DateAndTime { get; } = new("dt", BuiltinKind.DateAndTime, "DATE_AND_TIME", 8);
    public static BuiltinTypeSymbol Word { get; } = new("word", BuiltinKind.Word, "WORD", 2);
    public static BuiltinTypeSymbol DWord { get; } = new("dword", BuiltinKind.DWord, "DWORD", 4);

    /// <summary>Type names usable in declarations (void only as a return type).</summary>
    public static IReadOnlyDictionary<string, BuiltinTypeSymbol> ByName { get; } =
        new[] { Bool, Byte, SByte, Short, UShort, Int, UInt, Float, Double, Time, String, Date, TimeOfDay, DateAndTime, Word, DWord }
            .ToDictionary(t => t.Name, StringComparer.Ordinal);

    /// <summary>IEC elementary type → Takt type; null for IEC types Takt 0.2 cannot represent.</summary>
    public static BuiltinTypeSymbol? FromIec(string iecType) => IecNameComparer.Fold(iecType.Trim()) switch
    {
        "BOOL" => Bool,
        "USINT" or "BYTE" => Byte,
        "SINT" => SByte,
        "INT" => Short,
        "UINT" => UShort,
        "DINT" => Int,
        "UDINT" => UInt,
        "REAL" => Float,
        "LREAL" => Double,
        "TIME" => Time,
        "WORD" => Word,
        "DWORD" => DWord,
        "DATE" => Date,
        "TIME_OF_DAY" or "TOD" => TimeOfDay,
        "DATE_AND_TIME" or "DT" => DateAndTime,
        _ => null,
    };
}

public sealed class ErrorTypeSymbol : TypeSymbol
{
    public static ErrorTypeSymbol Instance { get; } = new();

    private ErrorTypeSymbol() : base("<error>", SourceSpan.None) { }

    public override bool IsError => true;

    public override string KindName => "type";

    // Error type is compatible with everything so that one error is reported once.
    public override bool IsSameType(TypeSymbol other) => true;
}

/// <summary>Fixed-size or length-inferred array. For ports and ref locals the elements are references (D-020).</summary>
public sealed class ArrayTypeSymbol : TypeSymbol
{
    public ArrayTypeSymbol(TypeSymbol element, int? length)
        : base(element.Name + "[" + length?.ToString(CultureInfo.InvariantCulture) + "]", SourceSpan.None)
    {
        Element = element;
        Length = length;
        Dimensions = length is { } n ? [new ArrayDimension(0, n)] : [];
    }

    /// <summary>
    /// D-054: array with bounds (<c>int[1..5]</c>) or several dimensions (<c>int[3, 4]</c>). It is stored like the ST
    /// compiler stores it (X15): one block of all elements, row by row, element 0 at the lower bounds.
    /// </summary>
    public ArrayTypeSymbol(TypeSymbol element, ImmutableArray<ArrayDimension> dimensions)
        : base(element.Name + "[" + string.Join(", ", dimensions) + "]", SourceSpan.None)
    {
        Element = element;
        Dimensions = dimensions;
        Length = dimensions.Aggregate(1, (n, d) => n * d.Length);
    }

    public TypeSymbol Element { get; }

    /// <summary>Null = length inferred from an initializer (allowed only for reference arrays, D-005). Else all elements.</summary>
    public int? Length { get; }

    /// <summary>Dimensions; empty for an array of inferred length.</summary>
    public ImmutableArray<ArrayDimension> Dimensions { get; }

    public int Rank => Math.Max(1, Dimensions.Length);

    /// <summary>Lower bound of a one-dimensional array (0 for <c>int[n]</c>).</summary>
    public int Lower => Dimensions.IsDefaultOrEmpty ? 0 : Dimensions[0].Lower;

    /// <summary>A plain <c>T[n]</c> / <c>T[]</c>: one dimension starting at 0.</summary>
    public bool IsPlain => Rank == 1 && Lower == 0;

    public override string KindName => "array type";

    public override bool IsError => Element.IsError;

    public override bool IsSameType(TypeSymbol other) =>
        other.IsError || (other is ArrayTypeSymbol a && a.Length == Length && Element.IsSameType(a.Element)
                          && (Length is null || a.Dimensions.SequenceEqual(Dimensions)));
}

internal enum RuntimeKind { None, Json, Calendar, Tangent }

/// <summary>Context for resolving names written inside a declaration (namespace + visible usings).</summary>
public sealed record LookupContext(NamespaceSymbol Namespace, IReadOnlyList<UsingDirective> Usings, string FilePath)
{
    internal ImmutableArray<PreprocessorSymbolChange> SymbolChanges { get; init; } = [];
    internal RuntimeKind Runtime { get; init; }
}

/// <summary>A Takt <c>type</c> or <c>program</c>.</summary>
public sealed class ComponentTypeSymbol : TypeSymbol
{
    private readonly List<Symbol> _members = [];
    private readonly Dictionary<string, Symbol> _byName = new(StringComparer.Ordinal);
    private readonly List<TypeSymbol> _stateTypes = [];

    public ComponentTypeSymbol(Declaration declaration, NamespaceSymbol ns, LookupContext context)
        : base(declaration.Name.Text, declaration.Name.Span)
    {
        Declaration = declaration;
        Namespace = ns;
        Context = context;
    }

    public Declaration Declaration { get; }

    public bool IsProgram => Declaration is ProgramDeclaration;

    /// <summary>A Mosaic identifier for paths in the PUBLIC mirror, contract and device catalogs. The internal AST name stays private.</summary>
    public string PublicRootName => IsProgram && Name == "<program>" ? "TaktProgram" : Name;

    public NamespaceSymbol Namespace { get; }

    public LookupContext Context { get; }

    public string FullName => Namespace.IsGlobal ? Name : $"{Namespace.FullName}.{Name}";

    public override string KindName => IsProgram ? "program" : "type";

    public override string DisplayName => FullName;

    public List<InterfaceSymbol> Interfaces { get; } = [];

    /// <summary>Members in declaration order.</summary>
    public IReadOnlyList<Symbol> Members => _members;

    public IEnumerable<FieldSymbol> Fields => _members.OfType<FieldSymbol>();

    public IEnumerable<PortSymbol> Ports => _members.OfType<PortSymbol>();

    public IEnumerable<MethodSymbol> Methods => _members.OfType<MethodSymbol>()
        .Concat(_members.OfType<PropertySymbol>().SelectMany(p => p.Accessors)).Concat(InputGetters);
    internal List<MethodSymbol> InputGetters { get; } = [];

    internal MethodSymbol? Startup { get; set; }
    internal MethodSymbol? CycleStart { get; set; }
    internal MethodSymbol? CycleEnd { get; set; }

    internal IReadOnlyList<TypeSymbol> StateTypes => _stateTypes;

    internal int AllocateState(TypeSymbol type)
    {
        int slot = _stateTypes.Count;
        _stateTypes.Add(type);
        return slot;
    }

    /// <summary>O16: the state slots of the uses of <c>hold</c> and <c>duration</c> (<c>duration</c> has no tail).</summary>
    internal List<TimerSlots> Timers { get; } = [];

    internal sealed record TimerSlots(bool IsHold, int ActiveSlot, int TailSlot, int TimestampSlot, int ElapsedSlot);

    /// <summary>State bits which are <c>true</c> at the start and after a reset, not <c>false</c> (D-066).</summary>
    internal ISet<int> StateStartsTrue { get; } = new HashSet<int>();

    public Symbol? LookupMember(string name) => _byName.GetValueOrDefault(name);

    /// <summary>A13/A14: set for the generated adapter which presents an array as one component of an interface.</summary>
    internal Binding.GroupAdapterInfo? Group { get; set; }

    /// <summary>L38: member aliases; they are names inside the component only, not members.</summary>
    internal Dictionary<string, TypeAliasSymbol> Aliases { get; } = new(StringComparer.Ordinal);

    /// <summary>L37: makes a member constant visible to array bounds before the members are declared.</summary>
    internal void PredeclareConstant(ConstantSymbol constant) => _byName.TryAdd(constant.Name, constant);

    internal bool TryAddMember(Symbol member)
    {
        if (!_byName.TryAdd(member.Name, member)
            && (!ReferenceEquals(_byName[member.Name], member) || _members.Contains(member)))
        {
            return false;
        }

        _members.Add(member);
        return true;
    }

    public IReadOnlyList<AttributeNode> Attributes => Declaration.Attributes;
}

public sealed class InterfaceSymbol : TypeSymbol
{
    private readonly Dictionary<string, MethodSymbol> _byName = new(StringComparer.Ordinal);

    public InterfaceSymbol(InterfaceDeclaration declaration, NamespaceSymbol ns, LookupContext context)
        : base(declaration.Name.Text, declaration.Name.Span)
    {
        Declaration = declaration;
        Namespace = ns;
        Context = context;
    }

    public InterfaceDeclaration Declaration { get; }

    public NamespaceSymbol Namespace { get; }

    public LookupContext Context { get; }

    public string FullName => Namespace.IsGlobal ? Name : $"{Namespace.FullName}.{Name}";

    public override string KindName => "interface";

    public override string DisplayName => FullName;

    /// <summary>Methods in declaration order = slot order of the interface table (D-006).</summary>
    public List<MethodSymbol> Methods { get; } = [];

    public MethodSymbol? LookupMethod(string name) => _byName.GetValueOrDefault(name);

    private readonly List<EventSymbol> _events = [];

    /// <summary>E06: events of the contract in declaration order; they take no part in the run-time reference.</summary>
    internal IReadOnlyList<EventSymbol> Events => _events;

    internal EventSymbol? LookupEvent(string name) => _events.Find(e => e.Name == name);

    internal bool TryAddEvent(EventSymbol evt)
    {
        if (_byName.ContainsKey(evt.Name) || LookupEvent(evt.Name) is not null) return false;
        _events.Add(evt);
        return true;
    }

    internal bool TryAddMethod(MethodSymbol method)
    {
        if (!_byName.TryAdd(method.Name, method)) return false;
        Methods.Add(method);
        return true;
    }
}

/// <summary>An imported IEC FUNCTION_BLOCK used as a component type (e.g. <c>TON timer;</c>).</summary>
/// <summary>
/// Bounded string <c>string[N]</c> (D-050): at most <see cref="Capacity"/> characters (1..255), stored like IEC
/// <c>STRING[N]</c> in Mosaic: N + 1 bytes, terminated by a zero byte (experiment X14). Assignment copies and
/// truncates to the capacity of the target, so strings of different capacities are compatible as values; references
/// (<c>ref</c>/<c>out</c>, ports) need the same capacity.
/// </summary>
public sealed class StringTypeSymbol : TypeSymbol
{
    public const int DefaultCapacity = 80;
    public const int MaxCapacity = 255;

    private static readonly System.Text.RegularExpressions.Regex IecPattern = new(@"^\s*STRING\s*(?:\[\s*(\d+)\s*\])?\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public StringTypeSymbol(int capacity, bool tracked = false) : base($"string[{capacity}{(tracked ? " tracked" : "")}]", SourceSpan.None)
    {
        Capacity = capacity;
        IsTracked = tracked;
    }

    public int Capacity { get; }
    public bool IsTracked { get; }

    public override string KindName => "type";

    public override bool IsSameType(TypeSymbol other) => other is StringTypeSymbol s && s.Capacity == Capacity && s.IsTracked == IsTracked;

    /// <summary>Type of a string-valued expression (concatenation, function result): the largest string.</summary>
    public static StringTypeSymbol Expression { get; } = new(MaxCapacity);

    /// <summary>IEC <c>STRING</c> (= STRING[80]) or <c>STRING[n]</c> / <c>string [n]</c>; null for other types.</summary>
    public static StringTypeSymbol? FromIec(string iecType)
    {
        var m = IecPattern.Match(iecType);
        if (!m.Success) return null;
        var n = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : DefaultCapacity;
        return n is >= 1 and <= MaxCapacity ? new StringTypeSymbol(n) : null;
    }
}

/// <summary>
/// Data structure with value semantics (D-049): a Takt <c>struct</c> or an IEC STRUCT (<see cref="Iec"/>) of a library or of
/// the project's ST sources. Fields are scalars, structures and fixed arrays of them; assignment copies the whole value.
/// Takt names compare ordinally, IEC field names case-insensitively.
/// </summary>
public sealed class StructTypeSymbol : TypeSymbol
{
    private readonly Dictionary<string, StructFieldSymbol> _byName;

    public StructTypeSymbol(StructDeclaration declaration, NamespaceSymbol ns, LookupContext context)
        : base(declaration.Name.Text, declaration.Name.Span)
    {
        Declaration = declaration;
        Namespace = ns;
        Context = context;
        _byName = new(StringComparer.Ordinal);
    }

    public StructTypeSymbol(IecStruct iec) : base(iec.Name, SourceSpan.None)
    {
        Iec = iec;
        _byName = new(IecNameComparer.Instance);
    }

    public StructDeclaration? Declaration { get; }

    public NamespaceSymbol? Namespace { get; }

    public LookupContext? Context { get; }

    /// <summary>The IEC STRUCT this symbol stands for, or null for a Takt <c>struct</c>.</summary>
    public IecStruct? Iec { get; }

    public bool IsIec => Iec is not null;

    public string FullName => Namespace is null || Namespace.IsGlobal ? Name : $"{Namespace.FullName}.{Name}";

    public override string KindName => IsIec ? "IEC struct" : "struct";

    public override string DisplayName => FullName;

    /// <summary>Fields in declaration order.</summary>
    public List<StructFieldSymbol> Fields { get; } = [];

    public StructFieldSymbol? LookupField(string name) => _byName.GetValueOrDefault(name);

    internal bool TryAddField(StructFieldSymbol field)
    {
        if (!_byName.TryAdd(field.Name, field)) return false;
        Fields.Add(field);
        return true;
    }
}

public sealed class IecFbTypeSymbol : TypeSymbol
{
    private readonly Dictionary<string, IecFbMemberSymbol> _members = new(IecNameComparer.Instance);

    public IecFbTypeSymbol(IecPou pou) : base(pou.Name, SourceSpan.None)
    {
        Pou = pou;
    }

    public IecPou Pou { get; }

    public override string KindName => "IEC function block";

    /// <summary>Inputs/outputs in declaration order (only those with a representable type).</summary>
    public List<IecFbMemberSymbol> Parameters { get; } = [];

    public IecFbMemberSymbol? LookupMember(string name) => _members.GetValueOrDefault(name);

    internal void AddMember(IecFbMemberSymbol member)
    {
        _members.TryAdd(member.Name, member);
        Parameters.Add(member);
    }
}

// --- Variables ----------------------------------------------------------------

public enum RefKind
{
    None,
    In,
    Out,
    Ref,
}

public abstract class VariableSymbol : Symbol
{
    protected VariableSymbol(string name, SourceSpan location) : base(name, location) { }

    /// <summary>Declared type. For reference arrays this is the array type; elements are references.</summary>
    public TypeSymbol Type { get; internal set; } = ErrorTypeSymbol.Instance;

    /// <summary>Reference kind: a binding (port, ref local, ref/out parameter) or a plain variable.</summary>
    public abstract RefKind RefKind { get; }

    /// <summary>Can the variable (or the target of the reference) be written?</summary>
    public abstract bool IsWritable { get; }
}

/// <summary>Data member or component instance of a <c>type</c>/<c>program</c>.</summary>
public sealed class FieldSymbol : VariableSymbol
{
    public FieldSymbol(FieldDeclaration declaration, ComponentTypeSymbol owner)
        : base(declaration.Name.Text, declaration.Name.Span)
    {
        Declaration = declaration;
        Owner = owner;
    }

    public FieldDeclaration Declaration { get; }

    public ComponentTypeSymbol Owner { get; }

    public override string KindName => "field";

    public override RefKind RefKind => RefKind.None;

    public override bool IsWritable => !Declaration.IsReadOnly;

    public IReadOnlyList<AttributeNode> Attributes => Declaration.Attributes;

    /// <summary>Bound initializer (constant value, or object/array initializer of an instance).</summary>
    public Binding.BoundInitializer? Initializer { get; internal set; }
}

/// <summary><c>in/out/ref</c> member – a reference bound where the instance is declared.</summary>
public sealed class PortSymbol : VariableSymbol
{
    internal HashSet<MethodSymbol> PossibleInputGetters { get; } = [];
    internal bool CanBeComputed => PossibleInputGetters.Count != 0;
    public PortSymbol(PortDeclaration declaration, ComponentTypeSymbol owner)
        : base(declaration.Name.Text, declaration.Name.Span)
    {
        Declaration = declaration;
        Owner = owner;
    }

    public PortDeclaration Declaration { get; }

    public ComponentTypeSymbol Owner { get; }

    public override string KindName => Declaration.Kind.ToString().ToLowerInvariant() + " port";

    public override RefKind RefKind => Declaration.Kind switch
    {
        PortKind.In => RefKind.In,
        PortKind.Out => RefKind.Out,
        _ => RefKind.Ref,
    };

    /// <summary><c>in</c> is read-only (spec § 4); <c>out</c> and <c>ref</c> read-write.</summary>
    public override bool IsWritable => Declaration.Kind != PortKind.In;

    /// <summary>A15: the binding a reference member of the root program declares itself.</summary>
    public Binding.BoundInitializer? Initializer { get; internal set; }
}

public sealed class ParameterSymbol : VariableSymbol
{
    public ParameterSymbol(Parameter declaration, int ordinal) : base(declaration.Name.Text, declaration.Name.Span)
    {
        Declaration = declaration;
        Ordinal = ordinal;
    }

    public Parameter Declaration { get; }

    public int Ordinal { get; }

    public ParameterMode Mode => Declaration.Mode;
    internal object? DefaultValue { get; set; }

    public override string KindName => "parameter";

    public override RefKind RefKind => Mode switch
    {
        ParameterMode.Out => RefKind.Out,
        ParameterMode.Ref => RefKind.Ref,
        ParameterMode.In => RefKind.In,
        _ => RefKind.None,
    };

    public override bool IsWritable => Mode != ParameterMode.In;
}

/// <summary>R21: <c>name.Active</c> and <c>name.Completed</c> of a signal, stored when the signal is stepped.</summary>
public sealed record SignalSnapshot(LocalSymbol Active, LocalSymbol Completed);

public sealed class LocalSymbol : VariableSymbol
{
    public LocalSymbol(string name, SourceSpan location, bool isRef, bool isReadOnly) : base(name, location)
    {
        IsRef = isRef;
        IsReadOnly = isReadOnly;
    }

    public bool IsRef { get; }

    /// <summary>foreach iteration variable.</summary>
    public bool IsReadOnly { get; }

    /// <summary>R21: set for <c>signal name = ...;</c>; the read-only snapshots behind its members.</summary>
    public SignalSnapshot? Signal { get; init; }

    public override string KindName => Signal is not null ? "signal" : IsReadOnly ? "foreach variable" : "local variable";

    public override RefKind RefKind => IsRef ? RefKind.Ref : RefKind.None;

    /// <summary>A foreach ref follows the source element's write permissions without changing reference storage.</summary>
    internal bool IsReadOnlyReference { get; init; }

    public override bool IsWritable => !IsReadOnlyReference && (!IsReadOnly || IsRef);
}

/// <summary><c>global [retain] T x;</c> or <c>extern T x;</c></summary>
public sealed class GlobalSymbol : VariableSymbol
{
    public GlobalSymbol(Declaration declaration, NamespaceSymbol ns, LookupContext context)
        : base(declaration.Name.Text, declaration.Name.Span)
    {
        Declaration = declaration;
        Namespace = ns;
        Context = context;
    }

    public Declaration Declaration { get; }

    public NamespaceSymbol Namespace { get; }

    public LookupContext Context { get; }

    /// <summary>Enum bound in the declaration scope for PUBLIC array element names.</summary>
    internal EnumTypeSymbol? PublicNames { get; set; }

    public bool IsExtern => Declaration is ExternDeclaration;

    public bool IsRetain => Declaration is GlobalDeclaration { IsRetain: true };

    /// <summary>For <c>extern</c>: the IEC variable it was matched to.</summary>
    public IecVariableSymbol? ExternTarget { get; internal set; }

    public string FullName => Namespace.IsGlobal ? Name : $"{Namespace.FullName}.{Name}";

    public override string KindName => IsExtern ? "extern variable" : "global variable";

    public override RefKind RefKind => RefKind.None;

    public override bool IsWritable => ExternTarget?.IsWritable ?? true;

    public IReadOnlyList<AttributeNode> Attributes => Declaration.Attributes;

    public Binding.BoundInitializer? Initializer { get; internal set; }
}

/// <summary>IEC global variable or I/O symbol.</summary>
public sealed class IecVariableSymbol : VariableSymbol
{
    public IecVariableSymbol(IecVariable variable, string name, bool isIo) : base(name, SourceSpan.None)
    {
        Variable = variable;
        IsIo = isIo;
    }

    public IecVariable Variable { get; }

    public bool IsIo { get; }

    public override string KindName => IsIo ? "I/O symbol" : "IEC global variable";

    public override RefKind RefKind => RefKind.None;

    public override bool IsWritable => Variable.Access == IecAccess.ReadWrite;
}

/// <summary>Field of a <see cref="StructTypeSymbol"/> (D-049).</summary>
public sealed class StructFieldSymbol : VariableSymbol
{
    public StructFieldSymbol(string name, SourceSpan location, StructTypeSymbol owner, FieldDeclaration? declaration)
        : base(name, location)
    {
        Owner = owner;
        Declaration = declaration;
    }

    public StructTypeSymbol Owner { get; }

    /// <summary>Declaration of a Takt struct field; null for IEC STRUCT members.</summary>
    public FieldDeclaration? Declaration { get; }

    /// <summary>Default value of the field (constant), bound in pass 4; null = zero.</summary>
    public Binding.BoundInitializer? Initializer { get; internal set; }

    public override string KindName => "struct field";

    public override RefKind RefKind => RefKind.None;

    public override bool IsWritable => true;
}

/// <summary>Input or output of an IEC FUNCTION_BLOCK.</summary>
public sealed class IecFbMemberSymbol : VariableSymbol
{
    public IecFbMemberSymbol(IecParameter parameter) : base(parameter.Name, SourceSpan.None)
    {
        Parameter = parameter;
    }

    public IecParameter Parameter { get; }

    public override string KindName => Parameter.Direction switch
    {
        IecParameterDirection.Input => "IEC input",
        IecParameterDirection.Output => "IEC output",
        _ => "IEC in-out parameter",
    };

    public override RefKind RefKind => RefKind.None;

    /// <summary>Inputs may be assigned (like in ST); outputs are read-only for the caller.</summary>
    public override bool IsWritable => Parameter.Direction == IecParameterDirection.Input;
}

// --- Callables ----------------------------------------------------------------

internal sealed class PropertySymbol(PropertyDeclaration declaration) : Symbol(declaration.Name.Text, declaration.Name.Span)
{
    public override string KindName => "property";
    public PropertyDeclaration Declaration { get; } = declaration;
    public TypeSymbol Type { get; set; } = ErrorTypeSymbol.Instance;
    public MethodSymbol? Getter { get; set; }
    public MethodSymbol? Setter { get; set; }

    public IEnumerable<MethodSymbol> Accessors
    {
        get
        {
            if (Getter is { } getter) yield return getter;
            if (Setter is { } setter) yield return setter;
        }
    }
}

public abstract class CallableSymbol : Symbol
{
    protected CallableSymbol(string name, SourceSpan location) : base(name, location) { }

    public TypeSymbol ReturnType { get; internal set; } = BuiltinTypeSymbol.Void;

    public List<ParameterSymbol> Parameters { get; } = [];

    /// <summary>Bound body (null for interface methods and IEC POUs).</summary>
    public Binding.BoundBlock? Body { get; internal set; }

    public bool ReturnsVoid => ReturnType == BuiltinTypeSymbol.Void;
    internal string? ConditionalSymbol { get; set; }
}

internal sealed class EventSymbol(Identifier name, TypeReference? declaredReturnType) : CallableSymbol(name.Text, name.Span)
{
    public override string KindName => "event";
    public TypeReference? DeclaredReturnType { get; } = declaredReturnType;
    /// <summary>In declaration order; <c>Index</c> is the position in the group of a handler with an index (A17).</summary>
    public List<(Binding.BoundExpression Source, MethodSymbol Handler, int? Index)> Subscriptions { get; } = [];
}

/// <summary>Method of a <c>type</c>/<c>program</c>, or signature of an interface method.</summary>
public sealed class MethodSymbol : CallableSymbol
{
    public MethodSymbol(MethodSignature signature, TypeSymbol owner, MethodDeclaration? declaration)
        : base(signature.Name.Text, signature.Name.Span)
    {
        Signature = signature;
        Owner = owner;
        Declaration = declaration;
    }

    public MethodSignature Signature { get; }

    /// <summary><see cref="ComponentTypeSymbol"/> or <see cref="InterfaceSymbol"/>.</summary>
    public TypeSymbol Owner { get; }

    /// <summary>Null for interface methods.</summary>
    public MethodDeclaration? Declaration { get; }

    public bool IsInterfaceMethod => Owner is InterfaceSymbol;

    /// <summary>A11: how a group presented as one component combines the results of this interface method.</summary>
    internal Binding.ArrayAggregate? GroupAggregate { get; set; }

    public override string KindName => "method";

    public override string ToString() => $"{Owner.DisplayName}.{Name}";
}

/// <summary>Stand-alone function.</summary>
public sealed class FunctionSymbol : CallableSymbol
{
    public FunctionSymbol(FunctionDeclaration declaration, NamespaceSymbol ns, LookupContext context)
        : base(declaration.Name.Text, declaration.Name.Span)
    {
        Declaration = declaration;
        Namespace = ns;
        Context = context;
    }

    public FunctionDeclaration Declaration { get; }

    public NamespaceSymbol Namespace { get; }

    public LookupContext Context { get; }

    public string FullName => Namespace.IsGlobal ? Name : $"{Namespace.FullName}.{Name}";

    public override string KindName => "function";

    public override string ToString() => FullName;
}

/// <summary>Imported IEC FUNCTION.</summary>
public sealed class IecFunctionSymbol : Symbol
{
    public IecFunctionSymbol(IecPou pou) : base(pou.Name, SourceSpan.None)
    {
        Pou = pou;
    }

    public IecPou Pou { get; }

    public TypeSymbol ReturnType { get; internal set; } = ErrorTypeSymbol.Instance;

    /// <summary>Inputs and in-out parameters (D-050) in declaration order (null type = not representable in Takt).</summary>
    public List<(IecParameter Parameter, TypeSymbol? Type)> Inputs { get; } = [];

    public override string KindName => "IEC function";
}
