using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Takt.Compiler.Exports;
using Takt.Compiler.Symbols;
using Takt.Syntax.Text;

namespace Takt.Compiler.IR;

public sealed partial class IrLowering
{
    private sealed record ContractCall(ImmutableArray<PathSegment> Receiver, MethodSymbol? Method,
        ContractPropertyBinding? Write, JsonElement Constant, IReadOnlyList<ContractValueBinding> Parameters, SourceSpan Location)
    {
        /// <summary>D-106: the member, type or instance whose <c>[Checked]</c> keeps the command in the dispatcher.</summary>
        public string? CheckedBy { get; init; }
    }

    private sealed record ContractDispatch(CommandEntry Entry, IReadOnlyList<ContractValueBinding> Parameters,
        IReadOnlyList<ContractCall> Calls, bool OrderedTemperatureRange);

    private readonly List<ContractDispatch> _contractCommands = [];

    /// <summary>D-107: the commands of <see cref="_contractCommands"/> no client can write itself; only they have code in the dispatcher.</summary>
    private readonly List<ContractDispatch> _dispatchedContracts = [];

    private void PlanContractCommands(ref int id)
    {
        if (_c.ContractBindings is not { } contracts) return;
        var next = id;
        void Add(string instance, string name, string kind, ExportTargets targets, IReadOnlyList<ContractValueBinding> parameters,
            IReadOnlyList<ContractCall> calls, bool orderedTemperatureRange = false)
        {
            var entry = new CommandEntry(++next, instance, name, kind, "", targets, []);
            _contractCommands.Add(new ContractDispatch(entry, parameters, calls, orderedTemperatureRange));
        }

        var byIdentity = new Dictionary<(string Instance, string Contract, string Key, string Name), ContractCall>();
        foreach (var instance in contracts.Exposures)
        foreach (var entity in instance.Entities)
        {
            var receiver = ContractReceiver(instance, entity);
            var transport = ContractCatalog.InstanceTransport(instance.Id);
            foreach (var (name, command) in entity.Commands)
            {
                var constant = command.Write is null ? default : entity.Contract.Commands[name].Write!.Value;
                var call = new ContractCall(receiver, command.Method, command.Write, constant, command.Parameters, command.Location)
                    { CheckedBy = CheckedBy(instance, entity, (Symbol?)command.Method ?? command.Write!.Member) };
                byIdentity.Add((instance.Id, entity.Contract.Id, entity.Key, name), call);
                Add(transport, ContractCatalog.MemberTransport(entity.Key, name), "command", ContractTargets(entity), command.Parameters, [call],
                    IsTemperatureRange(entity.Contract.Id, name));
            }

            foreach (var (name, property) in entity.Properties.Where(property => property.Value.Writable))
            {
                var parameters = new[] { property.Value with { Definition = new ContractParameter
                    { Name = "value", Type = property.Value.Definition.Type } } };
                var owner = ReferenceEquals(property.Member, instance.Declaration) && property.Member is FieldSymbol
                    ? receiver.RemoveAt(receiver.Length - 1) : receiver;
                var call = new ContractCall(owner, null, property, default, parameters, property.Member.Location)
                    { CheckedBy = CheckedBy(instance, entity, property.Member) };
                Add(transport, ContractCatalog.MemberTransport(entity.Key, name), "control", ContractTargets(entity), parameters, [call]);
            }
        }

        foreach (var group in contracts.Groups)
        foreach (var command in group.Commands)
        {
            var calls = group.Members.Select(member => byIdentity[(member, command.ContractId, command.EntityKey, command.Name)]).ToArray();
            Add(ContractCatalog.GroupTransport(group.Id), ContractCatalog.GroupCommandTransport(command.ContractId, command.EntityKey, command.Name),
                "command", ExportTargets.Web, command.Parameters, calls, IsTemperatureRange(command.ContractId, command.Name));
        }

        id = next;
    }

