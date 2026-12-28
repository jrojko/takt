using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

/// <summary>
/// Conversion and operator typing rules (design decision D-016).
/// Implicit conversions never lose information: byte → ushort/short/uint/int/float, sbyte → short/int/float (D-044),
/// short → int/float, ushort → int/uint/float. Mixed signed/unsigned 32-bit arithmetic has no common type.
/// D-053: every integer and float widen to double (all of them are exact in 64-bit IEEE 754).
/// Explicit conversions <c>T(x)</c> (D-045) are in <see cref="CanConvertExplicit"/>.
/// Integer constants convert to any integer type that holds them, or to float if exactly representable.
/// </summary>
public static class TypeRules
{
    private static readonly Dictionary<BuiltinKind, BuiltinKind[]> Widening = new()
    {
        // D-048: unsigned integers widen to bit strings at least as wide; bit strings to numbers only explicitly.
        [BuiltinKind.Byte] = [BuiltinKind.UShort, BuiltinKind.Short, BuiltinKind.UInt, BuiltinKind.Int, BuiltinKind.Float, BuiltinKind.Double, BuiltinKind.Word, BuiltinKind.DWord],
        [BuiltinKind.SByte] = [BuiltinKind.Short, BuiltinKind.Int, BuiltinKind.Float, BuiltinKind.Double],
        [BuiltinKind.Short] = [BuiltinKind.Int, BuiltinKind.Float, BuiltinKind.Double],
        [BuiltinKind.UShort] = [BuiltinKind.Int, BuiltinKind.UInt, BuiltinKind.Float, BuiltinKind.Double, BuiltinKind.Word, BuiltinKind.DWord],
        [BuiltinKind.Int] = [BuiltinKind.Double],
        [BuiltinKind.UInt] = [BuiltinKind.DWord, BuiltinKind.Double],
        [BuiltinKind.Float] = [BuiltinKind.Double],
        [BuiltinKind.Word] = [BuiltinKind.DWord],
        [BuiltinKind.Date] = [BuiltinKind.DateAndTime],   // D-047: same LREAL seconds, a date is its midnight
    };

    public static bool IsWidening(BuiltinTypeSymbol from, BuiltinTypeSymbol to) =>
        Widening.TryGetValue(from.Kind, out var targets) && targets.Contains(to.Kind);

    /// <summary>Can <paramref name="value"/> be converted to <paramref name="target"/> implicitly?</summary>
    public static bool CanConvert(BoundExpression value, TypeSymbol target)
    {
        var source = value.Type;
        if (source.IsError || target.IsError || source.IsSameType(target))
        {
            return true;
        }

        if (source is not B s || target is not B t)
        {
            return false;
        }

        if (IsWidening(s, t))
        {
            return true;
        }

        // Integer constants can adapt without loss. All supported integer values fit exactly in double.
        if (s.IsInteger && value.ConstantValue is long c)
        {
            if (t.IsIntegral)
            {
                var (min, max) = t.IntegerRange;
                return c >= min && c <= max;
            }

            if (t.Kind == BuiltinKind.Double) return true;   // every supported integer is exact in a double
            var rounded = (float)c;
            return t.Kind == BuiltinKind.Float && (double)rounded == c;
        }

        return false;
    }

