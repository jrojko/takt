using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Takt.Compiler.Binding;
using Takt.Compiler.Exports;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;

namespace Takt.Compiler.IR;

/// <summary>
/// D-106, D-107: commands Home Assistant and the web write straight into the memory of the PLC. A command qualifies when its setter
/// or method only assigns constants or its parameters to variables whose address is known at compile time, through references too.
/// Everything else, and everything marked <c>[Checked]</c>, goes through the dispatcher (D-090); only those commands have code in it.
/// </summary>
public sealed partial class IrLowering
{
    /// <summary>A static component instance: its type, its path from the program, the initializer that binds its ports, its owner.</summary>
    private sealed record InstanceScope(ComponentTypeSymbol Type, ImmutableArray<PathSegment> Path, BoundObjectInitializer? Initializer,
        InstanceScope? Owner, IrPlace Place);

    /// <summary>The reason a command needs the dispatcher.</summary>
    private sealed class DispatcherNeeded(string reason) : Exception(reason);

    /// <summary>Commands (instance, name) whose variables do not lie next to each other: the backend knows it after the first pass.</summary>
    private readonly IReadOnlySet<(string Instance, string Name)> _scattered;

    private void PlanDirectWrites(ComponentTypeSymbol program)
    {
        for (var i = 0; i < _contractCommands.Count; i++)
        {
            var dispatch = _contractCommands[i];
            CommandEntry entry;
            try
            {
                if (_scattered.Contains((dispatch.Entry.Instance, dispatch.Entry.Name)))
                    throw new DispatcherNeeded(CommandEntry.Scattered);
                entry = dispatch.Entry with { Direct = DirectWrite(program, dispatch) };
            }
            catch (DispatcherNeeded reason)
            {
                entry = dispatch.Entry with { DispatchReason = reason.Message };
            }

            _contractCommands[i] = dispatch with { Entry = entry };
        }

        // The dispatcher computes the element of an array from the id, so its ids run without gaps; the direct commands follow.
        var id = _commandEntries.Count;
        foreach (var direct in new[] { false, true })
            for (var i = 0; i < _contractCommands.Count; i++)
            {
                if (_contractCommands[i].Entry.Direct.IsDefault == direct) continue;
                _contractCommands[i] = _contractCommands[i] with { Entry = _contractCommands[i].Entry with { Id = ++id } };
                if (!direct) _dispatchedContracts.Add(_contractCommands[i]);
            }

        for (var i = 0; i < _commandEntries.Count; i++)
            _commandEntries[i] = _commandEntries[i] with { Entry = _commandEntries[i].Entry with { DispatchReason = "device profile" } };
    }

    private ImmutableArray<IrDirectValue> DirectWrite(ComponentTypeSymbol program, ContractDispatch dispatch)
    {
        if (dispatch.Calls is not [{ } call]) throw new DispatcherNeeded("group of instances");
        if (dispatch.OrderedTemperatureRange) throw new DispatcherNeeded("the order of the temperatures is checked");
        if (call.CheckedBy is { } marked) throw new DispatcherNeeded($"[Checked] on {marked}");
        if (call.Parameters.Any(p => p.Type is StringTypeSymbol)) throw new DispatcherNeeded("text parameter");

        // The value of a parameter: its contract name, or the constant a command writes to a property.
        (string? Parameter, object? Constant) Argument(int index) => call.Constant.ValueKind == JsonValueKind.Undefined
            ? (call.Parameters[index].Definition.Name, null)
            : (null, ((IrConst)ConstantWire(call.Constant, call.Write!.Value, call.Location)).Value);

        CallableSymbol callable;
        switch (call.Write?.Member)
        {
            case GlobalSymbol global:
                return [DirectValue(global.IsExtern ? ExternPlace(global) : ExportGlobalPlace(global), Argument(0))];
            case FieldSymbol field:
                return [DirectValue(FieldCell(Scope(program, call.Receiver), field), Argument(0))];
            case PropertySymbol { Setter: { } setter }:
                callable = setter;
                break;
            default:
                callable = call.Method ?? throw new DispatcherNeeded("the written member has no fixed address");
                break;
        }

        if (callable.Body is null || callable.ConditionalSymbol is not null) throw new DispatcherNeeded("the member has no plain body");
        var scope = Scope(program, call.Receiver);
        var values = ImmutableArray.CreateBuilder<IrDirectValue>();
        foreach (var assignment in Assignments(callable.Body))
        {
            var place = TargetPlace(assignment.Target, scope);
            if (assignment.Value.ConstantValue is not null)
            {
                values.Add(DirectValue(place, (null, Constant(assignment.Value, call.Location).Value)));
                continue;
            }

            if (assignment.Value is not BoundVariableAccess { Receiver: null, Variable: ParameterSymbol { Mode: ParameterMode.Value } parameter })
                throw new DispatcherNeeded("the written value is computed");
            values.Add(DirectValue(place, Argument(parameter.Ordinal)));
        }

        if (values.Count == 0) throw new DispatcherNeeded("nothing is assigned");
        if (values.Count > 1 && values.Any(v => v.Place.Type is IrScalarType { Kind: IrScalar.Bool }))
            throw new DispatcherNeeded("several assignments with a bool");
        return values.ToImmutable();
    }

