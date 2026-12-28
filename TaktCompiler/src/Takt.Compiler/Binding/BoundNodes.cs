using System.Collections.Immutable;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;

namespace Takt.Compiler.Binding;

// ---------------------------------------------------------------------------
// Bound tree: the result of semantic analysis of method bodies and initializers.
// Every name is resolved to a symbol, every expression has a type, implicit
// conversions are explicit nodes. This is the input of the IR lowering; it does not
// depend on any backend.
// ---------------------------------------------------------------------------

public abstract record BoundNode(Node Syntax);

// --- Expressions ----------------------------------------------------------------

public abstract record BoundExpression(Node Syntax, TypeSymbol Type) : BoundNode(Syntax)
{
    /// <summary>Compile-time value (bool, long, double, long ms for time) or null.</summary>
    public virtual object? ConstantValue => null;
}

public sealed record BoundError(Node Syntax) : BoundExpression(Syntax, ErrorTypeSymbol.Instance);

public sealed record BoundLiteral(Node Syntax, TypeSymbol Type, object Value) : BoundExpression(Syntax, Type)
{
    public override object? ConstantValue => Value;
}

/// <summary>
/// Access to a variable. <see cref="Receiver"/> is null for members of <c>this</c>, locals, parameters
/// and globals; otherwise the component instance (or IEC FB instance) whose member is accessed.
/// Ports and reference variables are implicitly dereferenced (spec § 4).
/// </summary>
public sealed record BoundVariableAccess(Node Syntax, BoundExpression? Receiver, VariableSymbol Variable)
    : BoundExpression(Syntax, Variable.Type);

internal sealed record BoundPropertyAccess(Node Syntax, BoundExpression? Receiver, PropertySymbol Property)
    : BoundExpression(Syntax, Property.Type);

internal enum ArrayProperty { Length, Rank, LowerBound, UpperBound }

/// <summary>Read-only array shape information, optionally for one dimension.</summary>
internal sealed record BoundArrayPropertyAccess(Node Syntax, BoundExpression Receiver, ArrayProperty Property)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Int)
{
    public override object? ConstantValue => (Receiver.Type as ArrayTypeSymbol) is { } array
        ? Property switch
        {
            ArrayProperty.Length when array.Length is { } n => (long)n,
            ArrayProperty.Rank => (long)array.Rank,
            ArrayProperty.LowerBound when array.Rank == 1 => (long)array.Lower,
            ArrayProperty.UpperBound when array.Length is { } length && array.Rank == 1 => (long)(array.Lower + length - 1),
            _ => null,
        }
        : null;
}

/// <summary>D-080: a constant array in code memory; only its elements can be read (<see cref="BoundElementAccess"/>).</summary>
public sealed record BoundConstantArray(Node Syntax, ArrayTypeSymbol Array, ConstantSymbol Constant)
    : BoundExpression(Syntax, Array);

/// <summary><c>array[index]</c>. Elements of reference arrays are dereferenced.</summary>
public sealed record BoundElementAccess(Node Syntax, TypeSymbol Type, BoundExpression Array, BoundExpression Index)
    : BoundExpression(Syntax, Type);

internal sealed record BoundBitSelection(Node Syntax, TypeSymbol Type, BoundExpression Receiver, int Low, int Width,
    BoundExpression? DynamicIndex = null)
    : BoundExpression(Syntax, Type)
{
    public long Mask => (1L << Width) - 1;

    public override object? ConstantValue
    {
        get
        {
            if (DynamicIndex is not null || Receiver.ConstantValue is not long bits) return null;
            var value = (bits >> Low) & Mask;
            return Type == BuiltinTypeSymbol.Bool ? (object)(value != 0) : value;
        }
    }
}

/// <summary>
/// D-054: index into the block of an array with bounds or several dimensions: Σ (index_k − lower_k) row by row, each
/// index checked against its dimension. <paramref name="Constant"/> when all indices are constant.
/// </summary>
public sealed record BoundArrayIndex(Node Syntax, ImmutableArray<BoundExpression> Indices, ImmutableArray<ArrayDimension> Dimensions, long? Constant)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Int)
{
    public override object? ConstantValue => Constant;
}

