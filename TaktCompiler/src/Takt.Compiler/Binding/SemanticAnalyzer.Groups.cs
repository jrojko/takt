using System.Collections.Immutable;
using System.Globalization;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

/// <summary>
/// A13/A14: description of a generated adapter. <see cref="ByReference"/> distinguishes the storage of a reference
/// array (pointers or interface references) from an owned array of instances; <see cref="Array"/> without a length is
/// the slice of a <c>ref T[]</c> member. <see cref="Items"/> stands for that storage in the generated bodies.
/// </summary>
internal sealed record GroupAdapterInfo(InterfaceSymbol Interface, ArrayTypeSymbol Array, bool ByReference, LocalSymbol Items);

internal sealed partial class SemanticAnalyzer
{
    private readonly Dictionary<(InterfaceSymbol, TypeSymbol, bool, int), ComponentTypeSymbol> _adapters = [];

    // Adapters join Compilation.Types only after every body is bound: bindings are created while the types are enumerated.
    private readonly List<ComponentTypeSymbol> _newAdapters = [];

    private const string AggregateAttribute = "Aggregate";

    /// <summary>A11: <c>[Aggregate(any)]</c> on a method of an interface.</summary>
    private void CheckAggregateContracts()
    {
        foreach (var method in _c.Interfaces.SelectMany(i => i.Methods))
        {
            var attribute = method.Signature.Attributes.FirstOrDefault(a => a.Name.FullName == AggregateAttribute);
            if (attribute is null) continue;

            void Report(string reason) => Error(AggregateContract, attribute.Name.Span, method.ToString(), reason);

            if (attribute.Arguments is not [{ Name: null, Value: NameExpression { Name.Text: var name } }])
            {
                Report("requires one of: any, all, min, max, sum");
                continue;
            }

            ArrayAggregate? operation = name switch
            {
                "any" => ArrayAggregate.Any,
                "all" => ArrayAggregate.All,
                "min" => ArrayAggregate.Min,
                "max" => ArrayAggregate.Max,
                "sum" => ArrayAggregate.Sum,
                _ => null,
            };
            if (operation is null)
            {
                Report(name is "none" or "count" or "avg"
                    ? $"cannot use '{name}': a group of groups would not mean the same as the group of all elements (use any, all, min, max or sum)"
                    : "requires one of: any, all, min, max, sum");
                continue;
            }

            if (method.ReturnType.IsError) continue;
            if (method.ReturnsVoid)
            {
                Report("requires a result; a void method is always called for every element");
                continue;
            }

            var valid = operation switch
            {
                ArrayAggregate.Any or ArrayAggregate.All => method.ReturnType == B.Bool,
                // A narrower sum would be cut to the declared result.
                ArrayAggregate.Sum => method.ReturnType is B { Kind: BuiltinKind.Int or BuiltinKind.UInt or BuiltinKind.Float or BuiltinKind.Double },
                _ => method.ReturnType is B { IsNumeric: true },
            };
            if (!valid)
            {
                var expected = operation switch
                {
                    ArrayAggregate.Any or ArrayAggregate.All => "a bool result",
                    ArrayAggregate.Sum => "an int, uint, float or double result",
                    _ => "a numeric result",
                };
                Report($"requires {expected} for '{name}'");
                continue;
            }

            method.GroupAggregate = operation;
        }
    }

    /// <summary>A13: why the interface does not say what a group of its implementations does, or null.</summary>
    private static string? GroupContractGap(InterfaceSymbol iface)
    {
        foreach (var method in iface.Methods)
        {
            if (method.Parameters.Any(p => p.Mode != ParameterMode.Value))
                return $"method '{method.Name}' has a ref or out parameter";
            if (!method.ReturnsVoid && !method.ReturnType.IsError && method.GroupAggregate is null)
                return $"method '{method.Name}' returns a value and has no [Aggregate]";
        }

        return null;
    }

