using System.Collections.Immutable;
using Takt.Compiler.Symbols;
using Takt.Syntax.Text;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Builtins;

public enum BuiltinMemberId
{
    // string
    StringLength, StringCapacity, StringFreeSpace, StringIsEmpty, StringIsFull, StringTruncated,
    StringIndexOf, StringContains, StringStartsWith, StringEndsWith,
    StringLeft, StringRight, StringSubstring, StringInsert, StringRemove, StringReplace,
    // array
    ArrayLength, ArrayRank, ArrayLowerBound, ArrayUpperBound, ArrayGetLength, ArrayGetLowerBound, ArrayGetUpperBound,
    // date and time
    Date, TimeOfDay, DayOfWeek, Year, Month, Day, Hour, Minute, Second, Millisecond,
    TotalMilliseconds, TotalSeconds, TotalMinutes, TotalHours, TotalDays,
    // real values
    IsNaN, IsFinite, IsInfinity,
    // static constants of numeric and bit types
    MinValue, MaxValue, BitCount, NaN, PositiveInfinity, NegativeInfinity,
    // flags enum
    HasAny, HasAll, FlagsSet, FlagsClear, FlagsToggle,
    // the json namespace
    JsonParse, JsonTryGet, JsonDeserialize, JsonSerialize, JsonError, JsonErrorPosition,
    // a local signal
    SignalActive, SignalCompleted,
    // the Cycle namespace
    CycleNow, CycleDelta, CycleCount, CycleFirst,
}

public enum BuiltinMemberKind
{
    Property,
    Method,
    /// <summary>Compile-time constant accessed through the type name.</summary>
    Constant,
}

public sealed record BuiltinParameter(string Type, string Name);

/// <summary>
/// One built-in member of a data type. <see cref="ReceiverName"/> and the type names of the signature are display texts;
/// the placeholder <c>T</c> stands for the receiver type. <see cref="IsReceiver"/> selects the types which declare the
/// name, <see cref="Availability"/> documents a further condition checked by <see cref="IsAvailable"/>.
/// </summary>
public sealed record BuiltinMember(
    BuiltinMemberId Id,
    string Name,
    BuiltinMemberKind Kind,
    string ReceiverName,
    string ResultType,
    string Documentation,
    Func<TypeSymbol, bool> IsReceiver)
{
    public ImmutableArray<BuiltinParameter> Parameters { get; init; } = [];
    public string? Availability { get; init; }
    public Func<TypeSymbol, bool> IsAvailable { get; init; } = static _ => true;
    /// <summary>Restriction of a target platform, or null when the member behaves the same on all targets.</summary>
    public string? TargetNote { get; init; }

    public bool IsStatic => Kind == BuiltinMemberKind.Constant;

    /// <summary>Signature for a receiver of the given type, e.g. <c>int string.IndexOf(string text)</c>.</summary>
    public string Signature(string? receiverType = null)
    {
        var receiver = receiverType ?? ReceiverName;
        var result = ResultType == "T" ? receiver : ResultType;
        var parameters = Kind == BuiltinMemberKind.Method
            ? "(" + string.Join(", ", Parameters.Select(p => $"{(p.Type == "T" ? receiver : p.Type)} {p.Name}")) + ")"
            : "";
        return $"{result} {receiver}.{Name}{parameters}";
    }
}

/// <summary>A resolved use of a built-in member in the sources (for editor support).</summary>
public sealed record BuiltinMemberUse(SourceSpan Span, BuiltinMember Member, string ReceiverType);

/// <summary>
/// The catalog of built-in members. The compiler resolves member names only through this table, and editor support
/// (<c>takt editor-members</c>, <c>takt builtin-members</c>) exports the same entries.
/// </summary>
public static class BuiltinMembers
{
    private const string Utf = "Lengths and positions count bytes, not Unicode characters; positions start at 0.";
    private const string Tracked = "The result of a tracked operand keeps its Truncated flag; a requested cut does not set it.";

    public static ImmutableArray<BuiltinMember> All { get; } = Create();

