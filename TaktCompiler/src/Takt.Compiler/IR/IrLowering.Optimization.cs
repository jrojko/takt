using System.Collections.Immutable;
using Takt.Compiler.Binding;
using Takt.Compiler.Exports;
using Takt.Compiler.Symbols;
using Takt.Syntax.Text;
using Takt.Syntax.Ast;

namespace Takt.Compiler.IR;

public sealed partial class IrLowering
{
    /// <summary>
    /// O08: resolve an immutable scalar port on a statically identifiable instance. The pointer
    /// and its normal initialization stay in the ABI for accesses whose instance is not known.
    /// </summary>
    private IrPlace? StaticPortTarget(BoundVariableAccess access, PortSymbol port, IrPlace self, SourceSpan at)
    {
        // Checked on the symbol first: MapType reports types it cannot map (a reference array without a length,
        // e.g. ref IVal[]), and an optional pass must not reject a program the plain build accepts.
        if (!ScalarPortType(port.Type) || MapType(port.Type, at) is not IrScalarType
            || IecExported(port.Owner)) return null;

        IrPlace enclosing;
        BoundInitializer? binding;
        if (access.Receiver is null && port.Owner.IsProgram)
        {
            enclosing = self;
            binding = port.Initializer;
        }
        else if (access.Receiver is { } receiver
            && InstanceDeclaration(receiver) is { } declaration)
        {
            enclosing = ReceiverPlace(declaration.Parent, self, at, null);
            binding = declaration.Initializer?.Members.FirstOrDefault(m => ReferenceEquals(m.Member, port))?.Value;
        }
        else return null;

        return BoundTarget(binding, enclosing, at);
    }

    /// <summary>The fixed place a port bound by <paramref name="binding"/> in <paramref name="enclosing"/> designates, or null.</summary>
    private IrPlace? BoundTarget(BoundInitializer? binding, IrPlace enclosing, SourceSpan at)
    {
        if (binding is not BoundReferenceInitializer reference || !StaticTarget(reference.Target)
            || !StableAddress(enclosing)) return null;

        var target = PlaceOf(reference.Target, enclosing, null, at);
        return StableAddress(target) ? target : null;
    }

    /// <summary>The declaration whose values the export copies: its owner, its initializer and the pointers bound to export cells.</summary>
    private sealed record ExportedInstance(IrPlace Enclosing, BoundObjectInitializer? Initializer, IReadOnlyDictionary<FieldSymbol, IrPublicCell> Cells);

    /// <summary>Set while the export reads one instance: unlike in a method, the instance behind <c>this</c> is known.</summary>
    private ExportedInstance? _exported;

    private Dictionary<string, Dictionary<FieldSymbol, IrPublicCell>>? _exportedCells;

    private ExportedInstance? FindExportedInstance(ComponentTypeSymbol program, ImmutableArray<PathSegment> path)
    {
        if (!_c.Options.Optimizations.HasFlag(OptimizationPasses.StaticReferences) || path.Length < 2) return null;
        var (enclosing, owner) = InstancePlace(program, path.RemoveAt(path.Length - 1));
        var field = owner.Fields.Single(f => f.Name == path[^1].Name);
        if (IecExported(owner) || field.Type is ComponentTypeSymbol type && IecExported(type)) return null;
        var index = path[^1].Index ?? 0;
        var initializer = field.Initializer switch
        {
            BoundArrayInitializer array => index < array.Elements.Length ? array.Elements[index] as BoundObjectInitializer : null,
            var single => single as BoundObjectInitializer,
        };
        _exportedCells ??= _exportBindings.Where(b => !IsFullBlock(b.Field)).GroupBy(b => PublicExports.Format(b.Instance), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToDictionary(b => b.Field, b => b.Cell), StringComparer.Ordinal);
        return new(enclosing, initializer, _exportedCells.GetValueOrDefault(PublicExports.Format(path)) ?? []);
    }

    /// <summary>O08 in the export: the target of a port of the exported instance; a data structure as well as a scalar.</summary>
    private IrPlace? ExportedPort(PortSymbol port)
    {
        if (_exported is not { } instance || !ScalarPortType(port.Type) && port.Type is not StructTypeSymbol
            || instance.Initializer?.Members.FirstOrDefault(m => ReferenceEquals(m.Member, port))?.Value is not { } binding) return null;
        var target = BoundTarget(binding, instance.Enclosing, port.Location);
        return target?.Type is IrScalarType or IrStructType { IsData: true } ? target : null;
    }

    /// <summary>O08 in the export: the cell of a field stored in the export, read without its pointer.</summary>
    private IrPublicPlace? ExportedCell(FieldSymbol field) => _exported?.Cells.TryGetValue(field, out var cell) is true && cell.Type is IrScalarType
        ? new IrPublicPlace(cell.Path, cell.Type) : null;