    /// <summary>
    /// Explicit conversion <c>T(x)</c> (D-045): between all numeric types, between <c>time</c> and integers
    /// (milliseconds), and between an enum and integers (D-046). D-047: <c>tod</c> like <c>time</c> (milliseconds, also
    /// <c>tod</c> ↔ <c>time</c>); <c>date</c>/<c>dt</c> ↔ integers (seconds since 1970); <c>dt</c> → <c>date</c>, <c>tod</c>.
    /// Not from or to <c>bool</c>, not float ↔ time types, not between two different enums.
    /// </summary>
    public static bool CanConvertExplicit(TypeSymbol source, TypeSymbol target)
    {
        if (source.IsError || target.IsError || source.IsSameType(target)) return true;
        if (source is NominalScalarTypeSymbol nominalSource)
            return target is (B { IsNumeric: true } or B { IsBitString: true }) && CanConvertExplicit(nominalSource.Underlying, target);
        if (target is NominalScalarTypeSymbol nominalTarget)
            return source is (B { IsNumeric: true } or B { IsBitString: true }) && CanConvertExplicit(source, nominalTarget.Underlying);
        if (source is EnumTypeSymbol && target is EnumTypeSymbol) return false;
        if (source is EnumTypeSymbol && target is B { IsInteger: true }) return true;
        if (target is EnumTypeSymbol && source is B { IsInteger: true }) return true;
        if (source is not B s || target is not B t) return false;
        if (s.IsNumeric && t.IsNumeric) return true;
        if (s.IsIntegral && t.IsIntegral) return true;   // D-048: bit strings ↔ integers, word ↔ dword
        if (IsMilliseconds(s) && (t.IsInteger || IsMilliseconds(t))) return true;
        if (IsMilliseconds(t) && s.IsInteger) return true;
        if (s.IsCalendar && (t.IsInteger || t.IsCalendar)) return true;
        if (t.IsCalendar && s.IsInteger) return true;
        return s.Kind == BuiltinKind.DateAndTime && t.Kind == BuiltinKind.TimeOfDay;

        static bool IsMilliseconds(B b) => b.Kind is BuiltinKind.Time or BuiltinKind.TimeOfDay;
    }

    /// <summary>
    /// Value of the constant <paramref name="value"/> of type <paramref name="source"/> converted explicitly to
    /// <paramref name="target"/>, or null when it does not fit.
    /// REAL → integer truncates toward zero like <c>IFL</c>/<c>UFL</c> (verified on F2, tests/verify/Conversions);
    /// date/dt → integer rounds to the nearest second like <c>RNDD</c>; integer → date drops the part of the day (floor, like FLOD);
    /// dt → date keeps the day, dt → tod the milliseconds since midnight (D-047).
    /// </summary>
    public static object? ConvertConstantExplicit(object value, TypeSymbol source, TypeSymbol target)
    {
        var t = target.Representation;
        if (t is null) return null;
        if (source.Representation is { IsCalendar: true } && value is double seconds)
        {
            switch (t.Kind)
            {
                case BuiltinKind.Date:
                    return DayOf(seconds);
                case BuiltinKind.DateAndTime:
                    return seconds;
                case BuiltinKind.TimeOfDay:
                    return (long)Math.Round((seconds - DayOf(seconds)) * 1000.0, MidpointRounding.AwayFromZero) % 86_400_000;
                default:
                {
                    if (!t.IsInteger) return null;
                    var rounded = Math.Round(seconds, MidpointRounding.AwayFromZero);
                    return rounded >= t.IntegerRange.Min && rounded <= t.IntegerRange.Max ? (long)rounded : null;
                }
            }
        }

        switch (value)
        {
            case bool b when t.Kind == BuiltinKind.Bool:
                return b;
            case long v when t.Kind == BuiltinKind.Date:
                return v is >= int.MinValue and <= uint.MaxValue ? DayOf(v) : null;
            case long v when t.Kind == BuiltinKind.DateAndTime:
                return v is >= int.MinValue and <= uint.MaxValue ? (double)v : null;
            case long v when t.Kind == BuiltinKind.TimeOfDay:
                return v is >= int.MinValue and <= int.MaxValue ? v : null;
            case long v when t.Kind == BuiltinKind.Float:
                return (double)(float)v;
            case long v when t.Kind == BuiltinKind.Double:
                return (double)v;
            case long v when t.IsIntegral:
                return v >= t.IntegerRange.Min && v <= t.IntegerRange.Max ? v : null;
            case long v when t.Kind == BuiltinKind.Time:
                return v is >= int.MinValue and <= int.MaxValue ? v : null;
            case double d when t.Kind == BuiltinKind.Float:
                // double → float rounds to REAL (DFF); a value beyond the REAL range does not fit
                return !double.IsFinite(d) || float.IsFinite((float)d) ? (double)(float)d : null;
            case double d when t.Kind == BuiltinKind.Double:
                return d;
            case double d when t.IsInteger:
            {
                if (!double.IsFinite(d)) return null;
                var truncated = Math.Truncate(d);
                return truncated >= t.IntegerRange.Min && truncated <= t.IntegerRange.Max ? (long)truncated : null;
            }
            default:
                return null;
        }
    }

