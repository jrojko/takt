using System.Collections.Immutable;
using Takt.Syntax.Text;

namespace Takt.Syntax.Ast;

// ---------------------------------------------------------------------------
// Takt abstract syntax tree.
//
// * Independent of the ANTLR parse tree: no ANTLR type is reachable from here, so the
//   semantic analysis and backends never depend on the parser technology.
// * Every node carries the SourceSpan of the text it was built from.
// * Nodes are immutable. Lists are ImmutableArray<T> (never default).
// * The tree is purely syntactic: names are not resolved, types not checked.
// ---------------------------------------------------------------------------

public abstract record Node(SourceSpan Span);

/// <summary>Identifier exactly as written (Takt is case-sensitive, ordinal comparison).</summary>
public sealed record Identifier(string Text, SourceSpan Span) : Node(Span)
{
    public override string ToString() => Text;
}

/// <summary><c>A.B.C</c></summary>
public sealed record QualifiedName(ImmutableArray<Identifier> Parts, SourceSpan Span) : Node(Span)
{
    public string FullName => string.Join('.', Parts.Select(p => p.Text));

    public override string ToString() => FullName;
}

// --- Compilation unit -------------------------------------------------------

public sealed record CompilationUnit(
    string FilePath,
    ImmutableArray<UsingDirective> Usings,
    ImmutableArray<NamespaceDeclaration> Namespaces,
    ImmutableArray<Declaration> Declarations,
    SourceSpan Span) : Node(Span)
{
    /// <summary>Active symbol directives in source order, using offsets from the original text.</summary>
    public ImmutableArray<PreprocessorSymbolChange> SymbolChanges { get; init; } = [];

    /// <summary>The unit uses a JSON reading member of <c>json</c>, so the program may need the scanner (J09).</summary>
    public bool ReadsJson { get; init; }

    /// <summary>The unit composes a date, tod or dt from numbers, so the program may need the calendar runtime (D-081).</summary>
    public bool ComposesCalendar { get; init; }
    public bool UsesTangent { get; init; }
}

public readonly record struct PreprocessorSymbolChange(int Offset, string Symbol, bool IsDefined);

public sealed record UsingDirective(QualifiedName Name, SourceSpan Span) : Node(Span);

public sealed record NamespaceDeclaration(
    QualifiedName Name,
    ImmutableArray<UsingDirective> Usings,
    ImmutableArray<Declaration> Declarations,
    SourceSpan Span) : Node(Span);

// --- Attributes -------------------------------------------------------------

/// <summary><c>[Name(Arg, Key = Value)]</c>; one node per attribute (sections are flattened).</summary>
public sealed record AttributeNode(QualifiedName Name, ImmutableArray<AttributeArgument> Arguments, SourceSpan Span)
    : Node(Span);

/// <summary><c>Key = value</c> (Name set) or positional <c>value</c>.</summary>
public sealed record AttributeArgument(Identifier? Name, Expression Value, SourceSpan Span) : Node(Span);

// --- Types used in declarations ---------------------------------------------

/// <summary>
/// Type as written: <c>bool</c>, <c>Home.Light</c>, <c>int[8]</c>, <c>ref ISwitchable[]</c> (the
/// <c>ref</c> belongs to the declaration, not to the type). For arrays <see cref="IsArray"/> is true
/// and <see cref="ArrayLength"/> is null when the length is to be inferred from an initializer.
/// </summary>
/// <summary>
/// Type name with an optional <c>[length]</c>. With two pairs (<c>string[20][5]</c>, D-051) the first is
/// <see cref="Inner"/> (the capacity of the string) and the second is the array (<see cref="IsArray"/>, <see cref="ArrayLength"/>).
/// </summary>
public sealed record TypeReference(QualifiedName Name, bool IsArray, int? ArrayLength, SourceSpan Span) : Node(Span)
{
    /// <summary>The first of two bracket pairs: present, and its number if written.</summary>
    public (bool Present, int? Length) Inner { get; init; }

