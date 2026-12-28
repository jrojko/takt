using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Takt.Compiler.Binding;
using Takt.Compiler.Builtins;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.IR;

internal sealed partial class FunctionLowering
{
    /// <summary>
    /// A template becomes the parts of one concatenation: constants, string places and conversions which write straight into
    /// the destination (X10). The values are evaluated once from left to right.
    /// </summary>
    private IrExpr LowerInterpolation(BoundInterpolation template)
    {
        var tracked = template.Type is StringTypeSymbol { IsTracked: true };
        var parts = new List<IrExpr>();
        var overflows = new List<IrExpr>();
        foreach (var part in template.Parts)
        {
            if (part.Text is { } text)
            {
                parts.Add(new IrConst(new IrStringType(Math.Max(1, ByteString.LengthOf(text)!.Value)), text));
                continue;
            }

            var before = _body.Count;
            var piece = LowerHole(part, template.IsJson, overflows);
            if (NeedsShortCircuit(part.Value!))
            {
                // the later value may change a string read by an earlier part
                for (var i = 0; i < parts.Count; i++)
                {
                    if (parts[i] is not IrLoad) continue;
                    var count = _body.Count;
                    parts[i] = CaptureValue(parts[i], before);
                    before += _body.Count - count;
                }
            }

            parts.Add(piece);
        }

        if (parts.Count == 0) return new IrConst(new IrStringType(1), "");
        if (!template.IsJson && !tracked)
            return new IrStringConcat([.. parts.Select((part, i) => i == 0 ? part : AfterOtherText(part))], Direct: true);

        // the loss flag is computed from the lengths of the parts, which therefore have to exist
        var stored = parts.Select(Materialize).ToImmutableArray();
        if (!template.IsJson) return new IrStringConcat(stored, IsTracked: true);

        var message = StringTemp(Math.Min(StringTypeSymbol.MaxCapacity, stored.Sum(Capacity)), tracked: true);
        _body.Add(new IrAssign(message, new IrStringConcat(stored, IsTracked: true)));
        var longest = stored.Sum(Capacity);
        // TaktFuzz N-017: the capacity of a quoted text stops at 255, so a sum of exactly 255 does not prove that it fits
        if (longest > template.Limit || longest == StringTypeSymbol.MaxCapacity && overflows.Count > 0)
        {
            IrExpr total = stored.Select(TextLength).Aggregate((left, right) => new IrBinary(IrBinaryOp.Add, left, right, IrTypes.Int));
            IrExpr lost = new IrBinary(IrBinaryOp.Gt, total, Int(template.Limit), IrTypes.Bool);
            foreach (var overflow in overflows) lost = new IrBinary(IrBinaryOp.Or, lost, overflow, IrTypes.Bool);
            EmptyWhen(message, lost);
        }

        return new IrLoad(message);
    }

    /// <summary>A partial JSON text is never produced: the whole value is dropped and marked as lost.</summary>
    private void EmptyWhen(IrLocalPlace message, IrExpr condition)
    {
        var keep = NewLabel();
        _body.Add(new IrJumpIfFalse(condition, keep));
        _body.Add(new IrAssign(message, new IrConst(new IrStringType(1), "")));
        SetTruncated(message);
        _body.Add(new IrLabel(keep));
    }

    private void SetTruncated(IrPlace tracked) =>
        _body.Add(new IrAssign(new IrDerefPlace(PointerTo(tracked), new IrScalarType(IrScalar.Byte)), new IrConst(IrTypes.UInt, 1L)));

    /// <summary>A string part which can be addressed: a constant, a place, or a temporary built here.</summary>
    private IrExpr Materialize(IrExpr part)
    {
        if (part is IrConst or IrLoad) return part;
        var temp = StringTemp(Capacity(part), part.Type is IrStringType { IsTracked: true });
        _body.Add(new IrAssign(temp, part));
        return new IrLoad(temp);
    }

    /// <summary>
    /// A conversion (SCNV) may write directly only as the first part of a destination: after other text it writes from
    /// the start of the destination again. A later conversion is built in a temporary and appended (SCON).
    /// </summary>
    private IrExpr AfterOtherText(IrExpr part) => part is IrConvert ? Materialize(part) : part;