    public const double SecondsPerDay = 86_400.0;
    public const int EpochMondayOffset = 3; // 1970-01-01 was a Thursday.

    /// <summary>Midnight of the day that contains <paramref name="seconds"/> (seconds since 1970-01-01).</summary>
    public static double DayOf(double seconds) => Math.Floor(seconds / SecondsPerDay) * SecondsPerDay;

    /// <summary>Calendar shifting uses whole milliseconds in the LREAL stack format.</summary>
    public static double? CalendarShiftMilliseconds(object? value) => value switch
    {
        double seconds => Math.Round(seconds * 1_000.0, MidpointRounding.AwayFromZero),
        long milliseconds => milliseconds,
        _ => null,
    };

    /// <summary>
    /// Operand type of <c>&amp; | ^</c> and of <c>== !=</c> on bit strings (D-048): the common integer type of two integers,
    /// or the bit string both sides convert to (<c>word</c>/<c>dword</c>; unsigned integers widen, integer constants adapt).
    /// </summary>
    public static B? CommonBitwiseType(BoundExpression left, BoundExpression right)
    {
        if (left.Type is not B l || right.Type is not B r || !l.IsIntegral || !r.IsIntegral) return null;
        if (l.IsInteger && r.IsInteger) return CommonNumericType(left, right) as B;
        if (l == r) return l;
        if (left.ConstantValue is long && CanConvert(left, r)) return r;
        if (right.ConstantValue is long && CanConvert(right, l)) return l;
        if (IsWidening(l, r)) return r;
        if (IsWidening(r, l)) return l;
        // An integer constant beside a bit string is taken bit by bit in its width (w & ~0x00FF), see BitsOf.
        if (l.IsBitString && r.IsInteger && right.ConstantValue is long) return l;
        if (r.IsBitString && l.IsInteger && left.ConstantValue is long) return r;
        return null;
    }

    /// <summary>Value <paramref name="v"/> wrapped into the range of the integral type <paramref name="t"/> (two's complement).</summary>
    public static long Wrap(long v, B t)
    {
        var (min, max) = t.IntegerRange;
        var span = max - min + 1;
        var r = (v - min) % span;
        return (r < 0 ? r + span : r) + min;
    }

    /// <summary>Common type of two numeric operands (with constant adaptation), or null.</summary>
    public static B? CommonNumericType(BoundExpression left, BoundExpression right)
    {
        if (left.Type is not B l || right.Type is not B r || !l.IsNumeric || !r.IsNumeric)
        {
            return null;
        }

        if (l == r) return l;

        // If both constants fit either integer type, choose independently of operand
        // order. Prefer width, then signedness for equally wide types.
        if (l.IsInteger && r.IsInteger && left.ConstantValue is long && right.ConstantValue is long
            && CanConvert(left, r) && CanConvert(right, l))
            return l.Size == r.Size ? (l.IsSigned ? l : r) : (l.Size > r.Size ? l : r);

        // A constant adapts to the other operand's type if it fits (e.g. short + 1 → short).
        if (left.ConstantValue is long && CanConvert(left, r)) return r;
        if (right.ConstantValue is long && CanConvert(right, l)) return l;

        if (IsWidening(l, r)) return r;
        if (IsWidening(r, l)) return l;
        return null;
    }

    public static string OperatorText(BinaryOperator op) => op switch
    {
        BinaryOperator.LogicalOr => "||",
        BinaryOperator.LogicalAnd => "&&",
        BinaryOperator.Equal => "==",
        BinaryOperator.NotEqual => "!=",
        BinaryOperator.Less => "<",
        BinaryOperator.LessOrEqual => "<=",
        BinaryOperator.Greater => ">",
        BinaryOperator.GreaterOrEqual => ">=",
        BinaryOperator.Add => "+",
        BinaryOperator.Subtract => "-",
        BinaryOperator.Multiply => "*",
        BinaryOperator.Divide => "/",
        BinaryOperator.Remainder => "%",
        BinaryOperator.BitwiseAnd => "&",
        BinaryOperator.BitwiseOr => "|",
        BinaryOperator.BitwiseXor => "^",
        BinaryOperator.ShiftLeft => "<<",
        BinaryOperator.ShiftRight => ">>",
        _ => op.ToString(),
    };