    /// <summary>String truncation tracking modifier (<c>string[N tracked]</c>, X30).</summary>
    public bool IsTracked { get; init; }

    /// <summary>
    /// D-054: dimensions of the array as written (<c>int[1..5]</c>, <c>int[3, 4]</c>); empty for <c>int[n]</c> and
    /// <c>int[]</c>. <see cref="ArrayLength"/> is then the number of all elements.
    /// </summary>
    public ImmutableArray<ArrayDimension> Dimensions { get; init; } = [];

    /// <summary>
    /// L37: the bracket groups as written when a bound is not an integer literal; the semantic analysis evaluates them
    /// and builds the reference with literal numbers (<see cref="Create"/>). Default when all bounds are literals.
    /// </summary>
    public ImmutableArray<ImmutableArray<DimensionSyntax>?> PendingGroups { get; init; }

    public bool HasPendingBounds => !PendingGroups.IsDefaultOrEmpty;

    /// <summary>
    /// A reference from its bracket groups (at most two; a null group is <c>[]</c>). <c>InvalidCapacity</c> is the
    /// first of two groups when it is not a plain number.
    /// </summary>
    public static (TypeReference Reference, string? InvalidCapacity) Create(
        QualifiedName name, IReadOnlyList<ImmutableArray<ArrayDimension>?> groups, bool tracked, SourceSpan span)
    {
        if (groups.Count == 0) return (new TypeReference(name, false, null, span), null);
        var array = groups[^1];
        int? total = array is { } a ? a.Aggregate(1, (n, d) => (int)Math.Min((long)n * d.Length, int.MaxValue)) : null;
        // int[n] stays a plain length; bounds or more dimensions are kept for the semantic analysis
        var plain = array is not { } list || list is [{ Lower: 0 }];
        var reference = new TypeReference(name, true, total, span) { Dimensions = plain ? [] : array!.Value };
        if (groups.Count == 1) return (reference with { IsTracked = tracked }, null);
        // string[20][5]: the first pair is the capacity, a plain number
        int? capacity = null;
        string? invalid = null;
        if (groups[0] is { } inner)
        {
            if (inner is [{ Lower: 0 } only]) capacity = only.Length;
            else invalid = string.Join(", ", inner);
        }

        return (reference with { Inner = (true, capacity), IsTracked = tracked }, invalid);
    }

    public override string ToString()
    {
        if (HasPendingBounds)
        {
            return Name.FullName + string.Concat(PendingGroups.Select((g, i) =>
                $"[{(g is { } dims ? string.Join(", ", dims.Select(d => d.Text)) : "")}{(IsTracked && i == 0 ? " tracked" : "")}]"));
        }

        static string Len(int? n) => n?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";
        var inner = Inner.Present ? $"[{Len(Inner.Length)}{(IsTracked ? " tracked" : "")}]" : "";
        var array = Dimensions.IsDefaultOrEmpty ? Len(ArrayLength) : string.Join(", ", Dimensions);
        if (IsTracked && !Inner.Present) array += " tracked";
        return IsArray ? $"{Name.FullName}{inner}[{array}]" : Name.FullName;
    }
}

/// <summary>L37: one dimension with expression bounds: <c>n</c> (no <see cref="Lower"/>) or <c>lo..hi</c>.</summary>
public sealed record DimensionSyntax(Expression? Lower, Expression Upper, string Text, SourceSpan Span);

/// <summary>One array dimension: indices <see cref="Lower"/> .. <see cref="Lower"/> + <see cref="Length"/> − 1 (D-054).</summary>
public sealed record ArrayDimension(int Lower, int Length)
{
    public int Upper => Lower + Length - 1;

    public override string ToString() => Lower == 0
        ? Length.ToString(System.Globalization.CultureInfo.InvariantCulture)
        : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Lower}..{Upper}");
}

// --- Top-level declarations -------------------------------------------------

public abstract record Declaration(ImmutableArray<AttributeNode> Attributes, Identifier Name, SourceSpan Span) : Node(Span);