/// <summary><c>Condition ? WhenTrue : WhenFalse</c> (D-055); only the chosen branch is evaluated.</summary>
public sealed record BoundConditional(Node Syntax, TypeSymbol Type, BoundExpression Condition, BoundExpression WhenTrue, BoundExpression WhenFalse, object? Constant)
    : BoundExpression(Syntax, Type)
{
    public override object? ConstantValue => Constant;
}

internal sealed record BoundSwitchExpression(Node Syntax, TypeSymbol Type, BoundExpression Selector,
    ImmutableArray<BoundSwitchArm> Arms, int? SelectedArm) : BoundExpression(Syntax, Type)
{
    public override object? ConstantValue => SelectedArm is int index ? Arms[index].Value.ConstantValue : null;
}

internal sealed record BoundSwitchArm(BoundBinary? Test, BoundExpression Value);

/// <summary>L55: min(max(Value, Lower), Upper) of integers or reals; the bounds have the type of the value.</summary>
internal sealed record BoundClamp(Node Syntax, BoundExpression Value, BoundExpression Lower, BoundExpression Upper, object? Constant)
    : BoundExpression(Syntax, Value.Type)
{
    public override object? ConstantValue => Constant;
}

internal sealed record BoundSaturatingArithmetic(Node Syntax, BoundExpression Left, BoundExpression Right,
    BinaryOperator Operator, long? Constant) : BoundExpression(Syntax, Left.Type)
{
    public override object? ConstantValue => Constant;
}

internal enum ComparisonSequenceKind { Chain, Range, List }

// Keep source operands separate from pair-specific conversions so lowering can evaluate each source operand once.
internal sealed record BoundComparisonSequence(Node Syntax, ComparisonSequenceKind Kind, ImmutableArray<BoundExpression> Operands,
    ImmutableArray<BoundBinary> Comparisons, bool? Constant)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Bool)
{
    public override object? ConstantValue => Constant;
}

public sealed record BoundUnary(Node Syntax, TypeSymbol Type, UnaryOperator Operator, BoundExpression Operand, object? Constant)
    : BoundExpression(Syntax, Type)
{
    public override object? ConstantValue => Constant;
}

public enum SampleOperator { Rising, Falling, Previous, Changed }

public sealed record BoundSample(Node Syntax, BoundExpression Operand, SampleOperator Operator, int InitializedSlot, int PreviousSlot)
    : BoundExpression(Syntax, Operator == SampleOperator.Previous ? Operand.Type : BuiltinTypeSymbol.Bool);

public sealed record BoundFirstCycle(Node Syntax) : BoundExpression(Syntax, BuiltinTypeSymbol.Bool);

/// <summary>D-082: a value of the time base of the PLC cycle (<c>Cycle.First</c> is a <see cref="BoundFirstCycle"/>).</summary>
public enum CycleValue { Now, Delta, Count }

/// <summary>D-082: <c>Cycle.Now</c>, <c>Cycle.Delta</c>, <c>Cycle.Count</c>.</summary>
public sealed record BoundCycleValue(Node Syntax, CycleValue Value, TypeSymbol Type) : BoundExpression(Syntax, Type);

internal sealed record BoundNativeTask(Node Syntax, ProgramProcessMethod Entry, TypeSymbol Type, bool? Enable)
    : BoundExpression(Syntax, Type);

/// <summary>D-082: <c>elapsed(start)</c>, the time since a value of <c>Cycle.Now</c>. It has no state.</summary>
public sealed record BoundElapsed(Node Syntax, BoundExpression Start) : BoundExpression(Syntax, BuiltinTypeSymbol.Time);

internal enum TimingOperator { Duration, After, Every }

internal sealed record BoundTiming(Node Syntax, TimingOperator Operator, BoundExpression? Condition,
    long Interval, int ActiveSlot, int TimestampSlot, int ElapsedSlot)
    : BoundExpression(Syntax, Operator == TimingOperator.Duration ? BuiltinTypeSymbol.Time : BuiltinTypeSymbol.Bool);

