using Takt.Compiler.Builtins;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

internal sealed partial class SemanticAnalyzer
{
    private enum ArrayIntrinsic { GetLength, GetLowerBound, GetUpperBound }

    private sealed record RArrayIntrinsic(BoundExpression Receiver, ArrayIntrinsic Intrinsic) : Resolved;

    /// <summary>Resolves the intrinsic shape properties and dimension query methods on arrays.</summary>
    private Resolved? BindArrayMember(MemberAccessExpression syntax, BoundExpression receiver,
        ArrayTypeSymbol array, BuiltinMemberId member, bool allowArrayMethod)
    {
        if (allowArrayMethod && FindArrayElementMethod(array, syntax.Member.Text) is not null) return null;
        RExpr Property(ArrayProperty property) => new(new BoundArrayPropertyAccess(syntax, receiver, property));
        return member switch
        {
            BuiltinMemberId.ArrayLength => Property(ArrayProperty.Length),
            BuiltinMemberId.ArrayRank => Property(ArrayProperty.Rank),
            BuiltinMemberId.ArrayLowerBound => Property(ArrayProperty.LowerBound),
            BuiltinMemberId.ArrayUpperBound => Property(ArrayProperty.UpperBound),
            BuiltinMemberId.ArrayGetLength when allowArrayMethod => new RArrayIntrinsic(receiver, ArrayIntrinsic.GetLength),
            BuiltinMemberId.ArrayGetLowerBound when allowArrayMethod => new RArrayIntrinsic(receiver, ArrayIntrinsic.GetLowerBound),
            BuiltinMemberId.ArrayGetUpperBound when allowArrayMethod => new RArrayIntrinsic(receiver, ArrayIntrinsic.GetUpperBound),
            _ => null,
        };
    }

    private static MethodSymbol? FindArrayElementMethod(ArrayTypeSymbol array, string name) => array.Element switch
    {
        ComponentTypeSymbol component => component.LookupMember(name) as MethodSymbol,
        InterfaceSymbol iface => iface.LookupMethod(name),
        _ => null,
    };

    private BoundExpression BindArrayIntrinsic(CallExpression call, RArrayIntrinsic intrinsic, bool isStatement)
    {
        if (isStatement)
        {
            Error(InvalidStatement, call.Span);
            return new BoundError(call);
        }
        if (call.Arguments.Length != 1)
        {
            Error(ArgumentCount, call.Span, intrinsic.Intrinsic.ToString(), 1, call.Arguments.Length);
            foreach (var extra in call.Arguments) BindValue(extra.Value);
            return new BoundError(call);
        }

        var array = (ArrayTypeSymbol)intrinsic.Receiver.Type;
        var argument = call.Arguments[0];
        var dimension = BindValue(argument.Value);
        if (dimension.Type.IsError) return new BoundError(call);
        if (argument.Kind != ArgumentKind.Positional || dimension.Type is not B { IsInteger: true }
            || dimension.ConstantValue is not long rawDimension || rawDimension < 0 || rawDimension >= array.Rank)
        {
            Error(ArrayDimensionArgument, argument.Span, array.Rank - 1);
            return new BoundError(call);
        }

        var d = array.Dimensions.IsDefaultOrEmpty ? new ArrayDimension(0, array.Length ?? 0) : array.Dimensions[(int)rawDimension];
        var property = intrinsic.Intrinsic switch
        {
            ArrayIntrinsic.GetLength => ArrayProperty.Length,
            ArrayIntrinsic.GetLowerBound => ArrayProperty.LowerBound,
            _ => ArrayProperty.UpperBound,
        };
        if (property == ArrayProperty.Length && array.Length is not null)
            return new BoundLiteral(call, B.Int, (long)d.Length);
        if (property == ArrayProperty.LowerBound)
            return new BoundLiteral(call, B.Int, (long)d.Lower);
        if (property == ArrayProperty.UpperBound && array.Length is not null)
            return new BoundLiteral(call, B.Int, (long)(d.Lower + d.Length - 1));

        return new BoundArrayPropertyAccess(call, intrinsic.Receiver, property);
    }
}