    private static string? CheckedBy(ContractExposure instance, ContractEntityBinding entity, Symbol member)
    {
        IEnumerable<Symbol?> symbols = [member, .. entity.Path.Reverse().SelectMany(f => new Symbol?[] { f, f.Owner }), instance.Declaration,
            (instance.Declaration.Type as ArrayTypeSymbol)?.Element ?? instance.Declaration.Type,
            (member as MethodSymbol)?.Owner ?? (member as PropertySymbol)?.Accessors.FirstOrDefault()?.Owner ?? (member as FieldSymbol)?.Owner];
        return symbols.FirstOrDefault(s => s is not null && Binding.SemanticAnalyzer.HasAttribute(ContractBindings.Attributes(s), EntityContracts.Checked))?.Name;
    }

    private static bool IsTemperatureRange(string contractId, string command) =>
        contractId == "takt.climate" && command == "SetTemperatureRange";

    /// <summary>
    /// Consecutive elements of one instance array with the same commands. They share the code of the dispatcher, which computes the
    /// element from the id. <paramref name="Depth"/> is the position of the array in the receiver paths.
    /// </summary>
    private sealed record ContractBlock(int Commands, int Count, int Depth, int FirstIndex, IrElementPlace Element, ComponentTypeSymbol Type);

    /// <summary>The block that starts at <paramref name="start"/>, or null when sharing the code is not possible or does not pay off.</summary>
    private ContractBlock? ArrayBlock(ComponentTypeSymbol program, int start)
    {
        var commands = Run(start);
        var first = _dispatchedContracts[start];
        if (first.Calls is not [{ Receiver: var path }]) return null;
        for (var depth = path.Length - 1; depth > 0; depth--)
        {
            if (path[depth].Index is not { } firstIndex) continue;
            var prefix = path.Take(depth + 1);
            if (!Enumerable.Range(start, commands).All(i => _dispatchedContracts[i].Calls is [{ } call] && call.Receiver.Take(depth + 1).SequenceEqual(prefix)))
                continue;
            var count = 1;
            while (Run(start + count * commands) == commands
                && Enumerable.Range(0, commands).All(k => SameDispatch(_dispatchedContracts[start + k], _dispatchedContracts[start + count * commands + k], depth, count)))
                count++;

            // The element computation costs about as much as three separate commands.
            if ((count - 1) * commands < 3) continue;
            var (place, type) = InstancePlace(program, [.. prefix]);
            if (place is IrElementPlace { Index: IrConst } element) return new ContractBlock(commands, count, depth, firstIndex, element, type);
        }
        return null;

        int Run(int from)
        {
            var to = from;
            while (to < _dispatchedContracts.Count && _dispatchedContracts[to].Entry.Instance == _dispatchedContracts[from].Entry.Instance) to++;
            return to - from;
        }
    }

    /// <summary>The commands differ only in the element of the array at <paramref name="depth"/>, which is <paramref name="offset"/> further.</summary>
    private static bool SameDispatch(ContractDispatch a, ContractDispatch b, int depth, int offset)
    {
        if (a.Entry.Targets != b.Entry.Targets || a.OrderedTemperatureRange != b.OrderedTemperatureRange || !SameValues(a.Parameters, b.Parameters)
            || a.Calls is not [{ } x] || b.Calls is not [{ } y]) return false;
        return x.Receiver.SetItem(depth, x.Receiver[depth] with { Index = x.Receiver[depth].Index + offset }).SequenceEqual(y.Receiver)
            && ReferenceEquals(x.Method, y.Method) && ReferenceEquals(x.Write?.Member, y.Write?.Member)
            && (x.Write is null || SameValue(x.Write.Value, y.Write!.Value))
            && x.Constant.ValueKind == y.Constant.ValueKind
            && (x.Constant.ValueKind == JsonValueKind.Undefined || x.Constant.GetRawText() == y.Constant.GetRawText())
            && SameValues(x.Parameters, y.Parameters);

        static bool SameValues(IReadOnlyList<ContractValueBinding> a, IReadOnlyList<ContractValueBinding> b) =>
            a.Count == b.Count && a.Zip(b).All(p => SameValue(p.First, p.Second));
        static bool SameValue(ContractValueBinding a, ContractValueBinding b) =>
            a.Definition.Type == b.Definition.Type && Equals(a.Type, b.Type) && a.Min == b.Min && a.Max == b.Max && a.Options.SequenceEqual(b.Options);
    }