/// <summary>R12: <c>pulse(T)</c>.</summary>
internal sealed record BoundPulse(Node Syntax, long Interval, int StartedSlot, int TimestampSlot, int ElapsedSlot)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Bool);

/// <summary>R15: <c>delay(T)</c>; the value is always false, the reached interval is the finished state.</summary>
internal sealed record BoundDelay(Node Syntax, long Interval, int StartedSlot, int TimestampSlot, int ElapsedSlot)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Bool);

/// <summary>
/// R16: <c>hold(input, T)</c>. <paramref name="HighSlot"/> is the last input, <paramref name="TailSlot"/> is true
/// while the output outlasts it.
/// </summary>
internal sealed record BoundHold(Node Syntax, BoundExpression Input, long Interval, int HighSlot, int TailSlot,
    int TimestampSlot, int ElapsedSlot) : BoundExpression(Syntax, BuiltinTypeSymbol.Bool);

/// <summary>R20: the phases of <c>a then b</c>; a nested <c>then</c> is flattened. Only the last one may be infinite.</summary>
internal sealed record BoundThen(Node Syntax, ImmutableArray<BoundExpression> Phases, int PhaseSlot)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Bool);

/// <summary>R13: <c>blink(on, off)</c>; the slot <paramref name="OffSlot"/> is true in the gap.</summary>
internal sealed record BoundBlink(Node Syntax, long OnTime, long OffTime, int StartedSlot, int OffSlot,
    int TimestampSlot, int ElapsedSlot)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Bool);

/// <summary>R14: <c>repeat(source, count)</c>. The previous sample exists only for a level source.</summary>
internal sealed record BoundRepeat(Node Syntax, BoundExpression Source, int Count, bool EventSource,
    int CountSlot, int DoneSlot, int PreviousSlot)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Bool);

/// <summary>
/// R17-R19: a reactive operand with its control conditions. <paramref name="ResetSlots"/> are the flags and counters
/// written lexically inside the operand: an activation clears them.
/// </summary>
internal sealed record BoundReactive(Node Syntax, BoundExpression Operand, BoundExpression? Trigger, BoundExpression? Until,
    BoundExpression? While, int StartedSlot, int ActiveSlot, int PreviousWhileSlot, ImmutableArray<int> ResetSlots)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Bool)
{
    /// <summary>R21: the latched natural completion; only the expression of a signal keeps it, otherwise -1.</summary>
    public int CompletedSlot { get; init; } = -1;
}

public sealed record BoundBinary(Node Syntax, TypeSymbol Type, BinaryOperator Operator, BoundExpression Left, BoundExpression Right, object? Constant)
    : BoundExpression(Syntax, Type)
{
    public override object? ConstantValue => Constant;
}

internal sealed record BoundCalendarShift(Node Syntax, BinaryOperator Operator, BoundExpression Left, BoundExpression Right, double? Seconds)
    : BoundExpression(Syntax, BuiltinTypeSymbol.DateAndTime)
{
    public override object? ConstantValue => Seconds;
}

internal sealed record BoundCalendarDifference(Node Syntax, BoundExpression Left, BoundExpression Right, long? Milliseconds)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Time)
{
    public override object? ConstantValue => Milliseconds;
}

internal enum RealPredicate { IsNaN, IsFinite, IsInfinity }

internal sealed record BoundRealPredicate(Node Syntax, BoundExpression Receiver, RealPredicate Predicate, bool? Constant)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Bool)
{
    public override object? ConstantValue => Constant;
}

/// <summary>D-072: the real math functions of the language; each is one xPRO instruction except Deg and Rad (a multiplication).</summary>
internal enum MathFunction { Sin, Cos, Tan, Asin, Acos, Atan, Sqrt, Exp, Ln, Log, Abs, Deg, Rad }

/// <summary>D-072: a math function of a float or a double; the result has the type of the operand.</summary>
internal sealed record BoundMathFunction(Node Syntax, MathFunction Function, BoundExpression Operand, object? Constant)
    : BoundExpression(Syntax, Operand.Type)
{
    public override object? ConstantValue => Constant;
}