public sealed record StaticAssertion(Expression Condition, string? Message, SourceSpan Span) : Node(Span);

public sealed record StaticAssertionDeclaration(Identifier Name, StaticAssertion Assertion)
    : Declaration([], Name, Assertion.Span);

/// <summary>
/// <c>const T jméno = výraz;</c> or, D-080, <c>const T[N] jméno = [ … ];</c>: then <see cref="Value"/> is null and
/// <see cref="Elements"/> holds the array initializer (a constant array in code memory).
/// </summary>
public sealed record ConstantDefinition(TypeReference Type, Identifier Name, Expression? Value, SourceSpan Span, ArrayInitializer? Elements = null) : Node(Span);

public sealed record ConstantDeclaration(ConstantDefinition Definition)
    : Declaration([], Definition.Name, Definition.Span);

public sealed record TypeAliasDeclaration(Identifier Name, TypeReference? Target, SourceSpan Span)
    : Declaration([], Name, Span)
{
    /// <summary>L38: the target read as a path (null when it can only be a type); <see cref="Target"/> is null when it can only be a path.</summary>
    public Expression? Path { get; init; }
}

public sealed record NominalTypeDeclaration(Identifier Name, TypeReference UnderlyingType, SourceSpan Span)
    : Declaration([], Name, Span);

/// <summary><c>type Name : I1, I2 { members }</c></summary>
public sealed record TypeDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    Identifier Name,
    ImmutableArray<QualifiedName> Interfaces,
    ImmutableArray<MemberDeclaration> Members,
    SourceSpan Span) : Declaration(Attributes, Name, Span);

/// <summary><c>struct Name { data members }</c> (D-049): plain data with value semantics, no ports or methods.</summary>
public sealed record StructDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    Identifier Name,
    ImmutableArray<MemberDeclaration> Members,
    SourceSpan Span) : Declaration(Attributes, Name, Span);

/// <summary><c>program Name { members }</c></summary>
public sealed record ProgramDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    Identifier Name,
    ImmutableArray<MemberDeclaration> Members,
    SourceSpan Span) : Declaration(Attributes, Name, Span);

/// <summary><c>interface Name { signatures }</c></summary>
public sealed record InterfaceDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    Identifier Name,
    ImmutableArray<MethodSignature> Methods,
    SourceSpan Span) : Declaration(Attributes, Name, Span)
{
    /// <summary>E06: events every implementation has to declare.</summary>
    public ImmutableArray<EventDeclaration> Events { get; init; } = [];
}

/// <summary><c>enum Name [: underlying] { A, B = 3 }</c> (D-046). <see cref="UnderlyingType"/> null = <c>int</c>.</summary>
public sealed record EnumDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    Identifier Name,
    TypeReference? UnderlyingType,
    ImmutableArray<EnumItem> Items,
    SourceSpan Span) : Declaration(Attributes, Name, Span);

public sealed record EnumItem(Identifier Name, long? Value, SourceSpan Span) : Node(Span)
{
    public Expression? Initializer { get; init; }
}

/// <summary>Stand-alone function <c>int Max(int a, int b) { … }</c>.</summary>
public sealed record FunctionDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    MethodSignature Signature,
    BlockStatement Body,
    SourceSpan Span) : Declaration(Attributes, Signature.Name, Span);

/// <summary><c>global [retain] T name [= init];</c></summary>
public sealed record GlobalDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    bool IsRetain,
    TypeReference Type,
    Identifier Name,
    Initializer? Initializer,
    SourceSpan Span) : Declaration(Attributes, Name, Span);

/// <summary><c>extern T name;</c></summary>
public sealed record ExternDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    TypeReference Type,
    Identifier Name,
    SourceSpan Span) : Declaration(Attributes, Name, Span);

// --- Members of type / program ----------------------------------------------

public abstract record MemberDeclaration(ImmutableArray<AttributeNode> Attributes, Identifier Name, SourceSpan Span) : Node(Span);

public sealed record StaticAssertionMember(Identifier Name, StaticAssertion Assertion)
    : MemberDeclaration([], Name, Assertion.Span);