    private static IrDirectValue DirectValue(IrPlace place, (string? Parameter, object? Constant) value)
    {
        if (place.Type is not IrScalarType) throw new DispatcherNeeded("the target is not a simple value");
        return new IrDirectValue(place, value.Parameter, value.Constant);
    }

    private static IEnumerable<BoundAssignment> Assignments(BoundStatement statement) => statement switch
    {
        BoundBlock block => block.Statements.SelectMany(Assignments),
        BoundExpressionStatement { Expression: BoundAssignment assignment } => [assignment],
        BoundMultiAssignment several => several.Assignments,
        BoundIf or BoundSwitch => throw new DispatcherNeeded("condition"),
        BoundExpressionStatement { Expression: BoundCall or BoundArrayCall or BoundIecFbCall or BoundIecFunctionCall } =>
            throw new DispatcherNeeded("call"),
        _ => throw new DispatcherNeeded("statement other than a plain assignment"),
    };

    /// <summary>The instance at a static path from the program.</summary>
    private InstanceScope Scope(ComponentTypeSymbol program, ImmutableArray<PathSegment> path)
    {
        var scope = new InstanceScope(program, [path[0]], null, null, new IrRootPlace(new IrStructType(program.FullName)));
        foreach (var segment in path.Skip(1))
        {
            var field = scope.Type.Fields.FirstOrDefault(f => f.Name == segment.Name)
                ?? throw new DispatcherNeeded("the instance has no fixed address");
            scope = Child(scope, field, segment.Index);
        }

        return scope;
    }

    private InstanceScope Child(InstanceScope owner, FieldSymbol field, int? index)
    {
        var place = FieldCell(owner, field);
        switch (field.Type)
        {
            case ComponentTypeSymbol type when index is null:
                return new InstanceScope(type, owner.Path.Add(new PathSegment(field.Name)), field.Initializer as BoundObjectInitializer, owner, place);
            case ArrayTypeSymbol { Element: ComponentTypeSymbol type, Length: { } length } when index is { } i && i >= 0 && i < length:
                var elements = (field.Initializer as BoundArrayInitializer)?.Elements ?? [];
                return new InstanceScope(type, owner.Path.Add(new PathSegment(field.Name, i)),
                    i < elements.Length ? elements[i] as BoundObjectInitializer : null, owner, Element(place, i, new IrStructType(type.FullName)));
            default:
                throw new DispatcherNeeded("the instance has no fixed address");
        }
    }

