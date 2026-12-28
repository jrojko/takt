using System.Collections.Immutable;

namespace Takt.Compiler.IR;

internal static partial class IrLocalOptimizer
{
    /// <summary>Reuse pure expressions of nonescaped scalar locals within a basic block.</summary>
    internal static IrFunction CommonSubexpressions(IrFunction function, OptimizationReport? report = null)
    {
        if (function.Body.IsEmpty || function.Locals.IsEmpty) return function;
        var eligible = PrivateScalarLocals(function);
        if (eligible.Count == 0) return function;

        var locals = function.Locals.ToBuilder();
        var names = function.Locals.Select(l => l.Name).ToHashSet(StringComparer.Ordinal);
        var result = ImmutableArray.CreateBuilder<IrStmt>();
        var next = 0;
        foreach (var block in BasicBlocks(function.Body))
        {
            var available = new Dictionary<IrExpr, IrLocalPlace>();
            for (var i = block.Start; i < block.End; i++)
            {
                var original = function.Body[i];
                // A repeated pure expression in a single statement is evaluated once.
                // Values never depend on an escaped local or volatile/nonlocal storage.
                var counts = new Dictionary<IrExpr, int>();
                RewriteValues(original, value => RewriteExpression(value, part =>
                {
                    if (Candidate(part)) counts[part] = counts.GetValueOrDefault(part) + 1;
                    return part;
                }));
                var statement = RewriteValues(original, value => RewriteExpression(value, part =>
                {
                    if (available.TryGetValue(part, out var saved))
                    {
                        report?.Add("O11", "reused-subexpressions");
                        return new IrLoad(saved);
                    }
                    if (counts.GetValueOrDefault(part) < 2 || !Candidate(part)) return part;
                    string name;
                    do { name = $"__cse{next++}"; } while (!names.Add(name));
                    var temp = new IrLocalPlace(name, part.Type);
                    locals.Add(new IrVariable(name, part.Type));
                    eligible.Add(name);
                    result.Add(new IrAssign(temp, part));
                    available.Add(part, temp);
                    report?.Add("O11", "shared-subexpressions");
                    return new IrLoad(temp);
                }));
                result.Add(statement);

                if (statement is IrAssign { Target: IrLocalPlace local } assignment && eligible.Contains(local.Name))
                {
                    foreach (var key in available.Where(entry => entry.Value.Name == local.Name
                        || Reads(entry.Key, local.Name)).Select(entry => entry.Key).ToArray())
                        available.Remove(key);
                    if (Candidate(assignment.Value) && !Reads(assignment.Value, local.Name)
                        && assignment.Value.Type == local.Type)
                        available[assignment.Value] = local;
                }
                else if (statement is not (IrSourceLine or IrLabel))
                {
                    // Calls and other stores are barriers. This also covers special target instructions.
                    available.Clear();
                }
            }
        }
        return function with { Locals = locals.ToImmutable(), Body = result.ToImmutable() };

        bool Candidate(IrExpr expression) => expression is IrBinary or IrUnary && Pure(expression);

        bool Pure(IrExpr expression) => expression switch
        {
            IrLoad { Place: IrLocalPlace local } => eligible.Contains(local.Name) && Scalar(local.Type),
            IrConst constant => Scalar(constant.Type),
            IrUnary { Op: IrUnaryOp.Not or IrUnaryOp.BitNot } unary => Scalar(unary.Type) && Pure(unary.Operand),
            IrBinary { Op: IrBinaryOp.Add or IrBinaryOp.Sub or IrBinaryOp.Mul or IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor } binary
                => Scalar(binary.Type) && Pure(binary.Left) && Pure(binary.Right),
            _ => false,
        };
    }

    private static bool Scalar(IrType type) => type == IrTypes.Int || type == IrTypes.UInt || type == IrTypes.Bool;

    private static bool Reads(IrExpr expression, string name) => expression switch
    {
        IrLoad { Place: IrLocalPlace local } => local.Name == name,
        IrUnary unary => Reads(unary.Operand, name),
        IrBinary binary => Reads(binary.Left, name) || Reads(binary.Right, name),
        _ => false,
    };
}