    /// <summary>O08 in the export: the value of a <c>readonly</c> field, which only its declaration sets.</summary>
    internal IrConst? ExportedConstant(FieldSymbol field)
    {
        if (_exported is not { } instance || field.IsWritable || IsIndirect(field) || MapType(field.Type, field.Location) is not IrScalarType) return null;
        var value = instance.Initializer?.Members.FirstOrDefault(m => ReferenceEquals(m.Member, field))?.Value ?? field.Initializer;
        return value is BoundValueInitializer { Value: { ConstantValue: not null } constant } ? Constant(constant, field.Location) : null;
    }

    /// <summary>The owning field and initializer of a directly declared component or fixed array element.</summary>
    private static (FieldSymbol Field, BoundExpression? Parent, BoundObjectInitializer? Initializer)? InstanceDeclaration(BoundExpression expression)
    {
        if (expression is BoundVariableAccess { Variable: FieldSymbol { Type: ComponentTypeSymbol } field } direct
            && !IecExported(field.Owner)
            && (direct.Receiver is null || InstanceDeclaration(direct.Receiver) is not null))
            return (field, direct.Receiver, field.Initializer as BoundObjectInitializer);

        if (expression is BoundElementAccess
            {
                Array: BoundVariableAccess { Variable: FieldSymbol { Type: ArrayTypeSymbol { Element: ComponentTypeSymbol, Length: { } length } } array } access,
                Index.ConstantValue: long index,
            } && index >= 0 && index < length && !IecExported(array.Owner)
            && (access.Receiver is null || InstanceDeclaration(access.Receiver) is not null))
        {
            var init = array.Initializer as BoundArrayInitializer;
            return (array, access.Receiver, init is not null && index < init.Elements.Length
                ? init.Elements[(int)index] as BoundObjectInitializer : null);
        }

        return null;
    }

    private static bool ScalarPortType(TypeSymbol type) => type switch
    {
        BuiltinTypeSymbol { Kind: not (BuiltinKind.String or BuiltinKind.Void) } => true,
        EnumTypeSymbol or NominalScalarTypeSymbol => true,
        _ => false,
    };

    private static bool IecExported(ComponentTypeSymbol type) =>
        SemanticAnalyzer.HasAttribute(type.Attributes, SemanticAnalyzer.IecExportAttribute);

    private static bool StaticTarget(BoundExpression expression) => expression switch
    {
        BoundVariableAccess { Variable: FieldSymbol or GlobalSymbol or StructFieldSymbol or IecVariableSymbol or IecFbMemberSymbol } variable =>
            variable.Receiver is null || StaticTarget(variable.Receiver),
        BoundElementAccess { Array.Type: ArrayTypeSymbol { Length: not null }, Index.ConstantValue: long } element =>
            StaticTarget(element.Array),
        _ => false,
    };

    private static bool StableAddress(IrPlace place) => place switch
    {
        IrThisPlace or IrRootPlace or IrGlobalPlace or IrExternPlace or IrPublicPlace => true,
        IrFieldPlace field => StableAddress(field.Base),
        IrElementPlace { Array.Type: IrArrayType, Index: IrConst } element => StableAddress(element.Array),
        _ => false,
    };

    /// <summary>
    /// O09: the computed representation of this port always returns the same
    /// constant. Forwarded computed bindings are included in PossibleInputGetters.
    /// Keep the reference representation dynamic.
    /// </summary>
    internal IrConst? ConstantComputedInput(PortSymbol? port, IrType type)
    {
        if (!_c.Options.Optimizations.HasFlag(OptimizationPasses.InstanceSpecialization)
            || port is null || ExternalInstantiationPossible(port.Owner)
            || type is not IrScalarType || port.PossibleInputGetters.Count == 0)
            return null;

        var first = ConstantGetterValue(port.PossibleInputGetters.First());
        return first is not null && first.Type == type
            && port.PossibleInputGetters.All(g => ConstantGetterValue(g) is { } value && SameGetterConstant(first, value))
            ? first : null;
    }

