using System.Collections.Immutable;
using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;
using Takt.Syntax.Text;

namespace Takt.Compiler.IR;

internal sealed partial class FunctionLowering
{
    private const long JsonRangeError = 3, JsonMissingError = 4, JsonCapacityError = 5;   // enum JsonError

    private readonly Dictionary<(string Role, int Level), IrLocalPlace> _jsonSlots = [];

    /// <summary>
    /// J01-J05, J07, J10. The document is copied into the buffer of the scanner and validated. The first pass over the
    /// shape locates and converts every value without writing; only when no error was recorded, the second pass repeats
    /// it and assigns the targets. It cannot fail, so no copies of the values are needed.
    /// </summary>
    private IrExpr LowerJsonRead(BoundJsonRead read, SourceSpan at)
    {
        var json = new JsonLowering(this, read.Runtime, at, read.Utf8);

        var message = StringOperand(read.Input);
        var truncated = message.Type is IrStringType { IsTracked: true }
            ? CaptureValue(new IrStringOp("TRUNCATED", [message], IrTypes.Bool))
            : new IrConst(IrTypes.Bool, false);
        // Preserve the message before evaluating target indices. An index may
        // change its source or use the shared scanner in a nested JSON call.
        var beforeTargets = _body.Count;
        foreach (var target in read.Operands.Skip(1))
        {
            json.Targets.TryAdd(target, CapturePlace(Place(target)));
        }
        if (_body.Count != beforeTargets) message = CaptureValue(message, beforeTargets);
        _body.Add(new IrAssign(json.Buffer("taktJsonText"), message));

        var root = JsonSlot("root", 0);
        _body.Add(new IrAssign(root, json.Call("taktJsonLoad", truncated, new IrConst(IrTypes.Bool, read.Utf8))));
        var result = Temp(IrTypes.Bool);
        var done = NewLabel();
        _body.Add(new IrJumpIfFalse(json.Exists(root), done));
        json.Value(read.Root, root, 0, write: false);
        _body.Add(new IrJumpIfFalse(json.Succeeded(), done));
        json.Value(read.Root, root, 0, write: true);
        _body.Add(new IrLabel(done));
        _body.Add(new IrAssign(result, json.Succeeded()));
        return new IrLoad(result);
    }

    /// <summary>Positions and element indexes of one nesting level are reused by all JSON operations of the function.</summary>
    private IrLocalPlace JsonSlot(string role, int level)
    {
        if (_jsonSlots.TryGetValue((role, level), out var slot)) return slot;
        return _jsonSlots[(role, level)] = Temp(IrTypes.Int);
    }

    private sealed class JsonLowering(FunctionLowering lowering, JsonRuntime runtime, SourceSpan at, bool utf8)
    {
        public Dictionary<BoundExpression, IrPlace> Targets { get; } = new(ReferenceEqualityComparer.Instance);

        private List<IrStmt> Body => lowering._body;

        private static IrConst Int(long value) => new(IrTypes.Int, value);

        private IrType Map(TypeSymbol type) => lowering._l.MapType(type, at);

        private IrGlobalPlace Global(string name)
        {
            var global = runtime.Globals[name];
            return new IrGlobalPlace(global.FullName, Map(global.Type));
        }

        /// <summary>A byte array of the scanner seen as a string.</summary>
        public IrPlace Buffer(string name) =>
            new IrDerefPlace(new IrAddressOf(Global(name)), new IrStringType(StringTypeSymbol.MaxCapacity));

        public IrExpr Call(string name, params IrExpr[] arguments)
        {
            var function = runtime.Functions[name];
            return new IrCall(function.FullName, null, [.. arguments], Map(function.ReturnType));
        }

        private void Do(string name, params IrExpr[] arguments) => Body.Add(new IrEval(Call(name, arguments)));

        public IrExpr Exists(IrLocalPlace position) =>
            new IrBinary(IrBinaryOp.Ge, new IrLoad(position), Int(0), IrTypes.Bool);

        public IrExpr Succeeded()
        {
            var error = Global("taktJsonError");
            return new IrBinary(IrBinaryOp.Eq, new IrLoad(error), new IrConst(error.Type, 0L), IrTypes.Bool);
        }

        private void Fail(long error, IrLocalPlace position) =>
            Do("taktJsonFail", new IrConst(Global("taktJsonError").Type, error), new IrLoad(position));

