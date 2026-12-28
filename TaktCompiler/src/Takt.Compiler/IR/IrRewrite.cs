namespace Takt.Compiler.IR;

/// <summary>Rebuilds a statement with other places; the counterpart of <see cref="IrWalk"/>, an unknown node is an error too.</summary>
internal static class IrRewrite
{
    /// <summary><paramref name="replace"/> gets every place, the outer one first; null keeps it and goes on inside.</summary>
    internal static IrStmt Places(IrStmt statement, Func<IrPlace, IrPlace?> replace)
    {
        return statement switch
        {
            IrAssign a => a with { Target = Place(a.Target), Value = Expr(a.Value) },
            IrAppendStringLiteral a => a with { Target = Place(a.Target) },
            IrAppendStringVariable a => a with { Target = Place(a.Target), Source = Place(a.Source) },
            IrAppendStringValue a => a with { Target = Place(a.Target), Value = Expr(a.Value) },
            IrEval e => e with { Expression = Expr(e.Expression) },
            IrJumpIfFalse j => j with { Condition = Expr(j.Condition) },
            IrReturn { Value: { } value } r => r with { Value = Expr(value) },
            IrReturn or IrInitArray or IrLabel or IrJump or IrSourceLine => statement,
            _ => throw new InvalidOperationException(statement.GetType().Name),
        };

        IrPlace Place(IrPlace place) => IrRewrite.Place(place, replace);
        IrExpr Expr(IrExpr expression) => IrRewrite.Expr(expression, replace);
    }

    internal static IrPlace Place(IrPlace whole, Func<IrPlace, IrPlace?> replace)
    {
        return Place(whole);

        IrExpr Expr(IrExpr expression) => IrRewrite.Expr(expression, replace);

        IrPlace Place(IrPlace place) => replace(place) ?? place switch
        {
            IrFieldPlace f => f with { Base = Place(f.Base) },
            IrElementPlace e => e with { Array = Place(e.Array), Index = Expr(e.Index) },
            IrDerefPlace d => d with { Pointer = Expr(d.Pointer), BitPointer = d.BitPointer is { } bit ? Expr(bit) : null },
            IrPublicArrayPlace a => a with { Index = a.Index is { } index ? Expr(index) : null },
            IrGlobalPlace or IrExternPlace or IrPublicPlace or IrThisPlace or IrRootPlace or IrLocalPlace or IrParamPlace
                or IrStructZeroPlace or IrConstArrayPlace => place,
            _ => throw new InvalidOperationException(place.GetType().Name),
        };
    }

    private static IrExpr Expr(IrExpr whole, Func<IrPlace, IrPlace?> replace)
    {
        return Expr(whole);

        IrPlace Place(IrPlace place) => IrRewrite.Place(place, replace);

        IrExpr Expr(IrExpr expression) => expression switch
        {
            IrConst or IrMethodLabel => expression,
            IrLoad l => new IrLoad(Place(l.Place)),
            IrAddressOf a => new IrAddressOf(Place(a.Place)),
            IrUnary u => u with { Operand = Expr(u.Operand) },
            IrBinary b => b with { Left = Expr(b.Left), Right = Expr(b.Right) },
            IrConvert c => c with { Operand = Expr(c.Operand) },
            IrIndexCheck i => i with { Operand = Expr(i.Operand) },
            IrEdge e => e with { Operand = Expr(e.Operand) },   // the state is a member of the instance
            IrStringConcat c => c with { Parts = [.. c.Parts.Select(Expr)] },
            IrStringOp o => o with { Arguments = [.. o.Arguments.Select(Expr)] },
            IrStringSuffix s => s with { Source = Expr(s.Source), Offset = Expr(s.Offset) },
            IrCall c => c with { Receiver = c.Receiver is { } receiver ? Place(receiver) : null, Arguments = [.. c.Arguments.Select(Expr)] },
            IrInterfaceCall c => c with { Reference = Place(c.Reference), Arguments = [.. c.Arguments.Select(Expr)] },
            IrIecFbCall c => c with
            {
                Instance = Place(c.Instance),
                InstanceAddress = c.InstanceAddress is { } address ? Expr(address) : null,
                Inputs = [.. c.Inputs.Select(i => (i.Input, Expr(i.Value)))],
            },
            IrIecInstanceInit i => i with { Instance = Place(i.Instance) },
            IrIecFnCall c => c with { Arguments = [.. c.Arguments.Select(a => (a.Input, Expr(a.Value)))] },
            _ => throw new InvalidOperationException(expression.GetType().Name),
        };
    }
}