    private readonly Dictionary<PortSymbol, bool> _pureConstantInputs = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// A boolean port may be read lazily only when every possible binding is a constant getter
    /// or a stable location in internal memory. This excludes computed code, forwarded references,
    /// external I/O and targets with a run-time index. The closed program must own all instances.
    /// </summary>
    internal bool PureConstantInput(PortSymbol port)
    {
        if (_pureConstantInputs.TryGetValue(port, out var known)) return known;
        return _pureConstantInputs[port] = Prove();

        bool Prove()
        {
            if (port.RefKind != RefKind.In || port.Owner.IsProgram || ConstantComputedInput(port, IrTypes.Bool) is null)
                return false;

            var declarations = _c.Types.SelectMany(t => t.Fields)
                .Where(field => ReferenceEquals(InstanceType(field.Type), port.Owner)).ToArray();
            if (declarations.Length == 0) return false;

            foreach (var field in declarations)
            {
                if (field.Type is ComponentTypeSymbol)
                {
                    if (!PureBinding(field.Initializer as BoundObjectInitializer)) return false;
                }
                else if (field.Type is ArrayTypeSymbol { Length: { } length }
                    && field.Initializer is BoundArrayInitializer array && array.Elements.Length == length)
                {
                    if (!array.Elements.All(element => PureBinding(element as BoundObjectInitializer))) return false;
                }
                else return false;
            }
            return true;
        }

        bool PureBinding(BoundObjectInitializer? initializer) =>
            (initializer?.Members.FirstOrDefault(m => ReferenceEquals(m.Member, port))?.Value) switch
            {
                BoundComputedInput computed => ConstantGetterValue(computed.Getter) is not null,
                BoundReferenceInitializer reference => InternalMemory(reference.Target),
                _ => false,
            };

        static bool InternalMemory(BoundExpression expression) => expression switch
        {
            BoundVariableAccess { Receiver: null, Variable: GlobalSymbol { IsExtern: false } or FieldSymbol } => true,
            BoundVariableAccess { Receiver: { } receiver, Variable: FieldSymbol or StructFieldSymbol } =>
                InternalMemory(receiver),
            BoundElementAccess { Array.Type: ArrayTypeSymbol { Length: not null }, Index.ConstantValue: long } element =>
                InternalMemory(element.Array),
            _ => false,
        };
    }

    private HashSet<ComponentTypeSymbol>? _externallyInstantiated;

    internal bool ExternalInstantiationPossible(ComponentTypeSymbol owner)
    {
        if (_c.IsLibrary) return true;
        if (_externallyInstantiated is null)
        {
            // An externally allocated IEC type can also contain nested Takt components.
            var types = _c.Types.Where(IecExported).ToHashSet();
            var pending = new Queue<ComponentTypeSymbol>(types);
            while (pending.TryDequeue(out var parent))
                foreach (var field in parent.Fields)
                    if (InstanceType(field.Type) is { } child && types.Add(child)) pending.Enqueue(child);
            _externallyInstantiated = types;
        }
        return _externallyInstantiated.Contains(owner);
    }

    private static ComponentTypeSymbol? InstanceType(TypeSymbol type) => type switch
    {
        ComponentTypeSymbol component => component,
        ArrayTypeSymbol { Element: ComponentTypeSymbol component } => component,
        _ => null,
    };

    /// <summary>Coalesce identical constant-return getters of one owner without changing their binding representation.</summary>
    private MethodSymbol SharedConstantGetter(MethodSymbol getter)
    {
        if (!_c.Options.Optimizations.HasFlag(OptimizationPasses.InstanceSpecialization)
            || getter.Owner is not ComponentTypeSymbol owner || ExternalInstantiationPossible(owner)
            || ConstantGetterValue(getter) is not { } constant)
            return getter;

        return owner.InputGetters.First(g => ConstantGetterValue(g) is { } value && SameGetterConstant(constant, value));
    }

    private IrConst? ConstantGetterValue(MethodSymbol getter) =>
        getter.Body is { Statements: [BoundReturn { Value: { ConstantValue: not null } value }] }
        && value is not BoundVariableAccess && MapType(value.Type, value.Syntax.Span) is IrScalarType
            ? Constant(value, value.Syntax.Span) : null;

    private static bool SameGetterConstant(IrConst a, IrConst b) => a.Type == b.Type
        && (a.Value is double x && b.Value is double y
            ? BitConverter.DoubleToInt64Bits(x) == BitConverter.DoubleToInt64Bits(y)
            : Equals(a.Value, b.Value));

    internal readonly record struct InstanceVariant(bool Condition, PortSymbol? Input, bool? Computed, MethodSymbol? Getter = null);

    private readonly Dictionary<(MethodSymbol Method, InstanceVariant Variant), string> _specializedMethods = [];

    /// <summary>
    /// O09: two code variants for a first branch with an immutable per-instance predicate.
    /// The variant retains the type layout, the same receiver and all implicit state slots.
    /// </summary>
    internal string? SpecializedInstanceMethod(MethodSymbol method, BoundExpression receiver)
    {
        if (InstanceDeclaration(receiver) is not { } instance || ConfigurationBranch(method) is not { } branch
            || ConfigurationValue(branch.Condition, method, instance.Initializer) is not bool condition)
            return null;

        return SpecializedMethod(method, branch, Variant(method, instance.Initializer, condition));
    }