    /// <summary>The storage of a field: in its instance, or the cell its instance points to (D-034, D-089, D-091).</summary>
    private IrPlace FieldCell(InstanceScope scope, FieldSymbol field)
    {
        if (IecExported(field.Owner)) throw new DispatcherNeeded("[IecExport] type");
        var type = MapType(field.Type, field.Location);
        if (!IsIndirect(field)) return new IrFieldPlace(scope.Place, field.Name, type);
        foreach (var (instance, bound, cell) in _exportBindings)
            if (ReferenceEquals(bound, field) && instance.SequenceEqual(scope.Path)) return new IrPublicPlace(cell.Path, type);
        var path = scope.Path.Add(new PathSegment(field.Name));
        return _publics.Cells.Any(cell => cell.Path.SequenceEqual(path)) ? new IrPublicPlace(path, type)
            : throw new DispatcherNeeded($"'{field.Name}' has no fixed address");
    }

    private IrExternPlace ExternPlace(GlobalSymbol global) => global.ExternTarget is { } target
        ? new IrExternPlace(target.Variable.PlcSymbol, MapType(global.Type, global.Location))
        : throw new DispatcherNeeded($"'{global.Name}' has no fixed address");

    /// <summary>The fixed place an expression names, read inside <paramref name="scope"/>.</summary>
    private IrPlace TargetPlace(BoundExpression target, InstanceScope scope)
    {
        switch (target)
        {
            case BoundVariableAccess { Variable: FieldSymbol field } access:
                return FieldCell(InstanceOf(access.Receiver, scope), field);
            case BoundVariableAccess { Variable: PortSymbol port } access:
                var (bound, owner) = PortBinding(port, InstanceOf(access.Receiver, scope));
                return TargetPlace(bound, owner);
            case BoundVariableAccess { Variable: GlobalSymbol { IsExtern: true } global }:
                return ExternPlace(global);
            case BoundVariableAccess { Variable: GlobalSymbol global }:
                return ExportGlobalPlace(global);
            case BoundVariableAccess { Variable: IecVariableSymbol variable }:
                return new IrExternPlace(variable.Variable.PlcSymbol, MapType(variable.Type, target.Syntax.Span));
            case BoundVariableAccess { Variable: StructFieldSymbol field, Receiver: { } receiver }:
                return FieldOf(TargetPlace(receiver, scope), field.Name, MapType(field.Type, target.Syntax.Span));
            case BoundElementAccess { Array: { } array, Index.ConstantValue: long index }:
                var place = TargetPlace(array, scope);
                if (place.Type is not IrArrayType shape || index < 0 || index >= shape.Length) break;
                return ElementOf(place, new IrConst(IrTypes.Int, index), shape.Element, target.Syntax.Span);
            case BoundElementAccess:
                throw new DispatcherNeeded("index known only at run time");
        }

        throw new DispatcherNeeded("the target has no fixed address");
    }

    /// <summary>The instance an expression names: a member of <paramref name="scope"/>, or what a reference is bound to.</summary>
    private InstanceScope InstanceOf(BoundExpression? expression, InstanceScope scope)
    {
        switch (expression)
        {
            case null:
                return scope;
            case BoundVariableAccess { Variable: FieldSymbol field } access:
                return Child(InstanceOf(access.Receiver, scope), field, null);
            case BoundVariableAccess { Variable: PortSymbol port } access:
                var (bound, owner) = PortBinding(port, InstanceOf(access.Receiver, scope));
                return InstanceOf(bound, owner);
            case BoundElementAccess { Array: BoundVariableAccess { Variable: FieldSymbol field } access, Index.ConstantValue: long index }:
                return Child(InstanceOf(access.Receiver, scope), field, (int)index);
            default:
                throw new DispatcherNeeded("the instance has no fixed address");
        }
    }

    /// <summary>What a port of an instance is bound to, and the instance whose names the binding uses.</summary>
    private static (BoundExpression Target, InstanceScope Scope) PortBinding(PortSymbol port, InstanceScope instance)
    {
        var (binding, owner) = instance.Owner is { } parent
            ? (instance.Initializer?.Members.FirstOrDefault(m => ReferenceEquals(m.Member, port))?.Value, parent)
            : (port.Initializer, instance);
        return !port.CanBeComputed && binding is BoundReferenceInitializer reference ? (reference.Target, owner)
            : throw new DispatcherNeeded($"'{port.Name}' is not bound to a fixed address");
    }
}
