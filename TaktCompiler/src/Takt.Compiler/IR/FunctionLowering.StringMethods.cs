using System.Collections.Immutable;
using Takt.Compiler.Binding;
using Takt.Compiler.Builtins;
using Takt.Compiler.Symbols;
using Takt.Syntax.Text;

namespace Takt.Compiler.IR;

internal sealed partial class FunctionLowering
{
    /// <summary>
    /// A built-in string method, lowered to the instructions of the IEC string functions. Every index and count is limited
    /// to the current text here, so that the instructions only receive valid positions.
    /// </summary>
    private IrExpr LowerStringMethod(BoundStringMethod call, SourceSpan at)
    {
        // the receiver and the arguments are evaluated once from left to right; a later argument which runs statements
        // forces the earlier values (including the text of the receiver) into temporaries
        var operands = new List<IrExpr>();
        AddStringOperand(call.Receiver, operands, tracked: true);
        foreach (var argument in call.Arguments) AddStringOperand(argument, operands, tracked: true);
        var source = operands[0];

        switch (call.Method)
        {
            case BuiltinMemberId.StringIndexOf:
            case BuiltinMemberId.StringContains:
            case BuiltinMemberId.StringStartsWith:
                return LowerStringSearch(call.Method, source, operands[1]);

            case BuiltinMemberId.StringEndsWith:
            {
                var needle = operands[1];
                if (needle is IrConst { Value: "" }) return Bool(true);
                var textLength = TextLength(source);
                var suffixLength = TextLength(needle);
                var result = Temp(IrTypes.Bool);
                var done = NewLabel();
                _body.Add(new IrAssign(result, Bool(false)));
                _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Le, suffixLength, textLength, IrTypes.Bool), done));
                // the end of the receiver is itself a terminated string: compare in place
                var tail = new IrStringSuffix(source, new IrBinary(IrBinaryOp.Sub, textLength, suffixLength, IrTypes.Int),
                    new IrStringType(Capacity(source)));
                _body.Add(new IrAssign(result, new IrBinary(IrBinaryOp.Eq, tail, needle, IrTypes.Bool)));
                _body.Add(new IrLabel(done));
                return new IrLoad(result);
            }
        }

        IrExpr? knownLength = null;
        IrExpr Length() => knownLength ??= TextLength(source);
        // position 0 is valid in every text, so it needs no length
        IrExpr Position(IrExpr value) => value is IrConst { Value: 0L } ? Int(0) : Limit(value, Length());
        IrExpr Count(IrExpr value, IrExpr from) => value is IrConst { Value: 0L } ? Int(0)
            : Limit(value, from is IrConst { Value: 0L } ? Length() : IntValue(new IrBinary(IrBinaryOp.Sub, Length(), from, IrTypes.Int)));

        string function;
        ImmutableArray<IrExpr> arguments;
        IrExpr? insertion = null;
        IrExpr removed = Int(0);
        long? requested = null;
        switch (call.Method)
        {
            case BuiltinMemberId.StringLeft:
            case BuiltinMemberId.StringRight:
                function = call.Method == BuiltinMemberId.StringLeft ? "LEFT" : "RIGHT";
                requested = call.Arguments[0].ConstantValue as long?;
                arguments = [source, Position(operands[1])];
                break;
            case BuiltinMemberId.StringSubstring:
            {
                function = "MID";
                requested = call.Arguments[1].ConstantValue as long?;
                var start = Position(operands[1]);
                arguments = [source, Count(operands[2], start), start];
                break;
            }
            case BuiltinMemberId.StringInsert:
                function = "INSERT";
                insertion = operands[2];
                arguments = [source, insertion, Position(operands[1])];
                break;
            case BuiltinMemberId.StringRemove:
            {
                function = "DELETE";
                var index = Position(operands[1]);
                arguments = [source, Count(operands[2], index), index];
                break;
            }
            case BuiltinMemberId.StringReplace:
            {
                function = "REPLACE";
                var index = Position(operands[1]);
                removed = Count(operands[2], index);
                insertion = operands[3];
                arguments = [source, insertion, removed, index];
                break;
            }
            default:
                throw new InvalidOperationException($"Unknown string method {call.Method}.");
        }

        var bound = Capacity(source) + (insertion is null ? 0 : Capacity(insertion));
        if (requested is { } count) bound = (int)Math.Min(bound, Math.Max(1, count));
        var tracked = call.Type is StringTypeSymbol { IsTracked: true };
        IrExpr operation;
        if (insertion is not null && bound > StringTypeSymbol.MaxCapacity)
        {
            var index = arguments[^1];
            var behind = IntValue(new IrBinary(IrBinaryOp.Sub,
                IntValue(new IrBinary(IrBinaryOp.Sub, Length(), index, IrTypes.Int)), removed, IrTypes.Int));
            operation = ComposeInsertion(source, insertion, index, behind, tracked);
        }
        else
        {
            operation = new IrStringOp(function, arguments,
                new IrStringType(Math.Min(bound, StringTypeSymbol.MaxCapacity), tracked), ZeroBased: true);
        }

        return tracked ? BuiltInTemporary(operation) : operation;
    }

    private IrLoad BuiltInTemporary(IrExpr value)
    {
        var built = StringTemp(Capacity(value), tracked: true);
        _body.Add(new IrAssign(built, value));
        return new IrLoad(built);
    }

    /// <summary>
    /// INSERT and REPLACE whose result may not fit the largest string. SINS and SREP stop the simulator when the whole
    /// result has about 504 bytes (measured on F2), so such a result is composed from the first <paramref name="head"/>
    /// characters of the text, the insertion and the last <paramref name="tail"/> characters, and cut like every
    /// concatenation: the start is kept. A tracked concatenation sets its flag from the lengths of the parts.
    /// </summary>
    private IrStringConcat ComposeInsertion(IrExpr source, IrExpr insertion, IrExpr head, IrExpr tail, bool tracked)
    {
        IrExpr Piece(string function, IrExpr count, bool flagged) => Materialize(
            new IrStringOp(function, [source, count], new IrStringType(Capacity(source), flagged), ZeroBased: true));
        // the head carries the Truncated flag of the text into the result
        var before = Piece("LEFT", head, source.Type is IrStringType { IsTracked: true });
        var behind = Piece("RIGHT", tail, false);
        return new IrStringConcat([before, insertion, behind], tracked, Direct: !tracked);
    }

    /// <summary>
    /// <c>INSERT(s, t, p)</c> and <c>REPLACE(s, t, l, p)</c> composed as <see cref="ComposeInsertion"/>, with the behaviour of
    /// the instructions at the edges (measured on F2): positions count from 1; a position outside the text, other than the
    /// one behind its end, appends the insertion and removes nothing; a negative length removes the whole rest.
    /// </summary>
    private IrStringConcat ComposeIecInsertion(string function, IReadOnlyList<IrExpr> operands, bool tracked)
    {
        var source = operands[0];
        var length = TextLength(source);
        var removes = function == "REPLACE";
        var count = removes ? Assigned(IrTypes.Int, AsInt(operands[2])) : null;
        var head = Assigned(IrTypes.Int,
            new IrBinary(IrBinaryOp.Sub, AsInt(operands[removes ? 3 : 2]), Int(1), IrTypes.Int));
        var outside = new IrBinary(IrBinaryOp.Or, new IrBinary(IrBinaryOp.Lt, new IrLoad(head), Int(0), IrTypes.Bool),
            new IrBinary(IrBinaryOp.Gt, new IrLoad(head), length, IrTypes.Bool), IrTypes.Bool);
        When(outside, () => _body.Add(new IrAssign(head, length)));

        var tail = Assigned(IrTypes.Int, new IrBinary(IrBinaryOp.Sub, length, new IrLoad(head), IrTypes.Int));
        if (count is not null)
        {
            var rest = new IrLoad(tail);
            var all = new IrBinary(IrBinaryOp.Or, new IrBinary(IrBinaryOp.Lt, new IrLoad(count), Int(0), IrTypes.Bool),
                new IrBinary(IrBinaryOp.Gt, new IrLoad(count), rest, IrTypes.Bool), IrTypes.Bool);
            When(all, () => _body.Add(new IrAssign(count, rest)));
            _body.Add(new IrAssign(tail, new IrBinary(IrBinaryOp.Sub, rest, new IrLoad(count), IrTypes.Int)));
        }

        return ComposeInsertion(source, operands[1], new IrLoad(head), new IrLoad(tail), tracked);
    }

    /// <summary>IndexOf, Contains and StartsWith over FIND (1-based, 0 = absent); an empty text matches at position 0.</summary>
    private IrExpr LowerStringSearch(BuiltinMemberId method, IrExpr source, IrExpr needle)
    {
        var find = new IrStringOp("FIND", [source, needle], IrTypes.Int);
        IrExpr found = method switch
        {
            BuiltinMemberId.StringIndexOf => new IrBinary(IrBinaryOp.Sub, find, Int(1), IrTypes.Int),
            BuiltinMemberId.StringContains => new IrBinary(IrBinaryOp.Ne, find, Int(0), IrTypes.Bool),
            _ => new IrBinary(IrBinaryOp.Eq, find, Int(1), IrTypes.Bool),
        };
        IrExpr empty = method == BuiltinMemberId.StringIndexOf ? Int(0) : Bool(true);
        if (needle is IrConst constant && ByteString.LengthOf(constant.Value) is int length) return length == 0 ? empty : found;

        // the result of FIND for an empty text is not relied upon
        var result = Temp(found.Type);
        var done = NewLabel();
        _body.Add(new IrAssign(result, empty));
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ne, new IrStringOp("LEN", [needle], IrTypes.Int), Int(0), IrTypes.Bool), done));
        _body.Add(new IrAssign(result, found));
        _body.Add(new IrLabel(done));
        return new IrLoad(result);
    }

    private static IrConst Int(long value) => new(IrTypes.Int, value);

    private static IrConst Bool(bool value) => new(IrTypes.Bool, value);

    private IrExpr IntValue(IrExpr value)
    {
        if (value is IrConst) return value;
        var slot = Temp(IrTypes.Int);
        _body.Add(new IrAssign(slot, value));
        return new IrLoad(slot);
    }

    private IrExpr TextLength(IrExpr text) => text is IrConst constant && ByteString.LengthOf(constant.Value) is int length
        ? Int(length)
        : IntValue(new IrStringOp("LEN", [text], IrTypes.Int));

    /// <summary>An index or count limited to 0 .. <paramref name="maximum"/> (a constant or a loaded temporary).</summary>
    private IrExpr Limit(IrExpr value, IrExpr maximum)
    {
        if (value is IrConst { Value: long constant })
        {
            // negative constants are rejected by the binder
            if (constant == 0) return Int(0);
            if (constant > int.MaxValue) return maximum;
            if (maximum is IrConst { Value: long known }) return Int(Math.Min(constant, known));
        }

        var slot = Temp(IrTypes.Int);
        var atMost = NewLabel();
        if (value.Type is IrScalarType { Kind: IrScalar.UInt } && value is not IrConst)
        {
            // compare as unsigned: values above int.MaxValue are large, not negative
            var raw = Temp(IrTypes.UInt);
            _body.Add(new IrAssign(raw, value));
            var upper = new IrConvert(maximum, IrTypes.UInt);
            _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Gt, new IrLoad(raw), upper, IrTypes.Bool), atMost));
            _body.Add(new IrAssign(raw, upper));
            _body.Add(new IrLabel(atMost));
            _body.Add(new IrAssign(slot, new IrConvert(new IrLoad(raw), IrTypes.Int)));
            return new IrLoad(slot);
        }

        _body.Add(new IrAssign(slot, value is IrConst c ? Int((long)c.Value)
            : value.Type == IrTypes.Int ? value : new IrConvert(value, IrTypes.Int)));
        if (value is not IrConst)
        {
            var nonNegative = NewLabel();
            _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Lt, new IrLoad(slot), Int(0), IrTypes.Bool), nonNegative));
            _body.Add(new IrAssign(slot, Int(0)));
            _body.Add(new IrLabel(nonNegative));
        }

        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Gt, new IrLoad(slot), maximum, IrTypes.Bool), atMost));
        _body.Add(new IrAssign(slot, maximum));
        _body.Add(new IrLabel(atMost));
        return new IrLoad(slot);
    }

    /// <summary>
    /// True when a string method may write directly into <paramref name="target"/>: the destination is cleared first, so no
    /// operand may read it. Scalar operands of the methods are constants or temporaries.
    /// </summary>
    private bool CanBuildInPlace(IrPlace target, IrStringOp operation) => operation.Arguments.All(argument => argument switch
    {
        IrConst => true,
        IrLoad { Place: IrLocalPlace local } when _temporaries.Contains(local) => !Equals(local, target),
        IrLoad { Place: var source, Type: IrStringType } => AreDisjointStrings(target, source),
        _ => false,
    });
}