    internal (BoundIf Branch, InstanceVariant[] Values)? SpecializedArrayConfiguration(MethodSymbol method, BoundExpression collection)
    {
        if (ConfigurationBranch(method) is not { } branch
            || collection is not BoundVariableAccess
            {
                Variable: FieldSymbol { Type: ArrayTypeSymbol { Element: ComponentTypeSymbol, Length: { } count } } array,
            } access
            || count is < 1 or > 64 || IecExported(array.Owner)
            || access.Receiver is { } receiver && InstanceDeclaration(receiver) is null)
            return null;

        var init = array.Initializer as BoundArrayInitializer;
        var values = new InstanceVariant[count];
        for (var i = 0; i < count; i++)
        {
            var element = init is not null && i < init.Elements.Length ? init.Elements[i] as BoundObjectInitializer : null;
            if (ConfigurationValue(branch.Condition, method, element) is not bool condition) return null;
            values[i] = Variant(method, element, condition);
        }

        return (branch, values);
    }

    private BoundIf? ConfigurationBranch(MethodSymbol method)
    {
        if (!method.ReturnsVoid || method.Parameters.Count != 0
            || method.Owner is not ComponentTypeSymbol owner
            || ImplementedInterfaceMethod(method) is not null
            || IecExported(owner))
            return null;

        return method.Body?.Statements.FirstOrDefault() as BoundIf;
    }

    private static bool? ConfigurationValue(BoundExpression expression, MethodSymbol method, BoundObjectInitializer? initializer)
    {
        if (expression is BoundVariableAccess access) return FieldValue(access) as bool?;
        if (expression is BoundUnary { Operator: UnaryOperator.Not, Operand: BoundVariableAccess negated })
            return FieldValue(negated) is bool value ? !value : null;

        if (expression is BoundBinary { Operator: BinaryOperator.Equal or BinaryOperator.NotEqual } comparison)
        {
            var field = comparison.Left as BoundVariableAccess;
            var constant = comparison.Right.ConstantValue;
            if (field is null)
            {
                field = comparison.Right as BoundVariableAccess;
                constant = comparison.Left.ConstantValue;
            }

            if (field is not null && FieldValue(field) is { } configured
                && configured is bool or long && constant is bool or long)
            {
                var equal = Equals(configured, constant);
                return comparison.Operator == BinaryOperator.Equal ? equal : !equal;
            }
        }

        return null;

        object? FieldValue(BoundVariableAccess access)
        {
            if (access is not { Receiver: null, Variable: FieldSymbol { IsWritable: false } field }
                || !ReferenceEquals(field.Owner, method.Owner) || field.Attributes.Count != 0)
                return null;

            // A declaration is the only supported source of a configuration value. Do not infer
            // zero from uninitialized storage, and do not assume readonly alone is a constant.
            var value = initializer?.Members.FirstOrDefault(m => ReferenceEquals(m.Member, field))?.Value
                ?? field.Initializer;
            return (value as BoundValueInitializer)?.Value.ConstantValue;
        }
    }

    private InstanceVariant Variant(MethodSymbol method, BoundObjectInitializer? initializer, bool condition)
    {
        // Cap the number of variants: specialize the representation of one computed-capable
        // scalar input, when its declaration proves which representation was initialized.
        var ports = ((ComponentTypeSymbol)method.Owner).Ports
            .Where(p => p.CanBeComputed && MapType(p.Type, p.Location) is IrScalarType).Take(2).ToArray();
        if (ports.Length != 1) return new(condition, null, null);

        var port = ports[0];
        var binding = initializer?.Members.FirstOrDefault(m => ReferenceEquals(m.Member, port))?.Value;
        return binding switch
        {
            BoundComputedInput computed => new(condition, port, true, SpecializableGetter(method, condition, port, computed.Getter)),
            BoundReferenceInitializer reference when StaticTarget(reference.Target) => new(condition, port, false),
            _ => new(condition, null, null),
        };
    }

    internal string SpecializedMethod(MethodSymbol method, BoundIf branch, InstanceVariant variant)
    {
        var key = (method, variant);
        if (_specializedMethods.TryGetValue(key, out var known)) return known;
        var input = variant.Computed switch { true => "_computed", false => "_direct", null => "" };
        var getter = variant.Getter is null ? "" : "_g";
        var name = MethodName(method) + "<_spec_" + (variant.Condition ? "true" : "false") + input + getter + ">";
        _specializedMethods.Add(key, name);
        Report.Add("O09", "specialized-variants");
        _functions.Add(new FunctionLowering(this, method, (ComponentTypeSymbol)method.Owner,
            name, branch, variant.Condition, variant.Input, variant.Computed, variant.Getter).Lower());
        return name;
    }
}