    private BoundExpression? BindGroupAdapter(Expression syntax, BoundExpression items, ArrayTypeSymbol array,
        InterfaceSymbol iface, string referenceName)
    {
        if (items is not BoundVariableAccess { Variable: FieldSymbol or PortSymbol } access)
        {
            Error(BindingNeedsSymbol, syntax.Span, referenceName);
            return null;
        }

        if (GroupContractGap(iface) is { } gap)
        {
            Error(GroupContract, syntax.Span, DescribeExpr(syntax), iface.DisplayName, gap);
            return null;
        }

        var adapter = GroupAdapter(iface, array, access.Variable is PortSymbol);
        return new BoundGroupAdapter(syntax, adapter, items);
    }

    private ComponentTypeSymbol GroupAdapter(InterfaceSymbol iface, ArrayTypeSymbol array, bool byReference)
    {
        var length = array.Length ?? -1;
        var key = (iface, array.Element, byReference, length);
        if (_adapters.TryGetValue(key, out var known)) return known;

        var elementName = array.Element is InterfaceSymbol contract ? contract.FullName : ((ComponentTypeSymbol)array.Element).FullName;
        var name = $"<group.{iface.FullName}.{elementName}{(byReference ? ".ref" : "")}." +
            (length < 0 ? "slice" : length.ToString(CultureInfo.InvariantCulture)) + ">";
        var at = iface.Declaration.Span;
        var declaration = new TypeDeclaration([], new Identifier(name, at), [], [], at);
        var adapter = new ComponentTypeSymbol(declaration, _c.GlobalNamespace, iface.Context);
        var itemsSymbol = new LocalSymbol("<items>", at, isRef: false, isReadOnly: true) { Type = array };
        adapter.Group = new GroupAdapterInfo(iface, array, byReference, itemsSymbol);
        adapter.Interfaces.Add(iface);
        _adapters.Add(key, adapter);
        _newAdapters.Add(adapter);

        foreach (var required in iface.Methods)
        {
            var signature = required.Signature;
            var method = new MethodSymbol(signature, adapter,
                new MethodDeclaration([], signature, new BlockStatement([], signature.Span), signature.Span))
                { ReturnType = required.ReturnType };
            method.Parameters.AddRange(required.Parameters.Select(p => new ParameterSymbol(p.Declaration, p.Ordinal) { Type = p.Type }));
            adapter.TryAddMember(method);
            method.Body = GroupBody(adapter, method, required);
        }

        return adapter;
    }

    /// <summary>
    /// The body is what <c>items.M(a)</c> or <c>any(items.M(a))</c> would bind to, so the lowering of bulk calls and
    /// aggregates (order, short circuit, evaluation of arguments) applies unchanged.
    /// </summary>
    private BoundBlock GroupBody(ComponentTypeSymbol adapter, MethodSymbol method, MethodSymbol required)
    {
        var info = adapter.Group!;
        var at = method.Signature;
        var collection = new BoundVariableAccess(at, null, info.Items);
        var arguments = method.Parameters
            .Select((p, i) => new BoundArgument(new BoundVariableAccess(p.Declaration, null, p), RefKind.None, i))
            .ToImmutableArray();
        // A missing implementation of the element type is reported by the interface check.
        var target = (info.Array.Element as ComponentTypeSymbol)?.LookupMember(required.Name) as MethodSymbol ?? required;

        var previous = _ctx;
        _ctx = new BodyContext { Lookup = adapter.Context, This = adapter, Callable = method };
        RecordEdge(target, at, collection, elements: true);
        _ctx = previous;

        if (required.ReturnsVoid)
        {
            return new BoundBlock(at, [new BoundExpressionStatement(at, new BoundArrayCall(at, collection, target, arguments))]);
        }

        var element = new LocalSymbol("<aggregate element>", at.Span, isRef: false, isReadOnly: true) { Type = info.Array.Element };
        var call = new BoundCall(at, required.ReturnType, new BoundVariableAccess(at, null, element), target, arguments);
        var aggregate = new BoundArrayAggregate(at, required.ReturnType, required.GroupAggregate ?? ArrayAggregate.Any,
            collection, element, call, arguments.IsEmpty ? [] : [call], EmptyFallback: null);
        return new BoundBlock(at, [new BoundReturn(at, aggregate)]);
    }
}