    private IrExpr LowerHole(BoundInterpolationPart part, bool json, List<IrExpr> overflows)
    {
        var value = part.Value!;
        if (BuiltinMembers.IsString(value.Type))
        {
            var text = StringOperand(value, captureAddress: true);
            if (!json) return text;
            var (quoted, overflow) = WithScratch(() => LowerJsonString(text), result => [result.Quoted]);
            if (overflow is not null) overflows.Add(overflow);
            return quoted;
        }

        var raw = Expr(value);
        if (value.Type == B.Bool)
        {
            if (raw is IrConst { Value: bool known }) return Text(known ? "true" : "false");
            var condition = CaptureValue(raw);
            var result = StringTemp(5);
            var done = NewLabel();
            _body.Add(new IrAssign(result, Text("false")));
            _body.Add(new IrJumpIfFalse(condition, done));
            _body.Add(new IrAssign(result, Text("true")));
            _body.Add(new IrLabel(done));
            return new IrLoad(result);
        }

        // TaktFuzz N-002: an arithmetic intermediate of a narrow type is 32-bit (D-030) and prints as DINT, so its text
        // needs the width of int, not of its type ((3 * u) for ushort u = 65385 is 196155)
        var textType = raw.Type is IrScalarType { IsNarrowInteger: true } && MayLeaveRange(raw)
            ? B.Int
            : (value.Type as EnumTypeSymbol)?.Underlying ?? (B)value.Type;
        var scalar = CaptureValue(raw);
        return part.Format switch
        {
            InterpolationFormat.Fixed => WithScratch(() => LowerFixed(scalar, part.Digits, json), result => [result]),
            InterpolationFormat.Digits => WithScratch(() => LowerPadded(scalar, part.Digits), result => [result]),
            _ => Converted(scalar, TextCapacity(textType)),
        };
    }

    private readonly List<IrLocalPlace> _scratch = [];
    private readonly HashSet<IrLocalPlace> _scratchInUse = [];

    /// <summary>
    /// Runs a lowering whose intermediate values are not read after it, and releases them for reuse: a frame is on the
    /// system stack, which is small on the K series (D-050). The string result and <see cref="Temp"/> values stay.
    /// </summary>
    private T WithScratch<T>(Func<T> lowering, Func<T, IEnumerable<IrExpr>> results)
    {
        var strings = _stringTempsInUse.ToHashSet();
        var scalars = _scratchInUse.ToHashSet();
        var value = lowering();
        var kept = results(value).OfType<IrLoad>().Select(load => load.Place).OfType<IrLocalPlace>().Select(place => place.Name).ToHashSet();
        foreach (var slot in _stringTempsInUse.Where(slot => !strings.Contains(slot) && !kept.Contains(_locals[slot].Name)))
            _stringReleasedAt[slot] = _body.Count;
        _stringTempsInUse.RemoveWhere(slot => !strings.Contains(slot) && !kept.Contains(_locals[slot].Name));
        _scratchInUse.RemoveWhere(place => !scalars.Contains(place));
        return value;
    }

    private IrLocalPlace Scratch(IrType type, IrExpr value)
    {
        var place = _scratch.FirstOrDefault(slot => slot.Type == type && !_scratchInUse.Contains(slot));
        if (place is null) _scratch.Add(place = Temp(type));
        _scratchInUse.Add(place);
        _body.Add(new IrAssign(place, value));
        return place;
    }

    private static IrConst Text(string value) => new(new IrStringType(Math.Max(1, value.Length)), value);

    private static IrConst Real(double value) => new(IrTypes.Double, value);

    private static IrConst Unsigned(long value) => new(IrTypes.UInt, value);

    private static IrConvert Converted(IrExpr scalar, int capacity) => new(scalar, new IrStringType(capacity), Explicit: true);

    /// <summary>Longest decimal text of an integer type; other conversions use the default string.</summary>
    private static int TextCapacity(B type)
    {
        if (!type.IsInteger) return StringTypeSymbol.DefaultCapacity;
        var (min, max) = type.IntegerRange;
        return Math.Max(min.ToString(CultureInfo.InvariantCulture).Length, max.ToString(CultureInfo.InvariantCulture).Length);
    }

    private IrLocalPlace Assigned(IrType type, IrExpr value)
    {
        var place = Temp(type);
        _body.Add(new IrAssign(place, value));
        return place;
    }

    private IrExpr TextOf(IrExpr value, int capacity)
    {
        var temp = StringTemp(capacity);
        _body.Add(new IrAssign(temp, value));
        return new IrLoad(temp);
    }

