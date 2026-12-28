using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;

namespace Takt.Compiler.IR;

public sealed partial class IrLowering
{
    /// <summary>The stored selector is known, but the object address may still vary between instances.</summary>
    internal MethodSymbol? UniqueComputedGetter(PortSymbol? port)
    {
        if (!_c.Options.Optimizations.HasFlag(OptimizationPasses.Devirtualization)
            || port is null || ExternalInstantiationPossible(port.Owner)) return null;
        var getters = port.PossibleInputGetters.Select(SharedInputGetter).Distinct().Take(2).ToArray();
        return getters.Length == 1 ? getters[0] : null;
    }

    private readonly Dictionary<MethodSymbol, MethodSymbol> _sharedInputGetters = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<PortSymbol, bool> _alwaysComputedInputs = new(ReferenceEqualityComparer.Instance);

    /// <summary>Reuse getters which evaluate the same bound expression on the same kind of owner.</summary>
    private MethodSymbol SharedInputGetter(MethodSymbol getter)
    {
        getter = SharedConstantGetter(getter);
        if (!_c.Options.Optimizations.HasFlag(OptimizationPasses.Devirtualization)
            || getter.Owner is not ComponentTypeSymbol owner || ExternalInstantiationPossible(owner)
            || getter.Body is not { Statements: [BoundReturn { Value: { } value }] }
            || MapType(value.Type, value.Syntax.Span) is not IrScalarType)
            return getter;
        if (_sharedInputGetters.TryGetValue(getter, out var existing)) return existing;
        return _sharedInputGetters[getter] = owner.InputGetters.FirstOrDefault(candidate =>
            candidate.Body is { Statements: [BoundReturn { Value: { } other }] } && SameExpression(value, other)) ?? getter;
    }

    // Only structural cases with known evaluation semantics. In particular, reactive
    // operators have distinct state slots and are deliberately outside this comparison.
    private static bool SameExpression(BoundExpression? a, BoundExpression? b)
    {
        if (a is null || b is null) return a is null && b is null;
        if (!ReferenceEquals(a.Type, b.Type)) return false;
        return (a, b) switch
        {
            (BoundLiteral x, BoundLiteral y) => x.Value is double real && y.Value is double other
                ? BitConverter.DoubleToInt64Bits(real) == BitConverter.DoubleToInt64Bits(other) : Equals(x.Value, y.Value),
            (BoundVariableAccess x, BoundVariableAccess y) => ReferenceEquals(x.Variable, y.Variable) && SameExpression(x.Receiver, y.Receiver),
            (BoundPropertyAccess x, BoundPropertyAccess y) => ReferenceEquals(x.Property, y.Property) && SameExpression(x.Receiver, y.Receiver),
            (BoundCall x, BoundCall y) => x.Arguments.IsEmpty && y.Arguments.IsEmpty && ReferenceEquals(x.Callee, y.Callee)
                && SameExpression(x.Receiver, y.Receiver),
            (BoundUnary x, BoundUnary y) => x.Operator == y.Operator && SameExpression(x.Operand, y.Operand),
            (BoundBinary x, BoundBinary y) => x.Operator == y.Operator && SameExpression(x.Left, y.Left) && SameExpression(x.Right, y.Right),
            (BoundConversion x, BoundConversion y) => x.IsExplicit == y.IsExplicit && SameExpression(x.Operand, y.Operand),
            (BoundElementAccess x, BoundElementAccess y) => SameExpression(x.Array, y.Array) && SameExpression(x.Index, y.Index),
            _ => false,
        };
    }

    /// <summary>Prove that the zero selector (data address) is impossible for this input.</summary>
    internal bool AlwaysComputedInput(PortSymbol? port)
    {
        if (!_c.Options.Optimizations.HasFlag(OptimizationPasses.Devirtualization) || port is null
            || ExternalInstantiationPossible(port.Owner)) return false;
        if (_alwaysComputedInputs.TryGetValue(port, out var existing)) return existing;
        return _alwaysComputedInputs[port] = Prove();

        bool Prove()
        {
            if (port.Owner.IsProgram) return port.Initializer is BoundComputedInput;
            var found = false;
            foreach (var field in _c.Types.SelectMany(t => t.Fields).Where(f => ReferenceEquals(InstanceType(f.Type), port.Owner)))
            {
                found = true;
                if (field.Type is ComponentTypeSymbol)
                {
                    if (!Computed(field.Initializer as BoundObjectInitializer)) return false;
                }
                else if (field.Type is ArrayTypeSymbol { Length: { } count }
                    && field.Initializer is BoundArrayInitializer array && array.Elements.Length == count)
                {
                    if (!array.Elements.All(element => Computed(element as BoundObjectInitializer))) return false;
                }
                else return false;
            }
            return found;
        }

        bool Computed(BoundObjectInitializer? obj) =>
            obj?.Members.FirstOrDefault(m => ReferenceEquals(m.Member, port))?.Value is BoundComputedInput;
    }