/// <summary>L38: an alias of a static path, visible inside the declaring component.</summary>
public sealed record AliasMember(TypeAliasDeclaration Alias)
    : MemberDeclaration([], Alias.Name, Alias.Span);

public sealed record ConstantMember(ConstantDefinition Definition)
    : MemberDeclaration([], Definition.Name, Definition.Span);

public sealed record LifecycleHandler(Identifier Phase, BlockStatement Body, SourceSpan Span)
    : MemberDeclaration([], Phase, Span);

public sealed record EventDeclaration(
    Identifier Name,
    ImmutableArray<Parameter> Parameters,
    SourceSpan Span) : MemberDeclaration([], Name, Span)
{
    public TypeReference? ReturnType { get; init; }
}

public sealed record EventHandlerDeclaration(
    Identifier Source,
    Identifier Event,
    ImmutableArray<Parameter> Parameters,
    BlockStatement Body,
    SourceSpan Span) : MemberDeclaration([], Event, Span)
{
    public Expression SourcePath { get; init; } = new NameExpression(Source, Source.Span);

    /// <summary>A17: the index variable of <c>on lights[int i].Changed</c>; the source path is the array.</summary>
    public Parameter? SourceIndex { get; init; }
}

public enum PortKind
{
    In,
    Out,
    Ref,
}

/// <summary><c>in|out|ref T name;</c> – a binding, initialised where the instance is declared.</summary>
public sealed record PortDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    PortKind Kind,
    TypeReference Type,
    Identifier Name,
    SourceSpan Span) : MemberDeclaration(Attributes, Name, Span)
{
    /// <summary>A15: the static binding of a reference member of the root program.</summary>
    public Initializer? Initializer { get; init; }
}

/// <summary><c>T name [= init];</c> – data member or component instance.</summary>
public sealed record FieldDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    TypeReference Type,
    Identifier Name,
    Initializer? Initializer,
    SourceSpan Span) : MemberDeclaration(Attributes, Name, Span)
{
    public bool IsReadOnly { get; init; }
}

public sealed record MethodDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    MethodSignature Signature,
    BlockStatement Body,
    SourceSpan Span) : MemberDeclaration(Attributes, Signature.Name, Span);

public sealed record PropertyDeclaration(
    ImmutableArray<AttributeNode> Attributes,
    TypeReference Type,
    Identifier Name,
    ImmutableArray<PropertyAccessor> Accessors,
    SourceSpan Span) : MemberDeclaration(Attributes, Name, Span);

public sealed record PropertyAccessor(
    bool IsSetter,
    Expression? Expression,
    BlockStatement? Body,
    SourceSpan Span) : Node(Span);

/// <summary>Return type (null = void), name and parameters.</summary>
public sealed record MethodSignature(
    TypeReference? ReturnType,
    Identifier Name,
    ImmutableArray<Parameter> Parameters,
    SourceSpan Span) : Node(Span)
{
    public bool IsVoid => ReturnType is null;
    /// <summary>Attributes of an interface method (always rejected by the semantics).</summary>
    public ImmutableArray<AttributeNode> Attributes { get; init; } = [];
}

public enum ParameterMode
{
    Value,
    In,
    Out,
    Ref,
}

public sealed record Parameter(ParameterMode Mode, TypeReference Type, Identifier Name, SourceSpan Span) : Node(Span)
{
    public Expression? Default { get; init; }
}

// --- Initializers -----------------------------------------------------------

public abstract record Initializer(SourceSpan Span) : Node(Span);

public sealed record ExpressionInitializer(Expression Expression, SourceSpan Span) : Initializer(Span);

/// <summary><c>{ a = x, b = { … } }</c></summary>
public sealed record ObjectInitializer(ImmutableArray<MemberInitializer> Members, SourceSpan Span) : Initializer(Span)
{
    /// <summary>D-099: attributes written before the braces (<c>[Expose("s101")] { … }</c>), empty for plain initializers.</summary>
    public ImmutableArray<AttributeNode> Attributes { get; init; } = [];
}