        /// <summary>The value of <paramref name="shape"/> at <paramref name="position"/>, which is -1 when it is missing.</summary>
        public void Value(JsonShape shape, IrLocalPlace position, int level, bool write)
        {
            switch (shape)
            {
                case JsonObjectShape o:
                    foreach (var member in o.Members)
                    {
                        var child = Member(member.Key, position, level + 1);
                        if (!write && !member.IsOptional) Do("taktJsonRequire", new IrLoad(child), new IrLoad(position));
                        Value(member.Value, child, level + 1, write);
                    }
                    break;
                case JsonIndexShape i:
                {
                    var child = lowering.JsonSlot("value", level + 1);
                    Body.Add(new IrAssign(child, Call("taktJsonElement", new IrLoad(position), Int(i.Index))));
                    if (!write) Do("taktJsonRequire", new IrLoad(child), new IrLoad(position));
                    Value(i.Value, child, level + 1, write);
                    break;
                }
                case JsonTargetShape t:
                {
                    var missing = lowering.NewLabel();
                    var end = lowering.NewLabel();
                    Body.Add(new IrJumpIfFalse(Exists(position), missing));
                    var count = t.Count is null ? null : Targets[t.Count];
                    Read(t.Type, position, write ? Targets[t.Target] : null, count, t.Count is not null, level, write);
                    Body.Add(new IrJump(end));
                    Body.Add(new IrLabel(missing));
                    if (write && t.Default is { } fallback)
                    {
                        var target = Targets[t.Target];
                        Body.Add(new IrAssign(target, lowering._l.Constant(fallback, at)));
                    }
                    Body.Add(new IrLabel(end));
                    break;
                }
            }
        }

        private IrLocalPlace Member(string key, IrLocalPlace parent, int level)
        {
            object encoded = utf8 ? new ByteString(System.Text.Encoding.Latin1.GetString(System.Text.Encoding.UTF8.GetBytes(key))) : key;
            Body.Add(new IrAssign(Buffer("taktJsonKey"), new IrConst(new IrStringType(StringTypeSymbol.MaxCapacity), encoded)));
            var child = lowering.JsonSlot("value", level);
            Body.Add(new IrAssign(child, Call("taktJsonMember", new IrLoad(parent))));
            return child;
        }

        /// <summary>Checks the existing value at <paramref name="position"/> and, with <paramref name="write"/>, assigns it.</summary>
        private void Read(JsonValueType type, IrLocalPlace position, IrPlace? place, IrPlace? count, bool counted, int level, bool write)
        {
            switch (type)
            {
                case JsonScalarType scalar:
                    Scalar(scalar.Type, position, place, write);
                    break;
                case JsonStructValueType structure:
                    foreach (var field in structure.Fields)
                    {
                        var child = Member(field.Key, position, level + 1);
                        if (!write) Do("taktJsonRequire", new IrLoad(child), new IrLoad(position));
                        var absent = lowering.NewLabel();
                        Body.Add(new IrJumpIfFalse(Exists(child), absent));
                        var member = write ? new IrFieldPlace(place!, field.Field.Name, Map(field.Field.Type)) : null;
                        Read(field.Type, child, member, null, false, level + 1, write);
                        Body.Add(new IrLabel(absent));
                    }
                    break;
                case JsonArrayValueType array:
                    Array(array, position, place, count, counted, level, write);
                    break;
            }
        }

