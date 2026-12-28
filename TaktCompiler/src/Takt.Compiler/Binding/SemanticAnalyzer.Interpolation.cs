using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Takt.Compiler.Builtins;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    private const int MaxFormatDigits = 9;

    private BoundExpression BindInterpolation(InterpolatedStringExpression syntax)
    {
        var json = syntax.Kind == InterpolationKind.Json;
        var parts = ImmutableArray.CreateBuilder<BoundInterpolationPart>();
        var encoding = json ? null : syntax.EncodingPrefix ?? _c.Options.StringLiteralEncoding;
        if (encoding is not null && LiteralEncoding.Resolve(encoding) is null)
        {
            Error(StringLiteralEncoding, syntax.Span, $"uses unsupported encoding '{encoding}'");
            return new BoundError(syntax);
        }
        var ok = true;
        foreach (var part in syntax.Parts)
        {
            if (part is InterpolationText text)
            {
                var encoded = EncodeLiteralText(text.Value, encoding, text.Span);
                if (encoded is null) ok = false;
                else parts.Add(new BoundInterpolationPart(encoded, null, InterpolationFormat.Default, 0));
                continue;
            }

            var hole = (InterpolationHole)part;
            var value = BindValue(hole.Value);
            if (value.Type.IsError || BindHoleFormat(hole, value, json) is not var (format, digits))
            {
                ok = false;
                continue;
            }

            parts.Add(new BoundInterpolationPart(null, value, format, digits));
        }

        if (!ok) return new BoundError(syntax);
        var tracked = parts.Any(p => p.Value?.Type is StringTypeSymbol { IsTracked: true });
        var type = tracked ? new StringTypeSymbol(StringTypeSymbol.MaxCapacity, tracked: true) : StringTypeSymbol.Expression;
        if (FoldInterpolation(parts, json) is { } constant)
        {
            var length = ByteString.LengthOf(constant)!.Value;
            if (length <= StringTypeSymbol.MaxCapacity) return new BoundLiteral(syntax, StringTypeSymbol.Expression, constant);
            if (json)
            {
                Error(ConstantJsonTooLong, syntax.Span, length, StringTypeSymbol.MaxCapacity);
                return new BoundError(syntax);
            }
            if (constant is ByteString)
            {
                Error(StringLiteralEncoding, syntax.Span, "interpolation is longer than 255 bytes");
                return new BoundError(syntax);
            }
        }

        var result = new BoundInterpolation(syntax, type, parts.ToImmutable(), json, StringTypeSymbol.MaxCapacity);
        return tracked ? TrackStringExpression(result) : result;
    }

    private (InterpolationFormat Format, int Digits)? BindHoleFormat(InterpolationHole hole, BoundExpression value, bool json)
    {
        var type = value.Type;
        var representation = (type as EnumTypeSymbol)?.Underlying ?? type as B;
        var isString = BuiltinMembers.IsString(type);
        if (!isString && (representation is null || StringConversion.Code(representation) is null))
        {
            Error(InterpolationType, hole.Value.Span, type.DisplayName);
            return null;
        }

        var integer = !isString && representation is { IsInteger: true };
        var real = !isString && representation is { IsReal: true };
        if (hole.Format is null)
        {
            if (json && !(isString || integer || representation == B.Bool))
            {
                Error(JsonHoleType, hole.Value.Span, type.DisplayName, real ? " without a format F0..F9" : "");
                return null;
            }
            return (InterpolationFormat.Default, 0);
        }

        var letter = hole.Format[0];
        if (int.TryParse(hole.Format.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var digits)
            && digits <= MaxFormatDigits)
        {
            if (letter == 'F' && real) return (InterpolationFormat.Fixed, digits);
            // leading zeros are not valid JSON numbers
            if (letter == 'D' && integer && digits > 0 && type is not EnumTypeSymbol && !json)
                return (InterpolationFormat.Digits, digits);
        }

        Error(InterpolationFormatInvalid, hole.FormatSpan, hole.Format, type.DisplayName);
        return null;
    }

    /// <summary>The text of a template whose values are constants, or null. Real values are formatted at run time.</summary>
    private static object? FoldInterpolation(IEnumerable<BoundInterpolationPart> parts, bool json)
    {
        var preserveBytes = parts.Any(p => p.Text is ByteString || p.Value?.ConstantValue is ByteString);
        var result = new StringBuilder();
        foreach (var part in parts)
        {
            if (part.Text is { } text)
            {
                result.Append(preserveBytes ? ByteString.AsBytes(text) : (string)text);
                continue;
            }

            switch (part.Value!.ConstantValue)
            {
                case object value when ByteString.AsBytes(value) is { } bytes:
                    var textValue = preserveBytes ? bytes : (string)value;
                    result.Append(json ? JsonText.Quote(textValue) : textValue);
                    break;
                case bool b:
                    result.Append(b ? "true" : "false");
                    break;
                case long n when part.Format == InterpolationFormat.Digits:
                    if (n < 0) result.Append('-');
                    result.Append(Math.Abs(n).ToString(CultureInfo.InvariantCulture).PadLeft(part.Digits, '0'));
                    break;
                case long n when part.Value.Type is not B { IsCalendar: true } and not B { Kind: BuiltinKind.Time or BuiltinKind.TimeOfDay }:
                    result.Append(n.ToString(CultureInfo.InvariantCulture));
                    break;
                default:
                    return null;
            }
        }

        return preserveBytes ? new ByteString(result.ToString()) : result.ToString();
    }

    // --- static length analysis (X13) --------------------------------------------------------------

    /// <summary>Fewest and, when known, most bytes the text can have.</summary>
    private static (int Minimum, int? Maximum) InterpolationLength(BoundInterpolation template)
    {
        var minimum = 0;
        int? maximum = 0;
        foreach (var part in template.Parts)
        {
            var (low, high) = part.Text is { } text
                ? (ByteString.LengthOf(text)!.Value, ByteString.LengthOf(text))
                : HoleLength(part, template.IsJson);
            minimum += low;
            maximum += high;
        }

        return (minimum, maximum);
    }

    private static (int Minimum, int? Maximum) HoleLength(BoundInterpolationPart part, bool json)
    {
        var type = part.Value!.Type;
        if (BuiltinMembers.IsString(type))
        {
            var capacity = type is StringTypeSymbol s ? s.Capacity : StringTypeSymbol.DefaultCapacity;
            capacity = ByteString.LengthOf(part.Value.ConstantValue) ?? capacity;
            // a control character takes six bytes as \u00XX
            return json ? (2, 2 + 6 * capacity) : (0, capacity);
        }

        var representation = (type as EnumTypeSymbol)?.Underlying ?? (B)type;
        if (representation == B.Bool) return (4, 5);
        // out of range a fixed value is "null" in JSON and the default conversion elsewhere
        if (part.Format == InterpolationFormat.Fixed)
            return (1, json ? 11 + (part.Digits > 0 ? part.Digits + 1 : 0) : null);
        if (!representation.IsInteger) return (1, null);
        // TaktFuzz N-002: an arithmetic intermediate of a narrow type is 32-bit (D-030) and prints in full, as in lowering
        if (representation.Size < 4 && part.Value is BoundBinary
            {
                Constant: null,
                Operator: BinaryOperator.Add or BinaryOperator.Subtract or BinaryOperator.Multiply
                    or BinaryOperator.Divide or BinaryOperator.Remainder,
            })
            representation = B.Int;
        var (min, max) = representation.IntegerRange;
        var widest = Math.Max(min.ToString(CultureInfo.InvariantCulture).Length, max.ToString(CultureInfo.InvariantCulture).Length);
        if (part.Format != InterpolationFormat.Digits) return (1, widest);
        var signed = min < 0 ? 1 : 0;
        return (part.Digits, signed + Math.Max(part.Digits, widest - signed));
    }

    /// <summary>
    /// Applies the capacity of a destination to the templates of a value: reports texts which cannot fit, and records for
    /// JSON the limit above which the whole message is replaced by an empty string.
    /// </summary>
    private BoundExpression FitTemplate(BoundExpression value, StringTypeSymbol target) => value switch
    {
        BoundInterpolation template => FitInterpolation(template, target),
        BoundConditional conditional => conditional with
        {
            WhenTrue = FitTemplate(conditional.WhenTrue, target),
            WhenFalse = FitTemplate(conditional.WhenFalse, target),
        },
        BoundSwitchExpression selection => selection with
        {
            Arms = [.. selection.Arms.Select(arm => arm with { Value = FitTemplate(arm.Value, target) })],
        },
        BoundLiteral { Syntax: InterpolatedStringExpression { Kind: InterpolationKind.Json } } literal
            when ByteString.LengthOf(literal.Value) > target.Capacity => Report(literal, target, ByteString.LengthOf(literal.Value)!.Value),
        { ConstantValue: ByteString bytes } when bytes.Bytes.Length > target.Capacity
            => StringBytesTooLong(value, bytes.Bytes.Length, target.Capacity),
        _ => value,
    };

    private BoundExpression StringBytesTooLong(BoundExpression value, int length, int capacity)
    {
        Error(StringLiteralEncoding, value.Syntax.Span, $"needs {length} bytes but the destination holds only {capacity}");
        return new BoundError(value.Syntax);
    }

    private BoundExpression Report(BoundLiteral literal, StringTypeSymbol target, int length)
    {
        Error(ConstantJsonTooLong, literal.Syntax.Span, length, target.Capacity);
        return new BoundError(literal.Syntax);
    }

    private BoundExpression FitInterpolation(BoundInterpolation template, StringTypeSymbol target)
    {
        var (minimum, maximum) = InterpolationLength(template);
        // a tracked destination detects the loss at run time
        if (!target.IsTracked)
        {
            if (template.IsJson && (maximum is not { } bound || bound > target.Capacity))
                Error(JsonMayNotFit, template.Syntax.Span, maximum ?? minimum, target.Capacity);
            else if (!template.IsJson && minimum > target.Capacity)
                Error(InterpolationCut, template.Syntax.Span, minimum, target.Capacity);
        }

        return template.IsJson ? template with { Limit = Math.Min(template.Limit, target.Capacity) } : template;
    }
}

/// <summary>JSON string escaping of ASCII punctuation and controls; the run-time code in the IR follows the same rules.</summary>
internal static class JsonText
{
    public static string Quote(string text)
    {
        var result = new StringBuilder("\"");
        foreach (var c in text)
        {
            result.Append(c switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' => "\\u00" + ((int)c).ToString("X2", CultureInfo.InvariantCulture),
                _ => c.ToString(),
            });
        }

        return result.Append('"').ToString();
    }
}
