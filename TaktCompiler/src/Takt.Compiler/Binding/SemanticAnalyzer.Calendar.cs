using System.Collections.Immutable;
using System.Globalization;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Diagnostics;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    private static readonly (string Name, int Min, int Max)[] DateParts = [("year", 1, 9999), ("month", 1, 12), ("day", 1, 31)];
    private static readonly (string Name, int Min, int Max)[] ClockParts =
        [("hour", 0, 23), ("minute", 0, 59), ("second", 0, 59), ("millisecond", 0, 999)];

    /// <summary>
    /// D-081: <c>date(y, m, d)</c>, <c>tod(h, m, s[, ms])</c>, <c>dt(y, m, d, h, m, s[, ms])</c>; one argument stays the
    /// conversion of D-047. Constant parts must be valid (TK0010 like in a literal) and constant calls are folded; at run
    /// time the call goes to <c>CalendarRuntime.takt</c>, which gives the zero value for invalid parts.
    /// </summary>
    private BoundExpression BindCalendarFromParts(CallExpression call, B target)
    {
        var (least, most, forms) = target.Kind switch
        {
            BuiltinKind.Date => (3, 3, "three (year, month, day)"),
            BuiltinKind.TimeOfDay => (3, 4, "three or four (hour, minute, second[, millisecond])"),
            _ => (6, 7, "six or seven (year, month, day, hour, minute, second[, millisecond])"),
        };
        var count = call.Arguments.Length;
        if (count < least || count > most || call.Arguments.Any(a => a.Kind != ArgumentKind.Positional))
        {
            Error(CalendarArguments, call.Span, target.DisplayName, forms);
            foreach (var a in call.Arguments) BindValue(a.Value);
            return new BoundError(call);
        }

        (string Name, int Min, int Max)[] expected = target.Kind switch
        {
            BuiltinKind.Date => DateParts,
            BuiltinKind.TimeOfDay => ClockParts,
            _ => [.. DateParts, .. ClockParts],
        };
        var values = new List<BoundExpression>(expected.Length);
        var constants = new long?[expected.Length];
        var failed = false;
        for (var i = 0; i < count; i++)
        {
            var syntax = call.Arguments[i].Value;
            var value = BindValue(syntax);
            if (!value.Type.IsError) value = Convert(value, B.Int, syntax);
            failed |= value.Type.IsError || !value.Type.IsSameType(B.Int);
            values.Add(value);
            constants[i] = value.ConstantValue as long?;
        }

        if (failed) return new BoundError(call);
        for (var i = count; i < expected.Length; i++)
        {
            values.Add(new BoundLiteral(call, B.Int, 0L));
            constants[i] = 0;
        }

        for (var i = 0; i < count; i++)
        {
            if (constants[i] is not { } c || c >= expected[i].Min && c <= expected[i].Max) continue;
            return InvalidParts(call, target, constants, count,
                $"the {expected[i].Name} must lie between {expected[i].Min} and {expected[i].Max}");
        }

        // month and day together are decided without the year (29 February needs the year)
        if (target.Kind != BuiltinKind.TimeOfDay && constants[1] is { } month && constants[2] is { } day)
        {
            if (day > DateTime.DaysInMonth(constants[0] is { } year ? (int)year : 2000, (int)month))
                return InvalidParts(call, target, constants, count, "no such calendar date");
        }

        if (constants.All(c => c.HasValue))
            return new BoundLiteral(call, target, TypeRules.CalendarFromParts(target.Kind, constants.Select(c => c!.Value).ToArray()));

        var name = target.Kind switch
        {
            BuiltinKind.Date => CalendarRuntime.DateFunction,
            BuiltinKind.TimeOfDay => CalendarRuntime.TodFunction,
            _ => CalendarRuntime.DtFunction,
        };
        var function = _c.Functions.FirstOrDefault(f => f.Name == name && f.Context.Runtime == RuntimeKind.Calendar);
        if (function is null)
        {
            Error(NotSupported, call.Span, $"'{target.DisplayName}' composed from run-time values here");
            return new BoundError(call);
        }

        RecordEdge(function, call); // the function counts in the call depth of the caller
        var arguments = values.Select((value, i) => new BoundArgument(value, RefKind.None, i)).ToImmutableArray();
        return new BoundCall(call, target, null, function, arguments);
    }

    private BoundError InvalidParts(CallExpression call, B target, long?[] constants, int written, string reason)
    {
        var parts = constants.Take(written).Select(c => c?.ToString(CultureInfo.InvariantCulture) ?? "…");
        Error(SyntaxErrors.InvalidDateTime, call.Span, $"{target.DisplayName}({string.Join(", ", parts)})", reason);
        return new BoundError(call);
    }
}