        private void Array(JsonArrayValueType array, IrLocalPlace position, IrPlace? place, IrPlace? count, bool counted,
            int level, bool write)
        {
            var length = array.Type.Length!.Value;
            var element = lowering.JsonSlot("value", level + 1);
            var index = lowering.JsonSlot("index", level);
            var top = lowering.NewLabel();
            var fits = lowering.NewLabel();
            var end = lowering.NewLabel();
            Body.Add(new IrAssign(element, Call("taktJsonFirst", new IrLoad(position))));
            Body.Add(new IrAssign(index, Int(0)));
            Body.Add(new IrLabel(top));
            Body.Add(new IrJumpIfFalse(Exists(element), end));
            Body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ge, new IrLoad(index), Int(length), IrTypes.Bool), fits));
            Fail(JsonCapacityError, element);   // more elements than the array holds: an error, never cut
            Body.Add(new IrJump(end));
            Body.Add(new IrLabel(fits));

            IrPlace? item = null;
            if (write)
            {
                var itemType = Map(array.Type.Element);
                item = new IrElementPlace(place!, new IrLoad(index), itemType) { Location = at };
                // the backend cannot address a member behind a run-time index inside a longer path
                if (array.Element is not JsonScalarType)
                {
                    var pointer = lowering.Temp(IrTypes.Pointer);
                    Body.Add(new IrAssign(pointer, new IrAddressOf(item)));
                    item = new IrDerefPlace(new IrLoad(pointer), itemType);
                }
            }

            Read(array.Element, element, item, null, false, level + 1, write);
            Body.Add(new IrAssign(element, Call("taktJsonNext", new IrLoad(element))));
            Body.Add(new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLoad(index), Int(1), IrTypes.Int)));
            Body.Add(new IrJump(top));
            Body.Add(new IrLabel(end));

            if (counted)
            {
                if (write) Body.Add(new IrAssign(count!, new IrConvert(new IrLoad(index), count!.Type, Explicit: true)));
            }
            else if (!write)
            {
                // without a count the document must fill the whole array
                var full = lowering.NewLabel();
                Body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Lt, new IrLoad(index), Int(length), IrTypes.Bool), full));
                Fail(JsonMissingError, position);
                Body.Add(new IrLabel(full));
            }
        }

        private void Scalar(TypeSymbol type, IrLocalPlace position, IrPlace? place, bool write)
        {
            if (Takt.Compiler.Builtins.BuiltinMembers.IsString(type))
            {
                var capacity = type is StringTypeSymbol text ? text.Capacity : StringTypeSymbol.DefaultCapacity;
                Do("taktJsonString", new IrLoad(position), Int(capacity));
                // the scanner's buffer cannot overlap a target, so no temporary is needed
                if (write) Body.Add(new IrAssign(place!, new IrLoad(Buffer("taktJsonValue"))));
                return;
            }

            var representation = type switch
            {
                EnumTypeSymbol e => e.Underlying,
                NominalScalarTypeSymbol n => n.Underlying,
                _ => (BuiltinTypeSymbol)type,
            };
            IrExpr value;
            if (representation == BuiltinTypeSymbol.Bool) value = Call("taktJsonBool", new IrLoad(position));
            else if (representation == BuiltinTypeSymbol.Float) value = Call("taktJsonFloat", new IrLoad(position));
            else if (representation.IsReal) value = Call("taktJsonDouble", new IrLoad(position));
            else
            {
                var (low, high) = representation.IntegerRange;
                value = low < 0
                    ? Call("taktJsonSigned", new IrLoad(position), Int(low), Int(high))
                    : Call("taktJsonUnsigned", new IrLoad(position), new IrConst(IrTypes.UInt, high));
            }

            if (type is EnumTypeSymbol enumeration && !write)
            {
                CheckEnum(enumeration, value, position);
                return;
            }

            if (!write)
            {
                Body.Add(new IrEval(value));
                return;
            }

            var target = place!.Type;
            Body.Add(new IrAssign(place, value.Type == target ? value : new IrConvert(value, target, Explicit: true)));
        }

        /// <summary>Only the declared values of an enum are accepted; of a [Flags] enum any combination of their bits.</summary>
        private void CheckEnum(EnumTypeSymbol enumeration, IrExpr value, IrLocalPlace position)
        {
            var number = lowering.Temp(value.Type);
            Body.Add(new IrAssign(number, value));
            IrConst Constant(long item) => new(number.Type, item);
            var valid = lowering.NewLabel();
            var invalid = lowering.NewLabel();
            if (enumeration.IsFlags)
            {
                var mask = enumeration.Members.Aggregate(0L, (bits, member) => bits | member.Value);
                var outside = new IrBinary(IrBinaryOp.And, new IrLoad(number),
                    new IrUnary(IrUnaryOp.BitNot, Constant(mask), number.Type), number.Type);
                Body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Eq, outside, Constant(0), IrTypes.Bool), invalid));
                Body.Add(new IrJump(valid));
            }
            else
            {
                foreach (var item in enumeration.Members.Select(member => member.Value).Distinct())
                {
                    var next = lowering.NewLabel();
                    Body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Eq, new IrLoad(number), Constant(item), IrTypes.Bool), next));
                    Body.Add(new IrJump(valid));
                    Body.Add(new IrLabel(next));
                }
            }

            Body.Add(new IrLabel(invalid));
            Fail(JsonRangeError, position);
            Body.Add(new IrLabel(valid));
        }
    }
}