public sealed record MemberInitializer(Identifier Name, Initializer Value, SourceSpan Span) : Node(Span);

/// <summary><c>[a, b, c]</c></summary>
public sealed record ArrayInitializer(ImmutableArray<Initializer> Elements, SourceSpan Span) : Initializer(Span);

// --- Statements -------------------------------------------------------------

public abstract record Statement(SourceSpan Span) : Node(Span);

public sealed record StaticAssertionStatement(StaticAssertion Assertion) : Statement(Assertion.Span);

/// <summary>L38: a local alias of a static path.</summary>
public sealed record LocalAliasStatement(TypeAliasDeclaration Alias) : Statement(Alias.Span);

public sealed record LocalConstantStatement(ConstantDefinition Definition) : Statement(Definition.Span);

public sealed record BlockStatement(ImmutableArray<Statement> Statements, SourceSpan Span) : Statement(Span);

/// <summary>Local variable <c>[ref] T name [= init];</c></summary>
public sealed record LocalVariableStatement(
    bool IsRef,
    TypeReference Type,
    Identifier Name,
    Initializer? Initializer,
    SourceSpan Span) : Statement(Span);

public sealed record ExpressionStatement(Expression Expression, SourceSpan Span) : Statement(Span);

/// <summary>L53: <c>(a, b) = (b, a);</c></summary>
public sealed record MultiAssignmentStatement(ImmutableArray<Expression> Targets, ImmutableArray<Expression> Values,
    SourceSpan Span) : Statement(Span);

public sealed record EmitStatement(
    Identifier Event,
    ImmutableArray<Argument> Arguments,
    SourceSpan Span) : Statement(Span);

public sealed record IfStatement(Expression Condition, Statement Then, Statement? Else, SourceSpan Span) : Statement(Span)
{
    public bool IsStatic { get; init; }
}

public sealed record SwitchStatement(Expression Selector, ImmutableArray<SwitchSection> Sections, SourceSpan Span) : Statement(Span);

public sealed record SwitchSection(ImmutableArray<SwitchLabel> Labels, BlockStatement Body, SourceSpan Span) : Node(Span);

/// <summary>A null value denotes the default label.</summary>
public sealed record SwitchLabel(Expression? Value, SourceSpan Span) : Node(Span);

public sealed record WhileStatement(Expression Condition, Statement Body, SourceSpan Span) : Statement(Span);

public sealed record DoWhileStatement(Statement Body, Expression Condition, SourceSpan Span) : Statement(Span);

public sealed record OnceStatement(BlockStatement Body, SourceSpan Span) : Statement(Span);

/// <summary>
/// <c>for (init; cond; iter) body</c>. The initializer is either a variable declaration
/// (<see cref="Declaration"/>) or a list of expressions (<see cref="InitExpressions"/>), not both.
/// </summary>
public sealed record ForStatement(
    ImmutableArray<LocalVariableStatement> Declarations,
    ImmutableArray<Expression> InitExpressions,
    Expression? Condition,
    ImmutableArray<Expression> Iterators,
    Statement Body,
    SourceSpan Span) : Statement(Span);

/// <summary><c>foreach ([ref] T name in collection) body</c></summary>
public sealed record ForeachStatement(
    bool IsRef,
    TypeReference Type,
    Identifier Name,
    Expression Collection,
    Statement Body,
    SourceSpan Span) : Statement(Span);

public sealed record OnTimingStatement(CallExpression Trigger, Statement Body, SourceSpan Span) : Statement(Span);

public sealed record OnSampleStatement(CallExpression Trigger, Statement Body, SourceSpan Span) : Statement(Span);

/// <summary><c>on repeat(source, count) body</c> (R14).</summary>
public sealed record OnRepeatStatement(CallExpression Trigger, Statement Body, SourceSpan Span) : Statement(Span);

public sealed record ReturnStatement(Expression? Value, SourceSpan Span) : Statement(Span);

