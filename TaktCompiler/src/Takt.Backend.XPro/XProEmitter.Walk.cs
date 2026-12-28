using Takt.Compiler.IR;

namespace Takt.Backend.XPro;

public sealed partial class XProEmitter
{
    private static void Walk(IrStmt statement, Action<IrExpr> expression, Action<IrPlace> place) =>
        IrWalk.Statement(statement, expression, place);
}