/// <summary>D-072: pow(x, y) of two floats or two doubles.</summary>
internal sealed record BoundPower(Node Syntax, BoundExpression Base, BoundExpression Exponent, object? Constant)
    : BoundExpression(Syntax, Base.Type)
{
    public override object? ConstantValue => Constant;
}

internal enum CalendarPart { Year, Month, Day }

/// <summary>T05: year, month or day of month of the day containing a date or dt value.</summary>
internal sealed record BoundCalendarPart(Node Syntax, BoundExpression Receiver, CalendarPart Part, long? Constant)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Int)
{
    public override object? ConstantValue => Constant;
}

internal sealed record BoundDayOfWeek(Node Syntax, BoundExpression Receiver, long? Day)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Int)
{
    public override object? ConstantValue => Day;
}

/// <summary>
/// Implicit widening conversion (D-016) or, with <paramref name="IsExplicit"/>, the explicit conversion <c>T(x)</c>
/// (D-045), which may narrow (wrap-around), truncate a REAL toward zero, or change between an enum and an integer.
/// </summary>
public sealed record BoundConversion(Node Syntax, TypeSymbol Type, BoundExpression Operand, object? Constant, bool IsExplicit = false)
    : BoundExpression(Syntax, Type)
{
    public override object? ConstantValue => Constant;
}

public sealed record BoundAssignment(Node Syntax, BoundExpression Target, BoundExpression Value)
    : BoundExpression(Syntax, Target.Type);

internal sealed record BoundBitAssignment(Node Syntax, BoundBitSelection Target, BoundExpression Value)
    : BoundExpression(Syntax, Target.Type);

// The value read from the update target, not a second evaluation of that target.
internal sealed record BoundUpdateInput(Node Syntax, TypeSymbol Type) : BoundExpression(Syntax, Type);

internal sealed record BoundUpdate(Node Syntax, BoundExpression Target, BoundUpdateInput Input, BoundExpression Value,
    bool Postfix) : BoundExpression(Syntax, Target.Type);

internal sealed record BoundFlagUpdate(Node Syntax, BoundExpression Target, BinaryOperator Operator, BoundExpression Mask)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Void);

public sealed record BoundStringAppend(Node Syntax, BoundExpression Target, BoundExpression Value)
    : BoundExpression(Syntax, Target.Type);

public sealed record BoundArgument(BoundExpression Value, RefKind Mode, int SourceOrdinal)
{
    internal static IEnumerable<(BoundArgument Argument, int Parameter)> InSourceOrder(IEnumerable<BoundArgument> arguments) =>
        arguments.Select((argument, parameter) => (argument, parameter)).OrderBy(item => item.argument.SourceOrdinal);
}

// Resolve the value after signatures and constants have been bound, even if the call was bound earlier.
internal sealed record BoundDefaultArgument(Node Syntax, ParameterSymbol Parameter) : BoundExpression(Syntax, Parameter.Type)
{
    public override object? ConstantValue => Parameter.DefaultValue;
}

internal sealed record BoundDiscard(Node Syntax, TypeSymbol Type) : BoundExpression(Syntax, Type);

internal sealed record BoundOmittedCall(Node Syntax, TypeSymbol Type) : BoundExpression(Syntax, Type);

/// <summary>
/// Call of a Takt method or function. <see cref="Receiver"/>: null = method of <c>this</c> or a function;
/// otherwise the instance. <see cref="IsInterfaceCall"/>: dispatched at run time through an interface reference.
/// </summary>
public sealed record BoundCall(Node Syntax, TypeSymbol Type, BoundExpression? Receiver, CallableSymbol Callee, ImmutableArray<BoundArgument> Arguments)
    : BoundExpression(Syntax, Type)
{
    public bool IsInterfaceCall => Callee is MethodSymbol { IsInterfaceMethod: true };
}

internal sealed record BoundArrayCall(Node Syntax, BoundExpression Collection, MethodSymbol Method, ImmutableArray<BoundArgument> Arguments)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Void);

internal enum ArrayAggregate { Any, All, None, Count, Sum, Min, Max, Average }