    /// <summary>Proven concrete binding of an immutable interface port. Forwarding of an unknown interface remains dynamic.</summary>
    internal ComponentTypeSymbol? InterfacePortTarget(BoundVariableAccess access)
    {
        if (access.Variable is not PortSymbol port || ExternalInstantiationPossible(port.Owner)) return null;
        if (port.Owner.IsProgram && access.Receiver is null)
            return Concrete(port.Initializer);
        if (access.Receiver is { } receiver && InstanceDeclaration(receiver) is { } instance)
            return Concrete(instance.Initializer?.Members.FirstOrDefault(m => ReferenceEquals(m.Member, port))?.Value);
        if (access.Receiver is not null) return null;

        // The method is shared by all instances of its owner. Only use a concrete type
        // when every declaration of an instance proves the same binding type.
        ComponentTypeSymbol? common = null;
        foreach (var field in _c.Types.SelectMany(t => t.Fields).Where(f => ReferenceEquals(InstanceType(f.Type), port.Owner)))
        {
            IEnumerable<BoundObjectInitializer?> objects = field.Type switch
            {
                ComponentTypeSymbol => [field.Initializer as BoundObjectInitializer],
                ArrayTypeSymbol { Length: { } length } when field.Initializer is BoundArrayInitializer array && array.Elements.Length == length
                    => array.Elements.Select(e => e as BoundObjectInitializer),
                _ => [null],
            };
            foreach (var obj in objects)
            {
                var target = Concrete(obj?.Members.FirstOrDefault(m => ReferenceEquals(m.Member, port))?.Value);
                if (target is null || common is not null && !ReferenceEquals(target, common)) return null;
                common = target;
            }
        }
        return common;

        static ComponentTypeSymbol? Concrete(BoundInitializer? initializer) =>
            initializer is BoundReferenceInitializer { Target.Type: ComponentTypeSymbol component } ? component : null;
    }

    private readonly Dictionary<(MethodSymbol Method, bool Condition, PortSymbol Port), MethodSymbol?> _variantGetters = [];

    // Refine an existing O09 variant only when all its declared computed bindings agree.
    // Do not create a method copy for every getter: the duplicate bodies and calls can cost
    // more time and program memory than the original indirect dispatch on a PLC.
    private MethodSymbol? SpecializableGetter(MethodSymbol method, bool condition, PortSymbol port, MethodSymbol getter)
    {
        if (!_c.Options.Optimizations.HasFlag(OptimizationPasses.Devirtualization)
            || ConfigurationBranch(method) is not { } branch || ExternalInstantiationPossible(port.Owner)
            || UniqueComputedGetter(port) is not null) return null;
        var key = (method, condition, port);
        if (!_variantGetters.TryGetValue(key, out var common))
            _variantGetters[key] = common = Find();
        return ReferenceEquals(common, SharedInputGetter(getter)) ? common : null;

        MethodSymbol? Find()
        {
            MethodSymbol? chosen = null;
            foreach (var field in _c.Types.SelectMany(t => t.Fields).Where(f => ReferenceEquals(InstanceType(f.Type), port.Owner)))
            {
                IEnumerable<BoundObjectInitializer?> objects = field.Type switch
                {
                    ComponentTypeSymbol => [field.Initializer as BoundObjectInitializer],
                    ArrayTypeSymbol { Length: { } length } when field.Initializer is BoundArrayInitializer array && array.Elements.Length == length
                        => array.Elements.Select(e => e as BoundObjectInitializer),
                    _ => [null],
                };
                foreach (var obj in objects)
                {
                    if (ConfigurationValue(branch.Condition, method, obj) != condition
                        || obj?.Members.FirstOrDefault(m => ReferenceEquals(m.Member, port))?.Value is not BoundComputedInput computed)
                        continue;
                    var candidate = SharedInputGetter(computed.Getter);
                    if (chosen is not null && !ReferenceEquals(chosen, candidate)) return null;
                    chosen = candidate;
                }
            }
            return chosen;
        }
    }

    internal MethodSymbol? InterfaceImplementation(MethodSymbol method, ComponentTypeSymbol? concrete)
    {
        if (!_c.Options.Optimizations.HasFlag(OptimizationPasses.Devirtualization) || method.Owner is not InterfaceSymbol contract)
            return null;
        if (concrete is null)
        {
            // Whole-program fallback: include generated group adapters among possible implementations.
            // External IEC instantiation and library builds can supply references outside this proof.
            if (_c.IsLibrary || _c.Types.Any(IecExported)) return null;
            var implementations = _c.Types.Where(t => t.Interfaces.Contains(contract)).Take(2).ToArray();
            if (implementations.Length != 1) return null;
            concrete = implementations[0];
        }
        return concrete.Interfaces.Contains(contract) ? concrete.LookupMember(method.Name) as MethodSymbol : null;
    }
}