    private void LowerContractDispatch(Func<ImmutableArray<PathSegment>, IrPlace> receiver, ContractDispatch dispatch, IrLocalPlace[] slots,
        ImmutableArray<IrStmt>.Builder body, ImmutableArray<IrVariable>.Builder locals, int invalidArgument, int invalidRange,
        int invalidValue, ref int nextLabel)
    {
        var wire = new IrExpr[dispatch.Parameters.Count];
        var slot = 0;
        for (var i = 0; i < wire.Length; i++)
        {
            var parameter = dispatch.Parameters[i];
            var value = new IrLoad(slots[slot]);
            Require(body, new IrUnary(IrUnaryOp.IsFinite, value, IrTypes.Bool), invalidArgument);
            if (parameter.Type is not BuiltinTypeSymbol { IsReal: true })
                RequireWhole(body, value, invalidValue);
            if (parameter.Definition.Type == ContractValueType.Date)
            {
                var days = new IrBinary(IrBinaryOp.Div, value, D(86_400_000), IrTypes.Double);
                RequireWhole(body, days, invalidValue);
            }

            if (ContractCatalog.WireRange(parameter) is { } range)
                RequireRange(body, value, range.Min, range.Max, invalidRange);
            wire[i] = value;
            slot++;
        }

        if (dispatch.OrderedTemperatureRange)
            Require(body, new IrBinary(IrBinaryOp.Le, wire[0], wire[1], IrTypes.Bool), invalidRange);

        // Prepare the arguments of every target before the first call or assignment. A group can have different underlying
        // enum values and different Takt types for the same contract parameter.
        var calls = new List<IrStmt>();
        for (var i = 0; i < dispatch.Calls.Count; i++)
        {
            var call = dispatch.Calls[i];
            var args = ImmutableArray.CreateBuilder<IrExpr>();
            for (var p = 0; p < call.Parameters.Count; p++)
            {
                var parameter = call.Parameters[p];
                var value = wire[p];
                if (parameter.Type is EnumTypeSymbol)
                {
                    var type = MapType(parameter.Type, call.Location);
                    var converted = new IrLocalPlace($"e{dispatch.Entry.Id}_{i}_{p}", type);
                    locals.Add(new IrVariable(converted.Name, converted.Type));
                    var done = nextLabel++;
                    foreach (var option in dispatch.Parameters[p].Options)
                    {
                        var next = nextLabel++;
                        Require(body, new IrBinary(IrBinaryOp.Eq, value, D(option.Value), IrTypes.Bool), next);
                        var target = parameter.Options.Single(o => o.Code == option.Code);
                        body.Add(new IrAssign(converted, new IrConst(type, target.Value)));
                        body.Add(new IrJump(done));
                        body.Add(new IrLabel(next));
                    }
                    body.Add(new IrJump(invalidValue));
                    body.Add(new IrLabel(done));
                    args.Add(new IrLoad(converted));
                    continue;
                }

                // A single call has the limits already checked above; a member of a group can have narrower ones.
                if (ContractCatalog.WireRange(parameter) is { } range
                    && !(ContractCatalog.WireRange(dispatch.Parameters[p]) is { } known && known.Min >= range.Min && known.Max <= range.Max))
                    RequireRange(body, value, range.Min, range.Max, invalidRange);
                var convertedValue = ConvertWire(value, parameter, call.Location);
                if (convertedValue.Type == IrTypes.Float && ContractCatalog.WireRange(parameter) is { } limits
                    && !(ExactReal(limits.Min) && ExactReal(limits.Max)))
                {
                    // Rounding can cross a limit that REAL cannot represent (0.1); it never crosses one that it can.
                    // Narrow once and validate the actual REAL before any group member runs.
                    var real = new IrLocalPlace($"real{dispatch.Entry.Id}_{i}_{p}", IrTypes.Float);
                    locals.Add(new IrVariable(real.Name, real.Type));
                    body.Add(new IrAssign(real, convertedValue));
                    convertedValue = new IrLoad(real);
                    RequireRange(body, new IrConvert(convertedValue, IrTypes.Double), limits.Min, limits.Max, invalidRange);
                }
                args.Add(convertedValue);
            }

            if (call.Method is { } method)
            {
                calls.Add(new IrEval(new IrCall(MethodName(method), receiver(call.Receiver), args.ToImmutable(), IrTypes.Void)));
                continue;
            }

            var write = call.Write!;
            var argument = call.Constant.ValueKind == JsonValueKind.Undefined ? args[0] : ConstantWire(call.Constant, write.Value, call.Location);
            switch (write.Member)
            {
                case GlobalSymbol global:
                    calls.Add(new IrAssign(ExportGlobalPlace(global), argument));
                    break;
                case FieldSymbol field:
                    calls.Add(new IrAssign(FieldPlace(receiver(call.Receiver), field, call.Location), argument));
                    break;
                case PropertySymbol { Setter: { } setter }:
                    calls.Add(new IrEval(new IrCall(MethodName(setter), receiver(call.Receiver), [argument], IrTypes.Void)));
                    break;
            }
        }
        body.AddRange(calls);
    }