internal sealed record BoundArrayAggregate(
    Node Syntax, TypeSymbol Type, ArrayAggregate Operator, BoundExpression Collection,
    LocalSymbol Element, BoundExpression Projection, ImmutableArray<BoundCall> ProjectedCalls, BoundExpression? EmptyFallback)
    : BoundExpression(Syntax, Type);

/// <summary>
/// A13/A14: a reference to an array used as one reference to an interface. <see cref="BoundExpression.Type"/> is the
/// generated adapter; the adapter has no storage of its own, its <c>this</c> is the storage of <see cref="Items"/>.
/// </summary>
internal sealed record BoundGroupAdapter(Node Syntax, ComponentTypeSymbol Adapter, BoundExpression Items)
    : BoundExpression(Syntax, Adapter);

internal sealed record BoundArrayMembership(
    Node Syntax, BoundExpression Collection, LocalSymbol Element, BoundBinary Comparison)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Bool);

/// <summary><c>timer(IN: x, PT: 500ms)</c> – assigns the inputs, then calls the FB body.</summary>
public sealed record BoundIecFbCall(Node Syntax, BoundExpression Instance, ImmutableArray<(IecFbMemberSymbol Input, BoundExpression Value)> Inputs)
    : BoundExpression(Syntax, BuiltinTypeSymbol.Void);

/// <summary>Call of an IEC FUNCTION; <see cref="Arguments"/> are in declaration order of the inputs.</summary>
/// <summary>
/// Built-in string method returning a value (<see cref="Builtins.BuiltinMemberId"/>): positions start at 0 and
/// out-of-range arguments are limited to the text. The receiver and the arguments are evaluated once, left to right.
/// </summary>
internal sealed record BoundStringMethod(Node Syntax, TypeSymbol Type, Builtins.BuiltinMemberId Method, BoundExpression Receiver,
    ImmutableArray<BoundExpression> Arguments) : BoundExpression(Syntax, Type);

internal enum InterpolationFormat
{
    Default,
    /// <summary><c>F0</c>…<c>F9</c> of a real value.</summary>
    Fixed,
    /// <summary><c>D1</c>…<c>D9</c>: an integer padded with zeros.</summary>
    Digits,
}

/// <summary>Static text, or a value with its format.</summary>
internal sealed record BoundInterpolationPart(object? Text, BoundExpression? Value, InterpolationFormat Format, int Digits);

/// <summary>
/// An interpolated string or JSON template with values known at run time only. A JSON result longer than
/// <paramref name="Limit"/> bytes is replaced by an empty string, so that a partial message cannot be sent.
/// </summary>
internal sealed record BoundInterpolation(Node Syntax, TypeSymbol Type, ImmutableArray<BoundInterpolationPart> Parts,
    bool IsJson, int Limit) : BoundExpression(Syntax, Type);

/// <summary>IEC string function (LEN, LEFT, …, D-050); <see cref="Function"/> in upper case.</summary>
public sealed record BoundStringCall(Node Syntax, TypeSymbol Type, string Function, ImmutableArray<BoundExpression> Arguments)
    : BoundExpression(Syntax, Type);

public sealed record BoundIecFunctionCall(Node Syntax, TypeSymbol Type, IecFunctionSymbol Function, ImmutableArray<BoundArgument> Arguments)
    : BoundExpression(Syntax, Type);

// --- Statements -----------------------------------------------------------------

public abstract record BoundStatement(Node Syntax) : BoundNode(Syntax);

public sealed record BoundBlock(Node Syntax, ImmutableArray<BoundStatement> Statements) : BoundStatement(Syntax);

/// <summary>Local variable. For a <c>ref</c> local, <see cref="Initializer"/> is the reference target.</summary>
/// <param name="ArrayInitializer">Constant elements of a local array (<c>int[4] w = [1, 2, 3, 4];</c>, D-036).</param>
public sealed record BoundLocalDeclaration(Node Syntax, LocalSymbol Local, BoundExpression? Initializer,
    BoundArrayInitializer? ArrayInitializer = null) : BoundStatement(Syntax);