public sealed record BreakStatement(SourceSpan Span) : Statement(Span);

public sealed record NoBreakStatement(SourceSpan Span) : Statement(Span);

public sealed record ContinueStatement(SourceSpan Span) : Statement(Span);

// --- Expressions ------------------------------------------------------------

public abstract record Expression(SourceSpan Span) : Node(Span);

public sealed record NameExpression(Identifier Name, SourceSpan Span) : Expression(Span);

public enum LiteralKind
{
    Bool,
    Integer,
    Real,
    Time,
    String,
    Date,
    TimeOfDay,
    DateAndTime,
}

/// <summary>
/// Literal. <see cref="Value"/> is <c>bool</c>, <c>long</c> (integer), <c>double</c> (real),
/// <c>long</c> milliseconds (time), <c>string</c> (unescaped), <c>double</c> seconds since 1970-01-01 (date, date and
/// time) or <c>long</c> milliseconds since midnight (time of day, D-047). <see cref="Text"/> is the source text.
/// </summary>
public sealed record LiteralExpression(LiteralKind Kind, object Value, string Text, SourceSpan Span) : Expression(Span)
{
    public string? EncodingPrefix { get; init; }
}

public enum InterpolationKind
{
    /// <summary><c>$"…"</c>, <c>$$"""…"""</c> and their <c>compact</c> form.</summary>
    Text,
    /// <summary><c>json $$"""…"""</c>: a checked and minified JSON template.</summary>
    Json,
}

public abstract record InterpolationPart(SourceSpan Span) : Node(Span);

public sealed record InterpolationText(string Value, SourceSpan Span) : InterpolationPart(Span);

public sealed record InterpolationHole(Expression Value, string? Format, SourceSpan FormatSpan, SourceSpan Span)
    : InterpolationPart(Span);

public sealed record InterpolatedStringExpression(InterpolationKind Kind, ImmutableArray<InterpolationPart> Parts, string Text,
    SourceSpan Span) : Expression(Span)
{
    public string? EncodingPrefix { get; init; }
}

public enum UnaryOperator
{
    Not,        // !
    Plus,       // +
    Minus,      // -
    AddressOf,  // &  (reference to a named symbol / instance)
    BitwiseNot, // ~  (D-048)
}

public sealed record CastExpression(TypeReference TargetType, Expression Operand, SourceSpan Span) : Expression(Span);

public sealed record UnaryExpression(UnaryOperator Operator, Expression Operand, SourceSpan Span) : Expression(Span);

public enum BinaryOperator
{
    LogicalOr,
    LogicalAnd,
    Equal,
    NotEqual,
    Less,
    LessOrEqual,
    Greater,
    GreaterOrEqual,
    Add,
    Subtract,
    Multiply,
    Divide,
    Remainder,
    BitwiseAnd,  // &   (D-048)
    BitwiseOr,   // |
    BitwiseXor,  // ^
    ShiftLeft,   // <<
    ShiftRight,  // >>
}

public sealed record UpdateExpression(Expression Target, bool Increment, bool Postfix, SourceSpan Span) : Expression(Span);

public sealed record BinaryExpression(BinaryOperator Operator, Expression Left, Expression Right, SourceSpan Span) : Expression(Span);

public sealed record ComparisonChainExpression(ImmutableArray<Expression> Operands, ImmutableArray<BinaryOperator> Operators, SourceSpan Span)
    : Expression(Span);

public sealed record RangeMembershipExpression(Expression Value, Expression Lower, Expression Upper, SourceSpan Span) : Expression(Span);

public sealed record ListMembershipExpression(Expression Value, ImmutableArray<Expression> Items, SourceSpan Span) : Expression(Span);

public sealed record ArrayMembershipExpression(Expression Value, Expression Collection, SourceSpan Span) : Expression(Span);

public sealed record ImplementsExpression(Expression Subject, QualifiedName InterfaceName, SourceSpan Span) : Expression(Span);

