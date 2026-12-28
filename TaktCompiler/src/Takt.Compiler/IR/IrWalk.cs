namespace Takt.Compiler.IR;

public static class IrWalk
{
    /// <summary>
    /// Calls <paramref name="expression"/> and <paramref name="place"/> for every expression and place of a statement,
    /// nested ones included. An unknown node is an error: the passes that remove code (O03) or share storage (O10) must
    /// not silently miss a use.
    /// </summary>
    public static void Statement(IrStmt statement, Action<IrExpr> expression, Action<IrPlace> place)
    {
        switch (statement)
        {
            case IrAssign a:
                Place(a.Target);
                Expr(a.Value);
                break;
            case IrAppendStringLiteral a:
                Place(a.Target);
                Place(a.PrefixLength);
                Expr(a.Suffix);
                break;
            case IrAppendStringVariable a:
                Place(a.Target);
                Place(a.PrefixLength);
                Place(a.Source);
                break;
            case IrAppendStringValue a:
                Place(a.Target);
                Place(a.PrefixLength);
                Expr(a.Value);
                break;
            case IrEval e:
                Expr(e.Expression);
                break;
            case IrJumpIfFalse j:
                Expr(j.Condition);
                break;
            case IrReturn r:
                if (r.Value is not null) Expr(r.Value);
                break;
            case IrInitArray init:
                Place(init.Target);
                break;
            case IrLabel or IrJump or IrSourceLine:
                break;
            default:
                throw new InvalidOperationException(statement.GetType().Name);
        }

        void Place(IrPlace p)
        {
            place(p);
            switch (p)
            {
                case IrFieldPlace f:
                    Place(f.Base);
                    break;
                case IrElementPlace e:
                    Place(e.Array);
                    Expr(e.Index);
                    break;
                case IrDerefPlace d:
                    Expr(d.Pointer);
                    if (d.BitPointer is { } bit) Expr(bit);
                    break;
                case IrPublicArrayPlace array:
                    if (array.Index is { } index) Expr(index);
                    break;
                case IrGlobalPlace or IrExternPlace or IrPublicPlace or IrThisPlace or IrRootPlace or IrLocalPlace
                    or IrParamPlace or IrStructZeroPlace or IrConstArrayPlace:
                    break;
                default:
                    throw new InvalidOperationException(p.GetType().Name);
            }
        }

        void Expr(IrExpr e)
        {
            expression(e);
            switch (e)
            {
                case IrConst or IrMethodLabel:
                    break;
                case IrLoad l:
                    Place(l.Place);
                    break;
                case IrAddressOf a:
                    Place(a.Place);
                    break;
                case IrUnary u:
                    Expr(u.Operand);
                    break;
                case IrBinary b:
                    Expr(b.Left);
                    Expr(b.Right);
                    break;
                case IrConvert c:
                    Expr(c.Operand);
                    break;
                case IrIndexCheck ic:
                    Expr(ic.Operand);
                    break;
                case IrEdge edge:
                    Expr(edge.Operand);
                    break;
                case IrStringConcat c:
                    foreach (var part in c.Parts) Expr(part);
                    break;
                case IrStringOp op:
                    foreach (var argument in op.Arguments) Expr(argument);
                    break;
                case IrStringSuffix suffix:
                    Expr(suffix.Source);
                    Expr(suffix.Offset);
                    break;
                case IrCall c:
                    if (c.Receiver is not null) Place(c.Receiver);
                    foreach (var argument in c.Arguments) Expr(argument);
                    break;
                case IrInterfaceCall ic:
                    Place(ic.Reference);
                    foreach (var argument in ic.Arguments) Expr(argument);
                    break;
                case IrIecFbCall fb:
                    Place(fb.Instance);
                    if (fb.InstanceAddress is not null) Expr(fb.InstanceAddress);
                    foreach (var input in fb.Inputs) Expr(input.Value);
                    break;
                case IrIecInstanceInit init:
                    Place(init.Instance);
                    break;
                case IrIecFnCall fn:
                    foreach (var argument in fn.Arguments) Expr(argument.Value);
                    break;
                default:
                    throw new InvalidOperationException(e.GetType().Name);
            }
        }
    }
}
