using System.Collections.Immutable;
using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;

namespace Takt.Compiler.IR;

internal sealed partial class FunctionLowering
{
    private readonly Dictionary<LocalSymbol, ComponentTypeSymbol> _interfaceLocalTypes = new(ReferenceEqualityComparer.Instance);

    private ComponentTypeSymbol? KnownInterfaceReceiver(BoundExpression receiver) => receiver switch
    {
        { Type: ComponentTypeSymbol concrete } => concrete,
        BoundVariableAccess { Variable: LocalSymbol local } => _interfaceLocalTypes.GetValueOrDefault(local),
        BoundVariableAccess access => _l.InterfacePortTarget(access),
        _ => null,
    };

    // CAL uses the ordinary method entry, skipping the POP of the virtual entry. The
    // argument block is shared with the interface implementation (including its defaults).
    private static IrCall DirectInterfaceCall(MethodSymbol target, IrPlace slot, ImmutableArray<IrExpr> arguments,
        IrType type, ImmutableArray<int> atRest)
    {
        var receiver = new IrDerefPlace(new IrLoad(new IrFieldPlace(slot, "this", IrTypes.Pointer)),
            new IrStructType(((ComponentTypeSymbol)target.Owner).FullName));
        return new IrCall(IrLowering.MethodName(target), receiver, arguments, type) { AtRest = atRest };
    }
}