    /// <summary>Skips the statements of <paramref name="then"/> unless the condition holds.</summary>
    private void When(IrExpr condition, Action then)
    {
        var done = NewLabel();
        _body.Add(new IrJumpIfFalse(condition, done));
        then();
        _body.Add(new IrLabel(done));
    }

    /// <summary>
    /// <c>F0</c>…<c>F9</c>: round half away from zero, '.' as the separator, no minus before a rounded zero. Defined for
    /// magnitudes below 4294967295; other values (also NaN and infinity) are "null" in JSON and the default text elsewhere.
    /// </summary>
    // R3-08: part * scale rounded to double can land on a tie (0.045 * 100 = 4.5) or the + 0.5 can carry
    // (0.49999999999999994 + 0.5 = 1), although the binary value lies below it. The exact product is
    // scaled + error (Dekker's product, split by Veltkamp; the constant is split at compile time). Rounding
    // only ever goes up by mistake, so the fraction is lowered when the exact value is below fraction - 0.5.
    private void RoundOnBinaryValue(IrPlace part, IrPlace scaled, IrPlace fraction, long scale)
    {
        const double splitter = 134217729.0;     // 2^27 + 1
        var factor = splitter * scale;
        var high = factor - (factor - scale);
        var low = scale - high;
        var spread = Scratch(IrTypes.Double, Mul(new IrLoad(part), Real(splitter)));
        var partHigh = Scratch(IrTypes.Double, Sub(new IrLoad(spread), Sub(new IrLoad(spread), new IrLoad(part))));
        var partLow = Scratch(IrTypes.Double, Sub(new IrLoad(part), new IrLoad(partHigh)));
        var error = Add(Add(Add(Sub(Mul(new IrLoad(partHigh), Real(high)), new IrLoad(scaled)),
                    Mul(new IrLoad(partHigh), Real(low))), Mul(new IrLoad(partLow), Real(high))),
            Mul(new IrLoad(partLow), Real(low)));
        var distance = Add(Sub(new IrLoad(scaled), Sub(new IrLoad(fraction), Real(0.5))), error);
        When(new IrBinary(IrBinaryOp.Lt, distance, Real(0), IrTypes.Bool),
            () => _body.Add(new IrAssign(fraction, Sub(new IrLoad(fraction), Real(1)))));

        static IrExpr Mul(IrExpr a, IrExpr b) => new IrBinary(IrBinaryOp.Mul, a, b, IrTypes.Double);
        static IrExpr Sub(IrExpr a, IrExpr b) => new IrBinary(IrBinaryOp.Sub, a, b, IrTypes.Double);
        static IrExpr Add(IrExpr a, IrExpr b) => new IrBinary(IrBinaryOp.Add, a, b, IrTypes.Double);
    }

