using System.Collections.Immutable;
using System.Globalization;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    private readonly List<(ComponentTypeSymbol Owner, EventHandlerDeclaration Declaration)> _eventHandlers = [];
    private readonly List<(BoundExpression Source, EventHandlerDeclaration Declaration, MethodSymbol Handler)> _pendingHandlers = [];

    /// <summary>A17: the source of a group subscription is an array; the handler subscribes to each element.</summary>
    private static TypeSymbol EventSourceElement(TypeSymbol source) =>
        source is ArrayTypeSymbol { IsPlain: true } array ? array.Element : source;

    private EventSymbol DeclareEvent(LookupContext context, EventDeclaration declaration)
    {
        var symbol = new EventSymbol(declaration.Name, declaration.ReturnType);
        var signature = new MethodSignature(declaration.ReturnType, declaration.Name, declaration.Parameters, declaration.Span);
        ResolveSignature(symbol, signature, context);
        foreach (var parameter in declaration.Parameters.Where(p => p.Mode != ParameterMode.Value))
            Error(EventUse, parameter.Span, "event parameters must be passed by value");
        foreach (var parameter in declaration.Parameters.Where(p => p.Default is not null))
            Error(EventUse, parameter.Span, "event parameters cannot have default values");
        return symbol;
    }

    /// <summary>
    /// Declares the hidden method of every handler. A source path may go through references, so its concrete instance is
    /// known only after the initializers are bound (<see cref="ConnectEventHandlers"/>); the signature comes from the
    /// event of the static type of the path, a component or an interface (E06).
    /// </summary>
    private void DeclareEventHandlers()
    {
        var ordinals = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (owner, declaration) in _eventHandlers)
        {
            foreach (var parameter in declaration.Parameters.Where(p => p.Default is not null))
                Error(EventUse, parameter.Span, "handler parameters cannot have default values");
            if (owner != _c.Program)
            {
                Error(EventUse, declaration.Span, "event handlers must be declared in the root program");
                continue;
            }
            var source = BindEventSource(owner, declaration);
            if (source is null) continue;

            var group = source.Type is ArrayTypeSymbol;
            if (declaration.SourceIndex is { } written_index && !group)
            {
                Error(EventUse, written_index.Span, "an index can be declared only when the event source is an array");
                continue;
            }

            var sourceType = EventSourceElement(source.Type);
            var evt = sourceType switch
            {
                ComponentTypeSymbol component => component.LookupMember(declaration.Event.Text) as EventSymbol,
                InterfaceSymbol contract => contract.LookupEvent(declaration.Event.Text),
                _ => null,
            };
            if (evt is null)
            {
                Error(EventUse, declaration.Event.Span, $"'{sourceType.DisplayName}' has no event '{declaration.Event.Text}'");
                continue;
            }

            var written = $"{EventSourceName(source)}.{evt.Name}";
            var ordinal = ordinals.GetValueOrDefault(written);
            ordinals[written] = ordinal + 1;
            var name = new Identifier($"<event>.{written}.{ordinal}", declaration.Event.Span);
            // A17: the index is the first parameter of the hidden method; the others are the parameters of the event.
            var parameters = declaration.SourceIndex is { } index ? declaration.Parameters.Insert(0, index) : declaration.Parameters;
            var skip = declaration.SourceIndex is null ? 0 : 1;
            var signature = new MethodSignature(evt.DeclaredReturnType, name, parameters, declaration.Span);
            var method = new MethodSymbol(signature, owner,
                new MethodDeclaration([], signature, declaration.Body, declaration.Span));
            _declaringOwner = owner;    // the head sees the constants of the program like any method (TaktFuzz N-022)
            ResolveSignature(method, signature, owner.Context);
            _declaringOwner = null;
            if (skip == 1 && method.Parameters[0].Type is { IsError: false } indexType && indexType != B.Int)
            {
                Error(EventUse, declaration.SourceIndex!.Span, "the index of a group subscription must be 'int'");
                continue;
            }
            if (method.Parameters.Count - skip != evt.Parameters.Count || method.Parameters.Skip(skip).Zip(evt.Parameters).Any(pair =>
                pair.First.Mode != ParameterMode.Value || !pair.First.Type.IsSameType(pair.Second.Type)))
            {
                Error(EventUse, declaration.Event.Span, $"handler parameters must match the value parameter types of event '{evt.Name}'");
                continue;
            }
            owner.TryAddMember(method);
            _pendingHandlers.Add((source, declaration, method));
        }
    }

    /// <summary>
    /// E04: replaces every source path by the owned path of the instance it designates and subscribes the handlers in
    /// declaration order, so different spellings of one instance share one list.
    /// </summary>
    private void ConnectEventHandlers()
    {
        foreach (var (written, declaration, method) in _pendingHandlers)
        {
            var indexed = declaration.SourceIndex is not null;
            if (written.Type is not ArrayTypeSymbol array)
            {
                Subscribe(written, declaration, method, index: null, registered: null);
                continue;
            }

            var errors = _d.Items.Count;
            if (GroupLength(written, array, declaration) is not { } length)
            {
                if (_d.Items.Count == errors && !_d.HasErrors)
                    Error(EventUse, declaration.SourcePath.Span, "the elements of the event source are not known at compile time");
                continue;
            }

            // One group registration names every instance once, otherwise the index would not identify the source.
            var registered = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < length; i++)
            {
                var element = new BoundElementAccess(written.Syntax, array.Element, written,
                    new BoundLiteral(written.Syntax, B.Int, (long)i));
                if (!Subscribe(element, declaration, method, indexed ? i : null, registered)) break;
            }
        }
    }

    private bool Subscribe(BoundExpression written, EventHandlerDeclaration declaration, MethodSymbol method, int? index,
        HashSet<string>? registered)
    {
        var reported = _d.Items.Count;
        var source = ResolveEventInstance(written, null, new HashSet<string>(StringComparer.Ordinal), declaration);
        if (source?.Type is not ComponentTypeSymbol type)
        {
            // An invalid binding is reported at its initializer; a handler must never be dropped silently.
            if (_d.Items.Count == reported && !_d.HasErrors)
                Error(EventUse, declaration.SourcePath.Span, "event source cannot be resolved to an instance at compile time");
            return false;
        }

        if (registered is not null && !registered.Add(EventSourceName(source)))
        {
            Error(EventUse, declaration.SourcePath.Span,
                $"the group contains the instance '{EventSourceName(source).Replace(".<index", "[").Replace(">", "]")}' more than once");
            return false;
        }

        // A missing or different event of an implementation is reported by the interface check.
        if (type.LookupMember(declaration.Event.Text) is not EventSymbol evt
            || SignatureMismatch(method, evt, declaration.SourceIndex is null ? 0 : 1) is not null)
            return true;
        if (HasAttribute(type.Attributes, IecExportAttribute))
        {
            Error(EventUse, declaration.SourcePath.Span, "event handlers cannot bind an [IecExport] component");
            return false;
        }

        evt.Subscriptions.Add((source, method, index));
        return true;
    }

    /// <summary>A17: number of elements of an array source; the one of a <c>ref T[]</c> comes from its binding.</summary>
    private int? GroupLength(BoundExpression source, ArrayTypeSymbol array, EventHandlerDeclaration declaration)
    {
        if (array.Length is { } length) return length;
        if (source is not BoundVariableAccess { Variable: PortSymbol } reference) return null;
        var binding = EventBinding(reference, null, new HashSet<string>(StringComparer.Ordinal), declaration, out _, out _);
        return (binding as BoundArrayInitializer)?.Elements.Length;
    }

    /// <summary>
    /// Owned path (fields and constant elements from the root program) of the instance designated by
    /// <paramref name="path"/>, whose member names are relative to the instance <paramref name="self"/> (null = root).
    /// A reference is replaced by the target of its static binding: it is bound once and never re-bound (spec § 4).
    /// </summary>
    private BoundExpression? ResolveEventInstance(BoundExpression path, BoundExpression? self, HashSet<string> active,
        EventHandlerDeclaration declaration)
    {
        switch (path)
        {
            case BoundVariableAccess { Variable: FieldSymbol } member:
            {
                if (member.Receiver is null) return self is null ? member : member with { Receiver = self };
                var receiver = ResolveEventInstance(member.Receiver, self, active, declaration);
                return receiver is null ? null : member with { Receiver = receiver };
            }
            case BoundVariableAccess { Variable: PortSymbol } reference:
                return FollowEventReference(reference, null, self, active, declaration);
            case BoundElementAccess { Array: BoundVariableAccess { Variable: PortSymbol } references } element
                when element.Index.ConstantValue is long index:
                return FollowEventReference(references, index, self, active, declaration);
            case BoundElementAccess element:
            {
                var array = ResolveEventInstance(element.Array, self, active, declaration);
                return array is null ? null : element with { Array = array };
            }
            case BoundGroupAdapter:
                // A18/E06: a group presented as one component raises no events of its own and forwards none.
                Error(EventUse, declaration.SourcePath.Span,
                    "the event source goes through a reference to a whole group; subscribe to the array itself");
                return null;
            default:
                return null;
        }
    }

    /// <summary>
    /// The static binding of <paramref name="reference"/>. Targets in it are relative to <paramref name="parent"/>;
    /// <paramref name="instance"/> is the instance owning the reference, null for one of the root program (A15).
    /// </summary>
    private BoundInitializer? EventBinding(BoundVariableAccess reference, BoundExpression? self, HashSet<string> active,
        EventHandlerDeclaration declaration, out BoundExpression? parent, out BoundExpression? instance)
    {
        parent = null;
        instance = reference.Receiver is null ? self : ResolveEventInstance(reference.Receiver, self, active, declaration);
        if (instance is null)
        {
            return reference is { Receiver: null, Variable: PortSymbol programReference } && self is null
                ? programReference.Initializer
                : null;
        }

        // The initializer belongs to the field holding the instance; its targets are relative to the parent instance.
        BoundInitializer? initializer = null;
        if (instance is BoundVariableAccess { Variable: FieldSymbol single } access)
        {
            initializer = single.Initializer;
            parent = access.Receiver;
        }
        else if (instance is BoundElementAccess { Array: BoundVariableAccess { Variable: FieldSymbol array } elements } item
            && item.Index.ConstantValue is long position)
        {
            if (array.Initializer is BoundArrayInitializer all && position >= 0 && position < all.Elements.Length)
                initializer = all.Elements[(int)position];
            parent = elements.Receiver;
        }

        return (initializer as BoundObjectInitializer)?.Members
            .FirstOrDefault(m => ReferenceEquals(m.Member, reference.Variable))?.Value;
    }

    private BoundExpression? FollowEventReference(BoundVariableAccess reference, long? index, BoundExpression? self,
        HashSet<string> active, EventHandlerDeclaration declaration)
    {
        var binding = EventBinding(reference, self, active, declaration, out var parent, out var instance);
        if (index is { } element)
        {
            if (binding is not BoundArrayInitializer targets) return null;
            if (element < 0 || element >= targets.Elements.Length)
            {
                Error(EventUse, declaration.SourcePath.Span,
                    $"event source index {element.ToString(CultureInfo.InvariantCulture)} is outside the {targets.Elements.Length.ToString(CultureInfo.InvariantCulture)} element(s) bound to reference '{reference.Variable.Name}'");
                return null;
            }
            binding = targets.Elements[(int)element];
        }
        if (binding is not BoundReferenceInitializer bound) return null;

        var key = $"{(instance is null ? "" : EventSourceName(instance))}.{reference.Variable.Name}.{index}";
        if (!active.Add(key)) return null;
        var result = ResolveEventInstance(bound.Target, parent, active, declaration);
        active.Remove(key);
        return result;
    }

    private BoundExpression? BindEventSource(ComponentTypeSymbol owner, EventHandlerDeclaration declaration)
    {
        if (owner.LookupMember(declaration.Source.Text) is not (FieldSymbol or PortSymbol { Declaration.Initializer: not null }))
        {
            Error(EventUse, declaration.Source.Span, "event source must start at a field of the root program");
            return null;
        }

        var previous = _ctx;
        _ctx = new BodyContext { This = owner, Lookup = owner.Context, InCompileTimeCondition = true };
        var source = BindValue(declaration.SourcePath);
        _ctx = previous;
        if (source.Type.IsError) return null;

        if (EventSourceElement(source.Type) is not (ComponentTypeSymbol or InterfaceSymbol) || !IsStaticEventPath(source))
        {
            Error(EventUse, declaration.SourcePath.Span,
                "event source must identify a component or an array of components through fields, 'ref' references or array elements");
            return null;
        }
        if (HasNonConstantIndex(source))
        {
            Error(EventUse, declaration.SourcePath.Span, "event source indices must be compile-time constants");
            return null;
        }

        return source;
    }

    private static bool IsStaticEventPath(BoundExpression path) => path switch
    {
        BoundVariableAccess { Variable: FieldSymbol or PortSymbol, Receiver: null } => true,
        BoundVariableAccess { Variable: FieldSymbol or PortSymbol, Receiver: { } receiver } => IsStaticEventPath(receiver),
        BoundElementAccess element => IsStaticEventPath(element.Array),
        _ => false,
    };

    private static string EventSourceName(BoundExpression path) => path switch
    {
        BoundVariableAccess { Receiver: null } member => member.Variable.Name,
        BoundVariableAccess member => $"{EventSourceName(member.Receiver!)}.{member.Variable.Name}",
        BoundElementAccess { Index.ConstantValue: long index } element =>
            $"{EventSourceName(element.Array)}.<index{index.ToString(CultureInfo.InvariantCulture)}>",
        _ => throw new InvalidOperationException("Event source must be an owned component path."),
    };

    private BoundExpression BindEmit(Node syntax, Identifier name, ImmutableArray<Argument> values)
    {
        if (_ctx.This?.LookupMember(name.Text) is not EventSymbol evt)
        {
            Error(EventUse, name.Span, $"'emit' requires an event declared by the current component, found '{name.Text}'");
            return new BoundError(syntax);
        }

        var call = new CallExpression(new NameExpression(name, name.Span), values, syntax.Span);
        var arguments = BindArguments(evt, call);
        RecordEdge(evt, syntax);
        return new BoundEmit(syntax, evt, arguments);
    }
}