    private static bool ExactReal(double limit) => limit is double.MinValue or double.MaxValue || (float)limit == limit;

    private static void Require(ImmutableArray<IrStmt>.Builder body, IrExpr condition, int failure) =>
        body.Add(new IrJumpIfFalse(condition, failure));

    private static void RequireWhole(ImmutableArray<IrStmt>.Builder body, IrExpr value, int failure) =>
        Require(body, new IrBinary(IrBinaryOp.Eq, new IrUnary(IrUnaryOp.FloorDouble, value, IrTypes.Double), value, IrTypes.Bool), failure);

    private static void RequireRange(ImmutableArray<IrStmt>.Builder body, IrExpr value, double min, double max, int failure)
    {
        if (min > double.MinValue) Require(body, new IrBinary(IrBinaryOp.Ge, value, D(min), IrTypes.Bool), failure);
        if (max < double.MaxValue) Require(body, new IrBinary(IrBinaryOp.Le, value, D(max), IrTypes.Bool), failure);
    }

    private IrExpr ConvertWire(IrExpr value, ContractValueBinding binding, SourceSpan location)
    {
        var target = MapType(binding.Type, location);
        return binding.Definition.Type switch
        {
            ContractValueType.Bool => new IrBinary(IrBinaryOp.Ne, value, D(0), IrTypes.Bool),
            ContractValueType.Date or ContractValueType.DateTime =>
                new IrConvert(new IrBinary(IrBinaryOp.Div, value, D(1000), IrTypes.Double), target),
            _ => target == IrTypes.Double ? value : new IrConvert(value, target, Explicit: true),
        };
    }

    private IrExpr ConstantWire(JsonElement value, ContractValueBinding binding, SourceSpan location)
    {
        var target = MapType(binding.Type, location);
        switch (binding.Definition.Type)
        {
            case ContractValueType.Bool:
                return new IrConst(target, value.GetBoolean());
            case ContractValueType.Enum:
                return new IrConst(target, binding.Options.Single(option => option.Code == value.GetString()).Value);
            case ContractValueType.Time:
                return new IrConst(target, (long)TimeOnly.Parse(value.GetString()!, CultureInfo.InvariantCulture).ToTimeSpan().TotalMilliseconds);
            case ContractValueType.Date or ContractValueType.DateTime:
                return new IrConst(target, (DateTime.Parse(value.GetString()!, CultureInfo.InvariantCulture) - DateTime.UnixEpoch).TotalSeconds);
            default:
                var number = value.GetDouble();
                return new IrConst(target, binding.Type is BuiltinTypeSymbol { IsReal: true } ? (object)number : (long)number);
        }
    }

}