    private IrExpr LowerFixed(IrExpr value, int digits, bool json)
    {
        var scale = 1L;
        for (var i = 0; i < digits; i++) scale *= 10;

        var magnitude = Scratch(IrTypes.Double, value.Type == IrTypes.Double ? value : new IrConvert(value, IrTypes.Double, Explicit: true));
        var load = new IrLoad(magnitude);
        var negative = new IrLoad(Scratch(IrTypes.Bool, new IrBinary(IrBinaryOp.Lt, load, Real(0), IrTypes.Bool)));
        When(negative, () => _body.Add(new IrAssign(magnitude, new IrBinary(IrBinaryOp.Sub, Real(0), load, IrTypes.Double))));

        // the default text of a real value out of range is cut at 32 bytes
        var result = StringTemp(json ? 21 : 32);
        var fallback = NewLabel();
        var done = NewLabel();
        var finite = new IrUnary(IrUnaryOp.IsFinite, load, IrTypes.Bool);
        _body.Add(new IrJumpIfFalse(finite, fallback));
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Lt, load, Real(uint.MaxValue), IrTypes.Bool), fallback));

        var integral = Scratch(IrTypes.Double, new IrUnary(IrUnaryOp.FloorDouble, load, IrTypes.Double));
        var part = Scratch(IrTypes.Double, new IrBinary(IrBinaryOp.Sub, load, new IrLoad(integral), IrTypes.Double));
        var scaled = Scratch(IrTypes.Double, new IrBinary(IrBinaryOp.Mul, new IrLoad(part), Real(scale), IrTypes.Double));
        var fraction = Scratch(IrTypes.Double,
            new IrUnary(IrUnaryOp.FloorDouble, new IrBinary(IrBinaryOp.Add, new IrLoad(scaled), Real(0.5), IrTypes.Double), IrTypes.Double));
        RoundOnBinaryValue(part, scaled, fraction, scale);
        When(new IrBinary(IrBinaryOp.Ge, new IrLoad(fraction), Real(scale), IrTypes.Bool), () =>
        {
            _body.Add(new IrAssign(fraction, new IrBinary(IrBinaryOp.Sub, new IrLoad(fraction), Real(scale), IrTypes.Double)));
            _body.Add(new IrAssign(integral, new IrBinary(IrBinaryOp.Add, new IrLoad(integral), Real(1), IrTypes.Double)));
        });

        var whole = new IrLoad(Scratch(IrTypes.UInt, new IrConvert(new IrLoad(integral), IrTypes.UInt, Explicit: true)));
        var rest = new IrLoad(Scratch(IrTypes.Int, new IrConvert(new IrLoad(fraction), IrTypes.Int, Explicit: true)));
        var sign = StringTemp(1);
        _body.Add(new IrAssign(sign, Text("")));
        var nonZero = new IrBinary(IrBinaryOp.Or, new IrBinary(IrBinaryOp.Ne, whole, Unsigned(0), IrTypes.Bool),
            new IrBinary(IrBinaryOp.Ne, rest, Int(0), IrTypes.Bool), IrTypes.Bool);
        When(new IrBinary(IrBinaryOp.And, negative, nonZero, IrTypes.Bool), () => _body.Add(new IrAssign(sign, Text("-"))));

        var pieces = new List<IrExpr> { new IrLoad(sign), TextOf(Converted(whole, 10), 10) };
        if (digits > 0)
        {
            // scale + fraction has a leading 1: its last digits are the fraction with its zeros
            var shifted = TextOf(Converted(new IrBinary(IrBinaryOp.Add, rest, Int(scale), IrTypes.Int), 11), 11);
            pieces.Add(Text("."));
            pieces.Add(TextOf(new IrStringOp("RIGHT", [shifted, Int(digits)], new IrStringType(digits)), digits));
        }

        _body.Add(new IrAssign(result, new IrStringConcat([.. pieces])));
        _body.Add(new IrJump(done));
        _body.Add(new IrLabel(fallback));
        _body.Add(new IrAssign(result, json ? Text("null") : Converted(value, 32)));
        _body.Add(new IrLabel(done));
        return new IrLoad(result);
    }

    /// <summary><c>D1</c>…<c>D9</c>: at least that many digits, the sign before them.</summary>
    private IrExpr LowerPadded(IrExpr value, int digits)
    {
        var scale = 1L;
        for (var i = 0; i < digits; i++) scale *= 10;
        var signed = value.Type is IrScalarType { Kind: IrScalar.SByte or IrScalar.Short or IrScalar.Int }
            || value is IrConvert { Type: IrScalarType { Kind: IrScalar.SByte or IrScalar.Short } }
            // R3-01: an intermediate of byte or ushort may be negative
            || value.Type is IrScalarType { Kind: IrScalar.Byte or IrScalar.UShort } && value is not (IrLoad or IrConst);

        var sign = StringTemp(1);
        _body.Add(new IrAssign(sign, Text("")));
        IrLocalPlace magnitude;
        if (signed)
        {
            var number = Scratch(IrTypes.Int, value.Type == IrTypes.Int ? value : new IrConvert(value, IrTypes.Int));
            When(new IrBinary(IrBinaryOp.Lt, new IrLoad(number), Int(0), IrTypes.Bool), () =>
            {
                _body.Add(new IrAssign(sign, Text("-")));
                // the smallest int stays itself; as an unsigned number it is its magnitude
                _body.Add(new IrAssign(number, new IrBinary(IrBinaryOp.Sub, Int(0), new IrLoad(number), IrTypes.Int)));
            });
            magnitude = Scratch(IrTypes.UInt, new IrConvert(new IrLoad(number), IrTypes.UInt));
        }
        else
        {
            magnitude = Scratch(IrTypes.UInt, new IrConvert(value, IrTypes.UInt));
        }

        var text = StringTemp(10);
        var wide = NewLabel();
        var done = NewLabel();
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Lt, new IrLoad(magnitude), Unsigned(scale), IrTypes.Bool), wide));
        var shifted = TextOf(Converted(new IrBinary(IrBinaryOp.Add, new IrLoad(magnitude), Unsigned(scale), IrTypes.UInt), 11), 11);
        _body.Add(new IrAssign(text, new IrStringOp("RIGHT", [shifted, Int(digits)], new IrStringType(digits))));
        _body.Add(new IrJump(done));
        _body.Add(new IrLabel(wide));
        _body.Add(new IrAssign(text, Converted(new IrLoad(magnitude), 10)));
        _body.Add(new IrLabel(done));

        return TextOf(new IrStringConcat([new IrLoad(sign), new IrLoad(text)]), 11);
    }

    private static readonly string ControlCharacters = new([.. Enumerable.Range(1, 31).Select(i => (char)i)]);
    private static readonly string ControlCodes = string.Concat(Enumerable.Range(1, 31).Select(i => i.ToString("X2", CultureInfo.InvariantCulture)));

    /// <summary>
    /// The quoted and escaped JSON string of a text, built byte by byte with the string instructions (the rules of
    /// <see cref="JsonText"/>). <c>Overflow</c> is true when the result does not fit 255 bytes.
    /// </summary>
    private (IrExpr Quoted, IrExpr? Overflow) LowerJsonString(IrExpr source)
    {
        if (source is IrConst constant && ByteString.AsBytes(constant.Value) is { } bytes)
        {
            var raw = constant.Value is ByteString;
            var folded = JsonText.Quote(raw ? bytes : (string)constant.Value);
            if (folded.Length <= StringTypeSymbol.MaxCapacity)
                return (raw ? new IrConst(new IrStringType(folded.Length), new ByteString(folded)) : Text(folded), null);
        }

        var capacity = Math.Min(StringTypeSymbol.MaxCapacity, 2 + 6 * Capacity(source));
        var result = StringTemp(capacity, tracked: true);
        _body.Add(new IrAssign(result, Text("\"")));
        var length = TextLength(source);
        var index = Scratch(IrTypes.Int, Int(0));
        var current = StringTemp(1);
        var piece = StringTemp(6);
        var pair = StringTemp(2);
        var loop = NewLabel();
        var emit = NewLabel();
        var end = NewLabel();

        _body.Add(new IrLabel(loop));
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Lt, new IrLoad(index), length, IrTypes.Bool), end));
        _body.Add(new IrAssign(current, new IrStringOp("MID", [source, Int(1), new IrLoad(index)], new IrStringType(1), ZeroBased: true)));
        _body.Add(new IrAssign(piece, new IrLoad(current)));
        foreach (var (character, escape) in new[] { ("\"", "\\\""), ("\\", "\\\\"), ("\n", "\\n"), ("\r", "\\r"), ("\t", "\\t") })
        {
            var next = NewLabel();
            _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Eq, new IrLoad(current), Text(character), IrTypes.Bool), next));
            _body.Add(new IrAssign(piece, Text(escape)));
            _body.Add(new IrJump(emit));
            _body.Add(new IrLabel(next));
        }

        // membership in a list of the other control characters: no ordering of bytes above 127 is assumed
        var position = Scratch(IrTypes.Int, new IrStringOp("FIND", [Text(ControlCharacters), new IrLoad(current)], IrTypes.Int));
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ne, new IrLoad(position), Int(0), IrTypes.Bool), emit));
        var at = Scratch(IrTypes.Int, new IrBinary(IrBinaryOp.Mul,
            new IrBinary(IrBinaryOp.Sub, new IrLoad(position), Int(1), IrTypes.Int), Int(2), IrTypes.Int));
        _body.Add(new IrAssign(pair, new IrStringOp("MID", [Text(ControlCodes), Int(2), new IrLoad(at)], new IrStringType(2), ZeroBased: true)));
        _body.Add(new IrAssign(piece, new IrStringConcat([Text("\\u00"), new IrLoad(pair)])));

        _body.Add(new IrLabel(emit));
        LowerStringAppendAtTerminator(result, new IrLoad(piece));
        _body.Add(new IrJumpIfFalse(new IrUnary(IrUnaryOp.Not, new IrStringOp("TRUNCATED", [new IrLoad(result)], IrTypes.Bool), IrTypes.Bool), end));
        _body.Add(new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLoad(index), Int(1), IrTypes.Int)));
        _body.Add(new IrJump(loop));
        _body.Add(new IrLabel(end));
        LowerStringAppendAtTerminator(result, Text("\""));

        var overflow = new IrLoad(Assigned(IrTypes.Bool, new IrStringOp("TRUNCATED", [new IrLoad(result)], IrTypes.Bool)));
        if (source.Type is IrStringType { IsTracked: true })
            When(new IrStringOp("TRUNCATED", [source], IrTypes.Bool), () => SetTruncated(result));
        return (new IrLoad(result), overflow);
    }

    // --- appending ------------------------------------------------------------------------------

    private static bool IsJson(BoundExpression value) => value switch
    {
        BoundInterpolation { IsJson: true } => true,
        BoundLiteral { Syntax: InterpolatedStringExpression { Kind: InterpolationKind.Json } } => true,
        BoundConditional conditional => IsJson(conditional.WhenTrue) || IsJson(conditional.WhenFalse),
        BoundSwitchExpression selection => selection.Arms.Any(arm => IsJson(arm.Value)),
        _ => false,
    };

    /// <summary>Whether some branch of a value with a JSON branch is an ordinary text.</summary>
    private static bool HasPlainBranch(BoundExpression value) => value switch
    {
        BoundConditional conditional => HasPlainBranch(conditional.WhenTrue) || HasPlainBranch(conditional.WhenFalse),
        BoundSwitchExpression selection => selection.Arms.Any(arm => HasPlainBranch(arm.Value)),
        _ => !IsJson(value),
    };

    /// <summary>
    /// Stores the chosen branch and whether it is JSON: an ordinary text is appended as far as it fits (TaktFuzz N-014).
    /// </summary>
    private void StoreAppended(IrPlace message, IrPlace whole, BoundExpression value)
    {
        switch (value)
        {
            case BoundSwitchExpression { SelectedArm: int chosen } selection:
                StoreAppended(message, whole, selection.Arms[chosen].Value);
                break;
            case BoundSwitchExpression selection:
                AssignString(message, LowerSwitchExpression(selection, (result, branch) => StoreAppended(result, whole, branch)));
                break;
            case BoundConditional conditional:
                AssignString(message, Conditional(conditional, conditional.Syntax.Span, (result, branch) => StoreAppended(result, whole, branch)));
                break;
            default:
                AssignString(message, StringOperand(value));
                _body.Add(new IrAssign(whole, new IrConst(IrTypes.Bool, IsJson(value))));
                break;
        }
    }

    /// <summary>A JSON text is appended as a whole or not at all.</summary>
    private void LowerJsonAppend(IrPlace target, BoundExpression value)
    {
        var type = (IrStringType)target.Type;
        IrLocalPlace? original = null;
        if (NeedsShortCircuit(value))
        {
            original = StringTemp(type.Capacity, type.IsTracked);
            _body.Add(new IrAssign(original, new IrLoad(target)));
        }

        var message = StringTemp(StringTypeSymbol.MaxCapacity, tracked: true);
        var whole = HasPlainBranch(value) ? Temp(IrTypes.Bool) : null;
        if (whole is null) AssignString(message, Expr(value, root: true));
        else StoreAppended(message, whole, value);
        if (original is not null) AssignString(target, new IrLoad(original));
        var remaining = new IrBinary(IrBinaryOp.Sub, Int(type.Capacity), TextLength(new IrLoad(target)), IrTypes.Int);
        IrExpr tooLong = new IrBinary(IrBinaryOp.Gt, TextLength(new IrLoad(message)), remaining, IrTypes.Bool);
        if (whole is not null) tooLong = new IrBinary(IrBinaryOp.And, tooLong, new IrLoad(whole), IrTypes.Bool);
        EmptyWhen(message, tooLong);
        LowerStringAppendAtTerminator(target, new IrLoad(message));
    }

    /// <summary>Whether a part can be read while the instructions write into <paramref name="target"/>.</summary>
    private bool CanReadWhileWriting(IrPlace target, IrExpr part) => part switch
    {
        IrConst => true,
        IrLoad { Place: IrLocalPlace local } when _temporaries.Contains(local) => !Equals(local, target),
        IrLoad { Type: IrStringType, Place: var source } => AreDisjointStrings(target, source),
        IrConvert { Type: IrStringType } conversion => IsScalarRead(conversion.Operand),
        _ => false,
    };

    /// <summary>A scalar value which cannot read the bytes of a string.</summary>
    private static bool IsScalarRead(IrExpr value) => value switch
    {
        IrConst => true,
        IrLoad { Type: IrScalarType } => true,
        IrConvert { Type: IrScalarType } conversion => IsScalarRead(conversion.Operand),
        _ => false,
    };
}