    /// <summary>The receiver of the members of <c>json</c>, which is not a value of any type.</summary>
    public const string JsonReceiver = "json";

    /// <summary>The members of <c>json</c>; the compiler binds them by name, editor support takes them from here.</summary>
    public static IEnumerable<BuiltinMember> Json => All.Where(m => m.ReceiverName == JsonReceiver);

    /// <summary>The receiver of the members of a local <c>signal</c>, which has the type bool otherwise.</summary>
    public const string SignalReceiver = "signal";

    /// <summary>The members of a local signal; like those of <c>json</c> the compiler binds them by name.</summary>
    public static IEnumerable<BuiltinMember> Signal => All.Where(m => m.ReceiverName == SignalReceiver);

    /// <summary>The receiver of the members of <c>Cycle</c>, which is not a value of any type.</summary>
    public const string CycleReceiver = "Cycle";

    /// <summary>The members of <c>Cycle</c>; the compiler binds them by name, editor support takes them from here.</summary>
    public static IEnumerable<BuiltinMember> Cycle => All.Where(m => m.ReceiverName == CycleReceiver);

    private static ImmutableArray<BuiltinMember> Create()
    {
        var all = ImmutableArray.CreateBuilder<BuiltinMember>();

        void Add(BuiltinMemberId id, string name, BuiltinMemberKind kind, string receiver, string result, string documentation,
            Func<TypeSymbol, bool> applies, params BuiltinParameter[] parameters) =>
            all.Add(new BuiltinMember(id, name, kind, receiver, result, documentation, applies) { Parameters = [.. parameters] });

        void Property(BuiltinMemberId id, string name, string receiver, string result, string documentation, Func<TypeSymbol, bool> applies) =>
            Add(id, name, BuiltinMemberKind.Property, receiver, result, documentation, applies);

        void Method(BuiltinMemberId id, string name, string receiver, string result, string documentation, Func<TypeSymbol, bool> applies,
            params BuiltinParameter[] parameters) =>
            Add(id, name, BuiltinMemberKind.Method, receiver, result, documentation, applies, parameters);

        void Constant(BuiltinMemberId id, string name, string receiver, string result, string documentation, Func<TypeSymbol, bool> applies) =>
            Add(id, name, BuiltinMemberKind.Constant, receiver, result, documentation, applies);

        // --- string ---------------------------------------------------------------------------------
        Func<TypeSymbol, bool> text = IsString;
        BuiltinParameter pText = new("string", "text"), pCount = new("int", "count"), pIndex = new("int", "index"),
            pStart = new("int", "start"), pValue = new("string", "text");

        Property(BuiltinMemberId.StringLength, "Length", "string", "int", $"Current number of bytes of the text. {Utf}", text);
        Property(BuiltinMemberId.StringCapacity, "Capacity", "string", "int",
            "Maximum number of text bytes without the terminator; a compile-time constant.", text);
        Property(BuiltinMemberId.StringFreeSpace, "FreeSpace", "string", "int", "Capacity - Length.", text);
        Property(BuiltinMemberId.StringIsEmpty, "IsEmpty", "string", "bool", "True when Length is 0.", text);
        Property(BuiltinMemberId.StringIsFull, "IsFull", "string", "bool",
            "True when Length equals Capacity. It does not mean that text was lost.", text);
        all.Add(new BuiltinMember(BuiltinMemberId.StringTruncated, "Truncated", BuiltinMemberKind.Property, "string[N tracked]",
            "bool", "True when the value lost text because of insufficient capacity.", text)
        {
            Availability = "Only string[N tracked].",
            IsAvailable = static type => type is StringTypeSymbol { IsTracked: true },
        });

        Method(BuiltinMemberId.StringIndexOf, "IndexOf", "string", "int",
            $"Position of the first occurrence of text, or -1. An empty text is found at 0. Case-sensitive. {Utf}", text, pText);
        Method(BuiltinMemberId.StringContains, "Contains", "string", "bool",
            "True when the string contains text. An empty text is always contained. Case-sensitive.", text, pText);
        Method(BuiltinMemberId.StringStartsWith, "StartsWith", "string", "bool",
            "True when the string starts with text. An empty text always matches. Case-sensitive.", text, pText);
        Method(BuiltinMemberId.StringEndsWith, "EndsWith", "string", "bool",
            "True when the string ends with text. An empty text always matches. Case-sensitive.", text, pText);
        Method(BuiltinMemberId.StringLeft, "Left", "string", "string",
            $"First count bytes. count is limited to 0..Length; a negative constant is an error. {Tracked}", text, pCount);
        Method(BuiltinMemberId.StringRight, "Right", "string", "string",
            $"Last count bytes. count is limited to 0..Length; a negative constant is an error. {Tracked}", text, pCount);
        Method(BuiltinMemberId.StringSubstring, "Substring", "string", "string",
            $"count bytes from start. start is limited to 0..Length, count to 0..Length - start. {Utf} {Tracked}", text, pStart, pCount);
        Method(BuiltinMemberId.StringInsert, "Insert", "string", "string",
            $"Copy with text inserted before index; index is limited to 0..Length. The source is unchanged. {Utf}", text, pIndex, pValue);
        Method(BuiltinMemberId.StringRemove, "Remove", "string", "string",
            $"Copy without count bytes from index. index is limited to 0..Length, count to 0..Length - index. {Tracked}",
            text, pIndex, pCount);
        Method(BuiltinMemberId.StringReplace, "Replace", "string", "string",
            "Copy in which count bytes from index are replaced by text. index is limited to 0..Length, count to 0..Length - index. "
            + "The source is unchanged.", text, pIndex, pCount, pValue);

        // --- arrays ---------------------------------------------------------------------------------
        Func<TypeSymbol, bool> array = static type => type is ArrayTypeSymbol;
        Func<TypeSymbol, bool> vector = static type => type is ArrayTypeSymbol { Rank: 1 };
        BuiltinParameter dimension = new("int", "dimension");

        Property(BuiltinMemberId.ArrayLength, "Length", "array", "int", "Total number of elements.", array);
        Property(BuiltinMemberId.ArrayRank, "Rank", "array", "int", "Number of dimensions.", array);
        foreach (var (id, name, documentation) in new[]
        {
            (BuiltinMemberId.ArrayLowerBound, "LowerBound", "Lowest index."),
            (BuiltinMemberId.ArrayUpperBound, "UpperBound", "Highest index."),
        })
        {
            all.Add(new BuiltinMember(id, name, BuiltinMemberKind.Property, "array", "int", documentation, array)
            {
                Availability = "One-dimensional arrays.",
                IsAvailable = vector,
            });
        }

        Method(BuiltinMemberId.ArrayGetLength, "GetLength", "array", "int",
            "Number of elements of a dimension (constant index from 0).", array, dimension);
        Method(BuiltinMemberId.ArrayGetLowerBound, "GetLowerBound", "array", "int",
            "Lowest index of a dimension (constant index from 0).", array, dimension);
        Method(BuiltinMemberId.ArrayGetUpperBound, "GetUpperBound", "array", "int",
            "Highest index of a dimension (constant index from 0).", array, dimension);

        // --- date and time --------------------------------------------------------------------------
        Func<TypeSymbol, bool> Kinds(params BuiltinKind[] kinds) => type => type is B b && kinds.Contains(b.Kind);
        var dateAndTime = Kinds(BuiltinKind.DateAndTime);
        var calendar = Kinds(BuiltinKind.Date, BuiltinKind.DateAndTime);
        var clock = Kinds(BuiltinKind.DateAndTime, BuiltinKind.TimeOfDay);
        var duration = Kinds(BuiltinKind.Time);

        Property(BuiltinMemberId.Date, "Date", "datetime", "date", "Date part.", dateAndTime);
        Property(BuiltinMemberId.TimeOfDay, "TimeOfDay", "datetime", "tod", "Time of day part.", dateAndTime);
        Property(BuiltinMemberId.DayOfWeek, "DayOfWeek", "date | datetime", "int", "Day of the week, Monday = 1.", calendar);
        Property(BuiltinMemberId.Year, "Year", "date | datetime", "int", "Calendar year, for example 2026.", calendar);
        Property(BuiltinMemberId.Month, "Month", "date | datetime", "int", "Month 1..12.", calendar);
        Property(BuiltinMemberId.Day, "Day", "date | datetime", "int", "Day of the month 1..31.", calendar);
        Property(BuiltinMemberId.Hour, "Hour", "datetime | tod", "int", "Hour 0..23.", clock);
        Property(BuiltinMemberId.Minute, "Minute", "datetime | tod", "int", "Minute 0..59.", clock);
        Property(BuiltinMemberId.Second, "Second", "datetime | tod", "int", "Second 0..59.", clock);
        Property(BuiltinMemberId.Millisecond, "Millisecond", "datetime | tod", "int", "Millisecond 0..999.", clock);
        Property(BuiltinMemberId.TotalMilliseconds, "TotalMilliseconds", "time", "int", "Whole duration in milliseconds.", duration);
        Property(BuiltinMemberId.TotalSeconds, "TotalSeconds", "time", "double", "Whole duration in seconds.", duration);
        Property(BuiltinMemberId.TotalMinutes, "TotalMinutes", "time", "double", "Whole duration in minutes.", duration);
        Property(BuiltinMemberId.TotalHours, "TotalHours", "time", "double", "Whole duration in hours.", duration);
        Property(BuiltinMemberId.TotalDays, "TotalDays", "time", "double", "Whole duration in days.", duration);

        // --- numbers --------------------------------------------------------------------------------
        Func<TypeSymbol, bool> real = static type => type is B or NominalScalarTypeSymbol && type.Representation is { IsReal: true };
        Func<TypeSymbol, bool> integral = static type => type is B or NominalScalarTypeSymbol && type.Representation is { IsIntegral: true };
        Func<TypeSymbol, bool> bounded = type => integral(type) || real(type);

        Property(BuiltinMemberId.IsNaN, "IsNaN", "float | double", "bool", "True for NaN.", real);
        Property(BuiltinMemberId.IsFinite, "IsFinite", "float | double", "bool", "True for a finite value.", real);
        Property(BuiltinMemberId.IsInfinity, "IsInfinity", "float | double", "bool", "True for either infinity.", real);
        Constant(BuiltinMemberId.MinValue, "MinValue", "number", "T", "Smallest (finite) value of the type.", bounded);
        Constant(BuiltinMemberId.MaxValue, "MaxValue", "number", "T", "Largest (finite) value of the type.", bounded);
        Constant(BuiltinMemberId.BitCount, "BitCount", "integer", "int", "Number of bits of the type.", integral);
        Constant(BuiltinMemberId.NaN, "NaN", "float | double", "T", "Not a number.", real);
        Constant(BuiltinMemberId.PositiveInfinity, "PositiveInfinity", "float | double", "T", "Positive infinity.", real);
        Constant(BuiltinMemberId.NegativeInfinity, "NegativeInfinity", "float | double", "T", "Negative infinity.", real);

        // --- flags enums ----------------------------------------------------------------------------
        Func<TypeSymbol, bool> flags = static type => type is EnumTypeSymbol { IsFlags: true };
        BuiltinParameter mask = new("T", "flags");

        Method(BuiltinMemberId.HasAny, "HasAny", "[Flags] enum", "bool", "True when any of the flags is set.", flags, mask);
        Method(BuiltinMemberId.HasAll, "HasAll", "[Flags] enum", "bool", "True when all of the flags are set.", flags, mask);
        Method(BuiltinMemberId.FlagsSet, "Set", "[Flags] enum", "void", "Sets the flags.", flags, mask);
        Method(BuiltinMemberId.FlagsClear, "Clear", "[Flags] enum", "void", "Clears the flags.", flags, mask);
        Method(BuiltinMemberId.FlagsToggle, "Toggle", "[Flags] enum", "void", "Toggles the flags.", flags, mask);

        // --- json -----------------------------------------------------------------------------------
        const string Atomic = "Targets are assigned only when the whole message is valid and fits them.";
        const string JsonEncoding = "Optional encoding: \"utf-8\" reads UTF-8 bytes; the default is Windows-1250.";
        Func<TypeSymbol, bool> none = static _ => false;
        Method(BuiltinMemberId.JsonParse, "parse", JsonReceiver, "bool",
            $"Reads the values named by a mapping {{ \"key\": out target, … }}. {Atomic} {JsonEncoding}", none,
            new("string", "message"), new("mapping", "targets"), new("string", "encoding = \"windows-1250\""));
        Method(BuiltinMemberId.JsonTryGet, "tryGet", JsonReceiver, "bool",
            $"Reads one value of a constant path like \"a.b[2]\". {Atomic} {JsonEncoding}", none,
            new("string", "message"), new("string", "path"), new("out", "target"), new("string", "encoding = \"windows-1250\""));
        Method(BuiltinMemberId.JsonDeserialize, "deserialize", JsonReceiver, "bool",
            $"Reads a struct or an array; every member which is not ignored is required. {Atomic} {JsonEncoding}", none,
            new("string", "message"), new("out", "target"), new("string", "encoding = \"windows-1250\""));
        Method(BuiltinMemberId.JsonSerialize, "serialize", JsonReceiver, "string",
            "JSON of a struct or an array. A message which does not fit becomes an empty string.", none, new BuiltinParameter("struct", "value"));
        Property(BuiltinMemberId.JsonError, "error", JsonReceiver, "JsonError",
            "Result of the last read; read-only. Available in programs which read JSON.", none);
        Property(BuiltinMemberId.JsonErrorPosition, "errorPosition", JsonReceiver, "int",
            "Byte position of the error of the last read, or -1; read-only.", none);

        Property(BuiltinMemberId.SignalActive, "Active", SignalReceiver, "bool",
            "True while the activity runs, also in a gap whose value is false. A snapshot of the step at the declaration.", none);
        Property(BuiltinMemberId.SignalCompleted, "Completed", SignalReceiver, "bool",
            "True after the natural completion until the next activation; a cancelled activity is not completed.", none);

        // --- Cycle ----------------------------------------------------------------------------------
        Property(BuiltinMemberId.CycleNow, "Now", CycleReceiver, "time",
            "System time at the start of the current cycle; it wraps like the millisecond counter, measure with elapsed(start).", none);
        Property(BuiltinMemberId.CycleDelta, "Delta", CycleReceiver, "time",
            "Time between the starts of the current and the previous cycle; 0ms in the first cycle. Needs a program.", none);
        Property(BuiltinMemberId.CycleCount, "Count", CycleReceiver, "uint",
            "Number of the cycle since initialization, 1 in the first one. Needs a program.", none);
        Property(BuiltinMemberId.CycleFirst, "First", CycleReceiver, "bool",
            "True in the first cycle after initialization, like firstCycle(). Needs a program.", none);

        return all.ToImmutable();
    }

    public static bool IsString(TypeSymbol type) => type is StringTypeSymbol || type == B.String;

    private static bool IsValueReceiver(TypeSymbol type) =>
        type is B or NominalScalarTypeSymbol or StringTypeSymbol or ArrayTypeSymbol or EnumTypeSymbol;

    /// <summary>Members of a value of <paramref name="type"/> (or, with <paramref name="isStatic"/>, of the type name).</summary>
    public static IEnumerable<BuiltinMember> For(TypeSymbol type, bool isStatic) =>
        !IsValueReceiver(type) ? [] : All.Where(m => m.IsStatic == isStatic
            && m.IsReceiver(type) && m.IsAvailable(type));

    /// <summary>The member declared for the receiver, even when its further condition does not hold; names are case-sensitive.</summary>
    public static BuiltinMember? Find(TypeSymbol type, string name, bool isStatic) =>
        !IsValueReceiver(type) ? null
            : All.FirstOrDefault(m => m.IsStatic == isStatic && string.Equals(m.Name, name, StringComparison.Ordinal) && m.IsReceiver(type));
}