    public static string OperatorText(UnaryOperator op) => op switch
    {
        UnaryOperator.Not => "!",
        UnaryOperator.Plus => "+",
        UnaryOperator.Minus => "-",
        UnaryOperator.BitwiseNot => "~",
        _ => "&",
    };

    /// <summary>Does the constant fit into the type? (integers: range, others: always)</summary>
    public static bool FitsConstant(object value, TypeSymbol type) => (value, type) switch
    {
        (_, NominalScalarTypeSymbol nominal) => FitsConstant(value, nominal.Underlying),
        (long v, B { IsIntegral: true } b) => v >= b.IntegerRange.Min && v <= b.IntegerRange.Max,
        (long v, B { Kind: BuiltinKind.Time or BuiltinKind.TimeOfDay }) => v is >= int.MinValue and <= int.MaxValue,
        _ => true,
    };

    // T05: constants of the day number to civil date algorithm (years starting in March, 400-year eras).
    public const int CivilEpochShift = 719468; // days from 0000-03-01 to 1970-01-01
    public const int DaysPerEra = 146097;

    /// <summary>
    /// D-081: constant value of <c>date</c>, <c>tod</c> or <c>dt</c> composed from valid parts: a <c>tod</c> in milliseconds,
    /// the others in seconds since 1970-01-01. The parts are year, month, day and/or hour, minute, second, millisecond.
    /// </summary>
    internal static object CalendarFromParts(BuiltinKind kind, long[] parts)
    {
        var clock = kind == BuiltinKind.Date ? 0 : Clock(kind == BuiltinKind.TimeOfDay ? 0 : 3);
        if (kind == BuiltinKind.TimeOfDay) return clock;
        var days = new DateOnly((int)parts[0], (int)parts[1], (int)parts[2]).DayNumber - new DateOnly(1970, 1, 1).DayNumber;
        // like a dt literal and like the run-time sum date + time: the nearest LREAL of the whole milliseconds
        return (days * (long)SecondsPerDay * 1000 + clock) / 1000.0;

        long Clock(int at) => ((parts[at] * 60 + parts[at + 1]) * 60 + parts[at + 2]) * 1000 + parts[at + 3];
    }

    /// <summary>
    /// T05: year, month and day of a day number counted from 1970-01-01 (proleptic Gregorian calendar, days after
    /// 0000-03-01). The same integer operations are generated for run-time values (FunctionLowering).
    /// </summary>
    internal static long CalendarPartOfDay(long day, CalendarPart part)
    {
        var shifted = day + CivilEpochShift;
        var era = shifted / DaysPerEra;
        var dayOfEra = shifted - era * DaysPerEra;
        var yearOfEra = (dayOfEra - dayOfEra / 1460 + dayOfEra / 36524 - dayOfEra / 146096) / 365;
        var dayOfYear = dayOfEra - (365 * yearOfEra + yearOfEra / 4 - yearOfEra / 100); // from March 1st
        var marchMonth = (5 * dayOfYear + 2) / 153;
        return part switch
        {
            CalendarPart.Year => yearOfEra + era * 400 + marchMonth / 10,
            CalendarPart.Month => (marchMonth + 2) % 12 + 1,
            _ => dayOfYear - (153 * marchMonth + 2) / 5 + 1,
        };
    }

    /// <summary>Converts a constant to the representation of the target type.</summary>
    public static object ConvertConstant(object value, TypeSymbol target) => (value, target) switch
    {
        (long v, B { Kind: BuiltinKind.Float }) => (double)(float)v,
        (long v, B { Kind: BuiltinKind.Double }) => (double)v,
        _ => value,
    };
}