public sealed record BoundExpressionStatement(Node Syntax, BoundExpression Expression) : BoundStatement(Syntax);

/// <summary>L53: the addresses of all targets, then all values, then the stores in the order of the targets.</summary>
internal sealed record BoundMultiAssignment(Node Syntax, ImmutableArray<BoundAssignment> Assignments) : BoundStatement(Syntax);

/// <summary>Capture the targets, evaluate one shared value, then write the targets in reverse order.</summary>
internal sealed record BoundChainedAssignment(Node Syntax, ImmutableArray<BoundExpression> Targets, BoundExpression Value)
    : BoundStatement(Syntax);

internal sealed record BoundEmit(Node Syntax, EventSymbol Event, ImmutableArray<BoundArgument> Arguments)
    : BoundExpression(Syntax, Event.ReturnType);

public sealed record BoundIf(Node Syntax, BoundExpression Condition, BoundStatement Then, BoundStatement? Else) : BoundStatement(Syntax);

public sealed record BoundWhile(Node Syntax, BoundExpression Condition, BoundStatement Body) : BoundStatement(Syntax);

public sealed record BoundDoWhile(Node Syntax, BoundStatement Body, BoundExpression Condition) : BoundStatement(Syntax);

internal sealed record BoundSwitch(Node Syntax, BoundExpression Selector, ImmutableArray<BoundSwitchSection> Sections)
    : BoundStatement(Syntax);

internal sealed record BoundSwitchSection(
    ImmutableArray<BoundExpression> Cases, bool HasDefault, BoundBlock Body, bool FallsToNext);

public sealed record BoundOnce(Node Syntax, BoundStatement Body, int Slot) : BoundStatement(Syntax);

public sealed record BoundFor(Node Syntax, ImmutableArray<BoundStatement> Initializers, BoundExpression? Condition, ImmutableArray<BoundExpression> Iterators, BoundStatement Body)
    : BoundStatement(Syntax);

/// <summary><c>foreach</c> over an array; for reference arrays the variable is a reference to each element target.</summary>
public sealed record BoundForeach(Node Syntax, LocalSymbol Variable, BoundExpression Collection, BoundStatement Body) : BoundStatement(Syntax);

public sealed record BoundReturn(Node Syntax, BoundExpression? Value) : BoundStatement(Syntax);

public sealed record BoundBreak(Node Syntax) : BoundStatement(Syntax);

public sealed record BoundContinue(Node Syntax) : BoundStatement(Syntax);

// --- Static initializers (executed once before the first cycle, D-013) -----------

public abstract record BoundInitializer(Node Syntax) : BoundNode(Syntax);

/// <summary>Constant initial value of a data member/global.</summary>
public sealed record BoundValueInitializer(Node Syntax, BoundExpression Value) : BoundInitializer(Syntax);

/// <summary>Binding of a reference (port, reference array element) to a static target.</summary>
public sealed record BoundReferenceInitializer(Node Syntax, BoundExpression Target) : BoundInitializer(Syntax);

internal sealed record BoundComputedInput(Node Syntax, MethodSymbol Getter) : BoundInitializer(Syntax);

/// <summary><c>{ member = …, … }</c> for a component instance.</summary>
public sealed record BoundObjectInitializer(Node Syntax, ImmutableArray<BoundMemberInitializer> Members) : BoundInitializer(Syntax);

public sealed record BoundMemberInitializer(Node Syntax, VariableSymbol Member, BoundInitializer Value) : BoundNode(Syntax);

/// <summary><c>[a, b, c]</c></summary>
public sealed record BoundArrayInitializer(Node Syntax, ImmutableArray<BoundInitializer> Elements) : BoundInitializer(Syntax);

/// <summary>Constant value of a struct (D-049): <c>{ field = value, … }</c>; fields not named keep their default.</summary>
public sealed record BoundStructInitializer(Node Syntax, ImmutableArray<BoundStructFieldInitializer> Fields) : BoundInitializer(Syntax);

public sealed record BoundStructFieldInitializer(Node Syntax, StructFieldSymbol Field, BoundInitializer Value) : BoundNode(Syntax);
