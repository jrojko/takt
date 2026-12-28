using System.Collections.Immutable;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    private readonly HashSet<ConstantSymbol> _evaluatedConstants = [];
    private readonly HashSet<ConstantSymbol> _activeConstants = [];

    private readonly HashSet<ConstantSymbol> _typedConstants = [];
    private readonly HashSet<ConstantSymbol> _typingConstants = [];

    /// <summary>Resolves the type once, also on demand when an array bound reads the constant early (L37).</summary>
    private void ResolveConstantType(ConstantSymbol constant)
    {
        if (_typedConstants.Contains(constant)) return;
        if (!_typingConstants.Add(constant))
        {
            Error(ConstantCycle, constant.Location, constant.Name);
            _typedConstants.Add(constant);
            return;
        }

        var owner = _declaringOwner;
        _declaringOwner = constant.Owner;
        try
        {
            var type = ResolveType(constant.Definition.Type, constant.Context);
            if (!type.IsError && constant.Definition.Elements is not null)
            {
                // D-080: a constant array of numbers in code memory
                if (type is not ArrayTypeSymbol { Length: not null, IsPlain: true, Element: B { IsNumeric: true, Kind: not BuiltinKind.Double } })
                {
                    Error(NotSupported, constant.Definition.Type.Span,
                        $"constant arrays of type '{type.DisplayName}' (use T[N] with T = byte, sbyte, short, ushort, int, uint or float)");
                    type = ErrorTypeSymbol.Instance;
                }
            }
            else if (!type.IsError && type is ArrayTypeSymbol)
            {
                Error(NotSupported, constant.Definition.Type.Span, "a constant array without the initializer [ … ]");
                type = ErrorTypeSymbol.Instance;
            }
            else if (!type.IsError && !type.IsValue)
            {
                Error(NotSupported, constant.Definition.Type.Span, $"constants of type '{type.DisplayName}'");
                type = ErrorTypeSymbol.Instance;
            }

            constant.Type = type;
            _typedConstants.Add(constant);
        }
        finally
        {
            _declaringOwner = owner;
            _typingConstants.Remove(constant);
        }
    }

    private void EvaluateConstant(ConstantSymbol constant, Node site, bool inLocalScope = false)
    {
        if (_activeConstants.Contains(constant))
        {
            Error(ConstantCycle, site.Span, constant.Name);
            return;
        }
        ResolveConstantType(constant);
        if (!_evaluatedConstants.Add(constant) || constant.Type.IsError) return;

        var parent = _ctx;
        if (!inLocalScope) _ctx = new BodyContext { Lookup = constant.Context, This = constant.Owner };
        var wasCompileTime = _ctx.InCompileTimeCondition;
        _ctx.InCompileTimeCondition = true;
        _activeConstants.Add(constant);
        try
        {
            if (constant.Definition.Elements is { } elements)
            {
                EvaluateConstantArray(constant, elements);
                return;
            }

            var expression = constant.Definition.Value!;
            var init = new ExpressionInitializer(expression, expression.Span);
            if (BindDataInitializer(init, constant.Type, constant.Name) is not BoundValueInitializer value) return;
            if (constant.Type is StringTypeSymbol str && ByteString.LengthOf(value.Value.ConstantValue) is int textLength && textLength > str.Capacity)
            {
                // Encoded constants are sized in bytes, excluding the terminator.
                Error(ConstantStringTooLong, expression.Span, constant.Name, str.Capacity);
                return;
            }
            constant.Value = value.Value.ConstantValue;
        }
        finally
        {
            _activeConstants.Remove(constant);
            _ctx.InCompileTimeCondition = wasCompileTime;
            _ctx = parent;
        }
    }

    /// <summary>D-080: the values of a constant array are constant expressions of the element type; the count is the length.</summary>
    private void EvaluateConstantArray(ConstantSymbol constant, ArrayInitializer elements)
    {
        var array = (ArrayTypeSymbol)constant.Type;
        if (elements.Elements.Length != array.Length)
        {
            Error(ConstArrayLength, elements.Span, constant.Name, elements.Elements.Length, array.Length!);
            return;
        }

        var values = ImmutableArray.CreateBuilder<object>();
        foreach (var element in elements.Elements)
        {
            if (element is not ExpressionInitializer expression)
            {
                Error(NotConstant, element.Span, constant.Name);
                return;
            }

            if (BindDataInitializer(expression, array.Element, constant.Name) is not BoundValueInitializer value) return;
            if (value.Value.ConstantValue is not { } folded)
            {
                Error(NotConstant, element.Span, constant.Name);
                return;
            }

            values.Add(folded);
        }

        constant.Value = values.ToImmutable();
    }

    // --- Globals and fields -----------------------------------------------------------------------

    private void BindGlobalInitializer(GlobalSymbol global)
    {
        if (global.Declaration is not GlobalDeclaration { Initializer: { } init } || global.Type.IsError)
        {
            return;
        }

        _ctx = new BodyContext { Lookup = global.Context };
        global.Initializer = BindDataInitializer(init, global.Type, global.Name);
    }

    private void BindFieldInitializer(ComponentTypeSymbol owner, FieldSymbol field)
    {
        _ctx = new BodyContext { Lookup = owner.Context, This = owner, InitField = field };
        var init = field.Declaration.Initializer;
        switch (field.Type)
        {
            case { IsError: true }:
                return;

            case ComponentTypeSymbol component:
                field.Initializer = BindInstanceInitializer(component, init, field.Name, field.Declaration.Name);
                return;

            case ArrayTypeSymbol { Element: ComponentTypeSymbol component, Length: { } n }:
                if (init is null)
                {
                    for (var i = 0; i < n; i++)
                    {
                        BindInstanceInitializer(component, null, $"{field.Name}[{i}]", field.Declaration.Name);
                    }

                    return;
                }

                if (init is not ArrayInitializer arr)
                {
                    Error(CannotConvert, init.Span, "initializer", field.Type.DisplayName);
                    return;
                }

                if (arr.Elements.Length != n)
                {
                    Error(ArrayInitLength, arr.Span, arr.Elements.Length, field.Name, n);
                }

                field.Initializer = new BoundArrayInitializer(arr, [.. arr.Elements.Select((e, i) =>
                    (BoundInitializer?)BindInstanceInitializer(component, e, $"{field.Name}[{i}]", field.Declaration.Name) ?? new BoundArrayInitializer(e, []))]);
                return;

            case IecFbTypeSymbol fb:
                if (init is not null)
                {
                    Error(NotSupported, init.Span, $"initializers of IEC function block instances ('{fb.Name}')");
                }

                return;

            default:
                if (init is not null)
                {
                    field.Initializer = BindDataInitializer(init, field.Type, field.Name);
                }

                return;
        }
    }

    /// <summary>Default value of a Takt struct field (D-049): constant, like the initial value of a data member.</summary>
    private void BindStructFieldDefault(StructTypeSymbol owner, StructFieldSymbol field)
    {
        if (field.Declaration?.Initializer is not { } init || field.Type.IsError) return;
        _ctx = new BodyContext { Lookup = owner.Context! };
        field.Initializer = BindDataInitializer(init, field.Type, $"{owner.Name}.{field.Name}");
    }

    /// <summary>
    /// Constant initial value of a scalar, a struct (<c>{ field = value, … }</c>, D-049) or a fixed array of them.
    /// </summary>
    private BoundInitializer? BindDataInitializer(Initializer init, TypeSymbol type, string name)
    {
        // D-054: a multi-dimensional array is initialised row by row with nested lists, [[1, 2, 3], [4, 5, 6]]
        if (init is ArrayInitializer nested && type is ArrayTypeSymbol { Rank: > 1 } md)
        {
            var flat = ImmutableArray.CreateBuilder<Initializer>();
            if (!FlattenRows(nested, md.Dimensions, 0, name, flat)) return null;
            init = new ArrayInitializer(flat.ToImmutable(), nested.Span);
        }

        switch (init, type)
        {
            case (ObjectInitializer oi, StructTypeSymbol st):
            {
                foreach (var attribute in oi.Attributes)
                    Error(AttributeTarget, attribute.Name.Span, attribute.Name.FullName, "a struct initializer");
                var members = ImmutableArray.CreateBuilder<BoundStructFieldInitializer>();
                var seen = new HashSet<StructFieldSymbol>();
                foreach (var mi in oi.Members)
                {
                    if (st.LookupField(mi.Name.Text) is not { } field)
                    {
                        Error(NoMemberToInit, mi.Name.Span, st.DisplayName, mi.Name.Text);
                        continue;
                    }

                    if (!seen.Add(field))
                    {
                        Error(DuplicateMemberInit, mi.Name.Span, mi.Name.Text);
                        continue;
                    }

                    if (field.Type.IsError) continue;
                    if (BindDataInitializer(mi.Value, field.Type, $"{name}.{field.Name}") is { } value)
                    {
                        members.Add(new BoundStructFieldInitializer(mi, field, value));
                    }
                }

                return new BoundStructInitializer(oi, members.ToImmutable());
            }

            case (ArrayInitializer ai, ArrayTypeSymbol { Element: StructTypeSymbol element, Length: { } length }):
            {
                if (ai.Elements.Length != length)
                {
                    Error(ArrayInitLength, ai.Span, ai.Elements.Length, name, length);
                }

                var elements = ImmutableArray.CreateBuilder<BoundInitializer>();
                for (var i = 0; i < ai.Elements.Length; i++)
                {
                    elements.Add(BindDataInitializer(ai.Elements[i], element, $"{name}[{i}]") ?? new BoundStructInitializer(ai.Elements[i], []));
                }

                return new BoundArrayInitializer(ai, elements.ToImmutable());
            }

            case (ExpressionInitializer ei, StructTypeSymbol st):
                BindValue(ei.Expression);
                Error(NotConstant, ei.Span, $"{name} (a struct is initialised with {{ field = value, … }})");
                return null;

            case (ExpressionInitializer ei, { IsValue: true }):
            {
                var value = Convert(BindValue(ei.Expression), type, ei.Expression);
                if (value.Type.IsError) return null;
                if (value.ConstantValue is null)
                {
                    Error(NotConstant, ei.Span, name);
                    return null;
                }

                return new BoundValueInitializer(ei, value);
            }

            case (ArrayInitializer ai, ArrayTypeSymbol { Element: { IsValue: true } element, Length: { } n }):
            {
                if (ai.Elements.Length != n)
                {
                    Error(ArrayInitLength, ai.Span, ai.Elements.Length, name, n);
                }

                var elements = ImmutableArray.CreateBuilder<BoundInitializer>();
                for (var i = 0; i < ai.Elements.Length; i++)
                {
                    var bound = BindDataInitializer(ai.Elements[i], element, $"{name}[{i}]");
                    if (bound is not null) elements.Add(bound);
                }

                return new BoundArrayInitializer(ai, elements.ToImmutable());
            }

            case (ObjectInitializer oi, _):
                Error(ObjectInitOnNonComponent, oi.Span, type.DisplayName);
                return null;

            default:
                Error(CannotConvert, init.Span, init is ArrayInitializer ? "array initializer" : "initializer", type.DisplayName);
                return null;
        }
    }

    /// <summary>Elements of nested row lists in row order; every level must have the length of its dimension.</summary>
    private bool FlattenRows(ArrayInitializer list, ImmutableArray<ArrayDimension> dims, int level, string name, ImmutableArray<Initializer>.Builder flat)
    {
        if (level < dims.Length - 1 && list.Elements.FirstOrDefault(e => e is not ArrayInitializer) is { } notRow)
        {
            Error(CannotConvert, notRow.Span, "value", $"a row of {dims.Length - level - 1} dimension(s) (write [ … ])");
            return false;
        }

        if (list.Elements.Length != dims[level].Length)
        {
            Error(ArrayInitLength, list.Span, list.Elements.Length, name, dims[level].Length);
            return false;
        }

        if (level == dims.Length - 1)
        {
            flat.AddRange(list.Elements);
            return true;
        }

        foreach (var row in list.Elements)
        {
            if (row is not ArrayInitializer inner)
            {
                Error(CannotConvert, row.Span, "value", $"a row of {dims.Length - level - 1} dimension(s) (write [ … ])");
                return false;
            }

            if (!FlattenRows(inner, dims, level + 1, name, flat)) return false;
        }

        return true;
    }

    /// <summary>
    /// Initializer of a component instance: binds every reference member and optional constant data
    /// members. Every port must be bound (spec § 4). <paramref name="instanceName"/> is used in messages.
    /// </summary>
    private BoundObjectInitializer? BindInstanceInitializer(ComponentTypeSymbol component, Initializer? init, string instanceName, Identifier site)
    {
        var bound = new Dictionary<string, BoundMemberInitializer>(StringComparer.Ordinal);
        BoundObjectInitializer? result = null;

        switch (init)
        {
            case null:
                break;
            case ObjectInitializer oi:
            {
                // D-099: only the export attributes may precede an instance initializer; ContractBindings reads them.
                foreach (var attribute in oi.Attributes.Where(a => a.Name.FullName is not (Exports.EntityContracts.Expose
                             or Exports.EntityContracts.Split or Exports.EntityContracts.Fast or Exports.EntityContracts.Slow)))
                    Error(AttributeTarget, attribute.Name.Span, attribute.Name.FullName, "an instance initializer");
                var members = ImmutableArray.CreateBuilder<BoundMemberInitializer>();
                foreach (var mi in oi.Members)
                {
                    var member = component.LookupMember(mi.Name.Text);
                    if (member is not VariableSymbol variable)
                    {
                        Error(NoMemberToInit, mi.Name.Span, component.FullName, mi.Name.Text);
                        continue;
                    }

                    RecordEditorSymbolUse(mi.Name.Span, variable);
                    if (bound.ContainsKey(variable.Name))
                    {
                        Error(DuplicateMemberInit, mi.Name.Span, mi.Name.Text);
                        continue;
                    }

                    var value = variable switch
                    {
                        PortSymbol port => BindPortBinding(port, mi.Value),
                        FieldSymbol f when f.Type is ComponentTypeSymbol or ArrayTypeSymbol { Element: ComponentTypeSymbol } or IecFbTypeSymbol =>
                            NestedInstanceInit(f, mi),
                        FieldSymbol f when !f.Type.IsError => BindDataInitializer(mi.Value, f.Type, $"{instanceName}.{f.Name}"),
                        _ => null,
                    };

                    if (value is not null)
                    {
                        var m = new BoundMemberInitializer(mi, variable, value);
                        bound[variable.Name] = m;
                        members.Add(m);
                    }
                    else
                    {
                        // Still mark as "seen" so that a failed binding does not add TK3001 on top.
                        bound[variable.Name] = new BoundMemberInitializer(mi, variable, new BoundArrayInitializer(mi, []));
                    }
                }

                result = new BoundObjectInitializer(oi, members.ToImmutable());
                break;
            }
            default:
                Error(init is ExpressionInitializer ? ComponentCopy : ObjectInitOnNonComponent, init.Span, component.FullName);
                return null;
        }

        foreach (var port in component.Ports.Where(p => !bound.ContainsKey(p.Name)))
        {
            Error(UnboundReference, site.Span, port.Name, component.FullName, instanceName);
        }

        return result ?? new BoundObjectInitializer(site, []);
    }

    /// <summary>D-021: ports of nested instances are bound where the nested instance is declared.</summary>
    private BoundInitializer? NestedInstanceInit(FieldSymbol field, MemberInitializer mi)
    {
        Error(NotSupported, mi.Name.Span,
            $"initializing the nested instance '{field.Name}' from outside (bind its references in the declaring type; design decision D-021)");
        return null;
    }

    private BoundInitializer? BindPortBinding(PortSymbol port, Initializer value)
    {
        if (port.Type.IsError)
        {
            return null;
        }

        if (port.Type is ArrayTypeSymbol at)
        {
            if (value is not ArrayInitializer arr)
            {
                Error(ReferenceArrayInit, value.Span, port.Name);
                return null;
            }

            if (at.Length is { } n && arr.Elements.Length != n)
            {
                Error(ArrayInitLength, arr.Span, arr.Elements.Length, port.Name, n);
            }

            var elements = ImmutableArray.CreateBuilder<BoundInitializer>();
            for (var i = 0; i < arr.Elements.Length; i++)
            {
                if (arr.Elements[i] is not ExpressionInitializer ei)
                {
                    Error(BindingNeedsSymbol, arr.Elements[i].Span, $"{port.Name}[{i}]");
                    continue;
                }

                if (BindPortElement(port, at.Element, ei, $"{port.Name}[{i}]") is { } element) elements.Add(element);
            }

            return new BoundArrayInitializer(arr, elements.ToImmutable());
        }

        if (value is not ExpressionInitializer single)
        {
            Error(BindingNeedsSymbol, value.Span, port.Name);
            return null;
        }

        return BindPortElement(port, port.Type, single, port.Name);
    }

    private readonly List<(PortSymbol Destination, PortSymbol Source, SourceSpan Span, bool Explicit)> _inputForwards = [];

    private BoundInitializer? BindPortElement(PortSymbol port, TypeSymbol type, ExpressionInitializer element, string name)
    {
        var expression = element.Expression;
        if (port.RefKind != RefKind.In || !(type.IsScalar || type is StringTypeSymbol)
            || expression is UnaryExpression { Operator: UnaryOperator.AddressOf })
        {
            var reference = BindReferenceTarget(expression, type, port.RefKind, name, staticContext: true);
            return reference is null ? null : Reference(reference);
        }

        var previous = _ctx;
        var owner = previous.This!;
        var span = expression.Span;
        var getterName = new Identifier($"<input>.{previous.InitField?.Name}.{port.Name}_{owner.InputGetters.Count + 1}", span);
        var getter = new MethodSymbol(new MethodSignature(null, getterName, [], span), owner, null) { ReturnType = type };
        var firstSite = _dependencySites.Count;
        _ctx = new BodyContext { Lookup = previous.Lookup, This = owner, Callable = getter };
        var value = BindValue(expression);
        _ctx = previous;
        if (value.Type.IsError) return null;

        // Keep the existing binding for a stable, type-identical location. A dynamic index
        // is evaluated on each read, as are property accesses, conversions and other values.
        if (value is BoundVariableAccess or BoundElementAccess && !HasNonConstantIndex(value)
            && IsAddressableInputSource(value))
        {
            if (ReferenceCompatible(value.Type, type))
            {
                _dependencySites.RemoveRange(firstSite, _dependencySites.Count - firstSite);
                CheckBindingOrder(value);
                return Reference(value);
            }
            if (!TypeRules.CanConvert(value, type))
            {
                Error(BindingTypeMismatch, span, name, type.DisplayName, DescribeExpr(expression), value.Type.DisplayName);
                return null;
            }
        }

        value = Convert(value, type, expression);
        if (value.Type.IsError) return null;
        getter.Body = new BoundBlock(expression, [new BoundReturn(expression, value)]);
        owner.InputGetters.Add(getter);
        port.PossibleInputGetters.Add(getter);
        return new BoundComputedInput(element, getter);

        BoundReferenceInitializer Reference(BoundExpression target)
        {
            if (InputSource(target) is { } source)
                _inputForwards.Add((port, source, expression.Span,
                    expression is UnaryExpression { Operator: UnaryOperator.AddressOf }));
            return new BoundReferenceInitializer(element, target);
        }
    }

    private static bool IsAddressableInputSource(BoundExpression value) => value switch
    {
        BoundElementAccess element => IsAddressableInputSource(element.Array),
        BoundVariableAccess { Receiver: { } receiver } => IsAddressableInputSource(receiver),
        BoundVariableAccess => true,
        _ => false,
    };

    private void ClassifyForwardedInputs()
    {
        // A forwarding slot has to carry the same representation as its source, regardless
        // of the order in which the source and destination types were declared.
        bool changed;
        do
        {
            changed = false;
            foreach (var (destination, source, _, explicitlyAddressed) in _inputForwards)
            {
                if (explicitlyAddressed || destination == source) continue;
                var previousCount = destination.PossibleInputGetters.Count;
                destination.PossibleInputGetters.UnionWith(source.PossibleInputGetters);
                changed |= destination.PossibleInputGetters.Count != previousCount;
            }
        } while (changed);

        foreach (var (_, source, span, explicitlyAddressed) in _inputForwards)
            if (explicitlyAddressed && source.CanBeComputed)
                Error(AddressOfMisuse, span, $"input '{source.Name}' can be computed and has no data address");

        foreach (var type in _c.Types.Where(type => HasAttribute(type.Attributes, IecExportAttribute)))
            foreach (var port in type.Ports.Where(port => port.CanBeComputed))
                Error(IecExportMember, port.Location, type.FullName,
                    $"computed input '{port.Name}' has no IEC adapter representation");
    }

    private static PortSymbol? InputSource(BoundExpression value) => value switch
    {
        BoundVariableAccess { Variable: PortSymbol { RefKind: RefKind.In } port } => port,
        BoundElementAccess { Array: BoundVariableAccess { Variable: PortSymbol { RefKind: RefKind.In } port } } => port,
        _ => null,
    };

    // --- Reference targets ------------------------------------------------------------------------

    /// <summary>
    /// Target of a reference binding (port, reference array element, ref local). Accepts a named variable,
    /// member or array element, optionally prefixed by <c>&amp;</c> (spec § 4). Checks type identity,
    /// writability for <c>out</c>/<c>ref</c>, constant indices and declaration order in static initializers.
    /// </summary>
    private BoundExpression? BindReferenceTarget(Expression expression, TypeSymbol expected, RefKind kind, string referenceName, bool staticContext)
    {
        var inner = expression is UnaryExpression { Operator: UnaryOperator.AddressOf } amp ? amp.Operand : expression;
        if (inner is not (NameExpression or MemberAccessExpression or IndexExpression))
        {
            if (expression is UnaryExpression { Operator: UnaryOperator.AddressOf })
            {
                Error(AddressOfMisuse, expression.Span, "'&' can only take a reference to a named variable, member or array element");
            }
            else
            {
                Error(BindingNeedsSymbol, expression.Span, referenceName);
            }

            if (inner is not LiteralExpression) BindValue(inner);
            return null;
        }

        var target = BindValue(inner);
        if (target.Type.IsError || expected.IsError)
        {
            return null;
        }

        if (target is not (BoundVariableAccess or BoundElementAccess))
        {
            Error(BindingNeedsSymbol, expression.Span, referenceName);
            return null;
        }

        if (staticContext && HasNonConstantIndex(target))
        {
            Error(BindingNeedsSymbol, expression.Span, $"{referenceName} (array index of a static binding must be constant)");
            return null;
        }

        // A13/A14: an array of implementations bound where one reference to the interface is expected.
        if (expected is InterfaceSymbol contract && target.Type is ArrayTypeSymbol { IsPlain: true } group
            && group.Element is ComponentTypeSymbol or InterfaceSymbol && ReferenceCompatible(group.Element, contract))
        {
            if (staticContext) CheckBindingOrder(target);
            return BindGroupAdapter(inner, target, group, contract, referenceName);
        }

        if (!ReferenceCompatible(target.Type, expected))
        {
            Error(BindingTypeMismatch, expression.Span, referenceName, expected.DisplayName, DescribeExpr(inner), target.Type.DisplayName);
            return null;
        }

        if (kind is RefKind.Out or RefKind.Ref && (expected.IsValue || expected is StructTypeSymbol) && WhyNotWritable(target) is not null)
        {
            Error(NotWritable, expression.Span, DescribeExpr(inner), kind.ToString().ToLowerInvariant(), referenceName);
            return null;
        }

        if (staticContext)
        {
            CheckBindingOrder(target);
        }

        return target;
    }

    private static bool ReferenceCompatible(TypeSymbol actual, TypeSymbol expected) => expected switch
    {
        InterfaceSymbol i => actual is ComponentTypeSymbol c ? c.Interfaces.Contains(i) : actual == i,
        _ => actual.IsSameType(expected),
    };

    private static bool HasNonConstantIndex(BoundExpression e) => e switch
    {
        BoundElementAccess a => a.Index.ConstantValue is null || HasNonConstantIndex(a.Array),
        BoundGroupAdapter g => HasNonConstantIndex(g.Items),
        BoundVariableAccess { Receiver: { } r } => HasNonConstantIndex(r),
        _ => false,
    };

    /// <summary>
    /// A binding that reads a reference of a sibling instance (<c>other.port</c>) needs that sibling's
    /// references to be initialised first, i.e. declared earlier (spec § 6, D-013). A reference member of the root
    /// program (A15) is bound in declaration order too, so every use of it must come after its declaration.
    /// </summary>
    private void CheckBindingOrder(BoundExpression target)
    {
        var current = (Symbol?)_ctx.InitField ?? _ctx.InitPort;
        if (current is null || _ctx.This is not { } owner)
        {
            return;
        }

        PortSymbol? port = null;
        for (var e = target; e is not null;)
        {
            switch (e)
            {
                case BoundVariableAccess { Variable: PortSymbol dependency, Receiver: { } receiver }:
                    port = dependency;
                    e = receiver;
                    break;
                case BoundVariableAccess { Receiver: null, Variable: FieldSymbol sibling }
                    when port is not null && sibling.Owner == owner:
                {
                    var members = owner.Members;
                    if (IndexOf(members, sibling) >= IndexOf(members, current))
                    {
                        Error(BindingOrder, target.Syntax.Span, $"reference '{port.Name}' of '{sibling.Name}'", $"'{sibling.Name}'");
                    }

                    return;
                }
                case BoundVariableAccess { Receiver: null, Variable: PortSymbol programReference } when owner.IsProgram:
                {
                    var members = owner.Members;
                    if (IndexOf(members, programReference) >= IndexOf(members, current))
                    {
                        Error(BindingOrder, target.Syntax.Span, $"program reference '{programReference.Name}'", $"'{programReference.Name}'");
                    }

                    return;
                }
                case BoundVariableAccess v:
                    e = v.Receiver;
                    break;
                case BoundElementAccess a:
                    e = a.Array;
                    break;
                default:
                    return;
            }
        }
    }

    /// <summary>A15: <c>ref ILighting[] ground = [&amp;kitchen, &amp;living];</c> in the root program.</summary>
    private void BindProgramReference(ComponentTypeSymbol program, PortSymbol port)
    {
        _ctx = new BodyContext { Lookup = program.Context, This = program, InitPort = port };
        port.Initializer = BindPortBinding(port, port.Declaration.Initializer!);
    }

    private static int IndexOf(IReadOnlyList<Symbol> list, Symbol item)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], item)) return i;
        }

        return -1;
    }

    // --- Whole program: recursion and call depth -------------------------------------------------

    private void CheckCalls()
    {
        var exported = _c.Types.Where(type => HasAttribute(type.Attributes, IecExportAttribute)).ToHashSet();
        _c.Dependencies = new Analysis.DependencyBuilder(_c, _dependencySites, _dependencyAliases, exported).Build();
        _d.AddRange(_c.Dependencies.Diagnostics.Select(d => d.Diagnostic)
            .Where(d => d.Code != DependencyOpaque.Code).Distinct());
    }
}