/// <summary><c>target = value</c> (right associative).</summary>
public sealed record AssignmentExpression(Expression Target, Expression Value, SourceSpan Span) : Expression(Span)
{
    public bool IsParenthesized { get; init; }
    public bool IsAppend { get; init; }
    public BinaryOperator? OtherCompoundOperator { get; init; }
    public BinaryOperator? BitwiseOperator { get; init; }
}

public enum ReactiveModifierKind
{
    Triggered,
    Until,
    While,
}

public sealed record ReactiveModifier(ReactiveModifierKind Kind, Expression Condition, SourceSpan Span) : Node(Span);

/// <summary><c>operand [triggered a] [until b] [while c]</c> (R17-R19); the modifiers are in source order.</summary>
public sealed record ReactiveExpression(Expression Operand, ImmutableArray<ReactiveModifier> Modifiers, SourceSpan Span)
    : Expression(Span);

/// <summary><c>first then second [then ...]</c> (R20).</summary>
public sealed record ThenExpression(ImmutableArray<Expression> Operands, SourceSpan Span) : Expression(Span);

/// <summary><c>target.Member</c></summary>
public sealed record MemberAccessExpression(Expression Target, Identifier Member, SourceSpan Span) : Expression(Span);

/// <summary><c>target[index]</c></summary>
public sealed record IndexExpression(Expression Target, Expression Index, SourceSpan Span) : Expression(Span)
{
    /// <summary>Indices after the first of a multi-dimensional access <c>m[i, j]</c> (D-054).</summary>
    public ImmutableArray<Expression> MoreIndices { get; init; } = [];
}

/// <summary><c>target[lower..upper]</c>, an inclusive bit range.</summary>
public sealed record BitRangeExpression(Expression Target, Expression Lower, Expression Upper, SourceSpan Span) : Expression(Span);

/// <summary><c>Condition ? WhenTrue : WhenFalse</c> (D-055).</summary>
public sealed record ConditionalExpression(Expression Condition, Expression WhenTrue, Expression WhenFalse, SourceSpan Span) : Expression(Span);

public sealed record SwitchExpression(Expression Selector, ImmutableArray<SwitchExpressionArm> Arms, SourceSpan Span) : Expression(Span);

/// <summary>A null pattern denotes the default arm.</summary>
public sealed record SwitchExpressionArm(Expression? Pattern, Expression Value, SourceSpan Span) : Node(Span)
{
    public BinaryOperator? Relation { get; init; }
}

/// <summary><c>target(args)</c></summary>
public sealed record CallExpression(Expression Target, ImmutableArray<Argument> Arguments, SourceSpan Span) : Expression(Span);

/// <summary>The static description of a JSON document, an argument of <c>json.parse</c> (J01).</summary>
public sealed record JsonMappingExpression(ImmutableArray<JsonEntry> Entries, SourceSpan Span) : Expression(Span);

/// <summary>
/// <c>"key"?: out target = default, count: out n</c>. <paramref name="Target"/> is a nested
/// <see cref="JsonMappingExpression"/> or the variable which receives the value.
/// </summary>
public sealed record JsonEntry(string Key, bool IsOptional, Expression Target, Expression? Default, Expression? Count,
    SourceSpan KeySpan, SourceSpan Span) : Node(Span);

public sealed record EmitExpression(Identifier Event, ImmutableArray<Argument> Arguments, SourceSpan Span) : Expression(Span);

public enum ArgumentKind
{
    Positional,
    Named,  // Name: value
    Out,    // out value
    Ref,    // ref value
}

public sealed record Argument(ArgumentKind Kind, Identifier? Name, Expression Value, SourceSpan Span) : Node(Span)
{
    /// <summary>Named argument given by reference: <c>name: ref variable</c> (IEC VAR_IN_OUT, D-071).</summary>
    public bool IsRef { get; init; }
}

/// <summary>A local declared in an <c>out</c> argument. Its type can use contextual <c>var</c>.</summary>
public sealed record OutVariableDeclaration(TypeReference Type, Identifier Name, SourceSpan Span) : Expression(Span);
