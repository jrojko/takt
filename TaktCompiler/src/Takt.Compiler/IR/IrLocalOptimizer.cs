using System.Collections.Immutable;

namespace Takt.Compiler.IR;

/// <summary>Scalar local optimizations. Address-taken storage and nonlocal data retain their original semantics.</summary>
internal static partial class IrLocalOptimizer
{
    private sealed record Block(int Start, int End);

    internal static IrFunction PropagateConstants(IrFunction function, OptimizationReport? report = null)
    {
        if (function.Body.IsEmpty || function.Locals.IsEmpty) return function;

        var eligible = PrivateScalarLocals(function);
        if (eligible.Count == 0) return function;

        var body = function.Body;
        var blocks = BasicBlocks(body);
        var labels = blocks.Select((b, i) => (b, i))
            .Where(item => body[item.b.Start] is IrLabel)
            .ToDictionary(item => ((IrLabel)body[item.b.Start]).Id, item => item.i);
        var incoming = new Dictionary<string, IrConst>?[blocks.Count];
        incoming[0] = new(StringComparer.Ordinal);
        var work = new Queue<int>();
        work.Enqueue(0);

        while (work.TryDequeue(out var number))
        {
            var known = new Dictionary<string, IrConst>(incoming[number]!, StringComparer.Ordinal);
            var block = blocks[number];
            for (var i = block.Start; i < block.End; i++) Update(body[i], known);

            var last = body[block.End - 1];
            switch (last)
            {
                case IrReturn: break;
                case IrJump jump:
                    Merge(labels[jump.Target], known);
                    break;
                case IrJumpIfFalse jump:
                    var condition = Rewrite(jump.Condition, known);
                    if (condition is not IrConst { Value: true }) Merge(labels[jump.Target], known);
                    if (condition is not IrConst { Value: false }) Merge(number + 1, known);
                    break;
                default:
                    Merge(number + 1, known);
                    break;
            }
        }

        var rewritten = ImmutableArray.CreateBuilder<IrStmt>();
        var propagated = 0;
        var resolved = 0;
        for (var number = 0; number < blocks.Count; number++)
        {
            if (incoming[number] is not { } entry) continue;
            var known = new Dictionary<string, IrConst>(entry, StringComparer.Ordinal);
            var block = blocks[number];
            for (var i = block.Start; i < block.End; i++)
            {
                var statement = RewriteValues(body[i], value => Rewrite(value, known, () => propagated++));
                Update(body[i], known);
                switch (statement)
                {
                    case IrJumpIfFalse { Condition: IrConst { Value: true } }:
                        if (body[i] is not IrJumpIfFalse { Condition: IrConst }) resolved++;
                        break;
                    case IrJumpIfFalse { Condition: IrConst { Value: false } } jump:
                        if (body[i] is not IrJumpIfFalse { Condition: IrConst }) resolved++;
                        rewritten.Add(new IrJump(jump.Target));
                        break;
                    default:
                        rewritten.Add(statement);
                        break;
                }
            }
        }

        // A propagation-created constant store into an unread private local is dead.
        // Keep stores whose value might execute a call or trap and every escaped local.
        var reads = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in rewritten)
        {
            var valueOnly = statement is IrAssign { Target: IrLocalPlace } assignment
                ? new IrEval(assignment.Value) : statement;
            IrWalk.Statement(valueOnly, _ => { }, p => { if (p is IrLocalPlace local) reads.Add(local.Name); });
        }
        var result = rewritten.Where(s => s is not IrAssign { Target: IrLocalPlace local, Value: IrConst }
            || !eligible.Contains(local.Name) || reads.Contains(local.Name)).ToImmutableArray();
        report?.Add("O02", "propagated-reads", propagated);
        report?.Add("O02", "resolved-branches", resolved);
        report?.Add("O02", "removed-stores", rewritten.Count - result.Length);
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in result)
            IrWalk.Statement(statement, _ => { }, p => { if (p is IrLocalPlace local) used.Add(local.Name); });

        return function with
        {
            Body = result,
            Locals = [.. function.Locals.Where(l => !eligible.Contains(l.Name) || used.Contains(l.Name))],
        };

        void Update(IrStmt statement, Dictionary<string, IrConst> known)
        {
            if (statement is not IrAssign { Target: IrLocalPlace local } assignment || !eligible.Contains(local.Name))
                return;
            if (Rewrite(assignment.Value, known) is IrConst constant && StoredConstant(local.Type, constant) is { } stored)
                known[local.Name] = stored;
            else known.Remove(local.Name);
        }

        void Merge(int successor, Dictionary<string, IrConst> known)
        {
            if (successor >= blocks.Count) return;
            if (incoming[successor] is not { } destination)
            {
                incoming[successor] = new(known, StringComparer.Ordinal);
                work.Enqueue(successor);
                return;
            }

            // Must analysis: retain a value only when all reachable predecessors agree.
            var removed = destination.Keys.Where(key => !known.TryGetValue(key, out var other)
                || !SameConstant(destination[key], other)).ToArray();
            if (removed.Length == 0) return;
            foreach (var key in removed) destination.Remove(key);
            work.Enqueue(successor);
        }
    }

    private static HashSet<string> PrivateScalarLocals(IrFunction function)
    {
        var eligible = function.Locals.Where(l => l.Type is IrScalarType { IsWide: false })
            .Select(l => l.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var statement in function.Body)
        {
            IrWalk.Statement(statement, expression =>
            {
                if (expression is IrAddressOf { Place: IrLocalPlace local }) eligible.Remove(local.Name);
            }, _ => { });
        }
        return eligible;
    }

    private static List<Block> BasicBlocks(ImmutableArray<IrStmt> body)
    {
        var blocks = new List<Block>();
        var start = 0;
        for (var i = 1; i < body.Length; i++)
        {
            if (body[i] is not IrLabel && body[i - 1] is not (IrJump or IrJumpIfFalse or IrReturn)) continue;
            blocks.Add(new(start, i));
            start = i;
        }
        blocks.Add(new(start, body.Length));
        return blocks;
    }

    // Do not change address subexpressions: replacing a checked dynamic index with a
    // literal can bypass its check. In value expressions the check node stays explicit.
    private static IrStmt RewriteValues(IrStmt statement, Func<IrExpr, IrExpr> rewrite) => statement switch
    {
        IrAssign assignment => assignment with { Value = rewrite(assignment.Value) },
        IrEval eval => eval with { Expression = rewrite(eval.Expression) },
        IrJumpIfFalse branch => branch with { Condition = rewrite(branch.Condition) },
        IrReturn { Value: { } value } ret => ret with { Value = rewrite(value) },
        IrAppendStringValue append => append with { Value = rewrite(append.Value) },
        _ => statement,
    };

    private static IrExpr Rewrite(IrExpr expression, IReadOnlyDictionary<string, IrConst> known, Action? propagated = null) =>
        RewriteExpression(expression, value =>
        {
            if (value is IrLoad { Place: IrLocalPlace local } && known.TryGetValue(local.Name, out var constant))
            {
                propagated?.Invoke();
                return constant;
            }
            return Fold(value);
        });

    private static IrExpr RewriteExpression(IrExpr expression, Func<IrExpr, IrExpr> replace)
    {
        IrExpr Child(IrExpr value) => RewriteExpression(value, replace);
        var result = expression switch
        {
            IrUnary unary => unary with { Operand = Child(unary.Operand) },
            IrBinary binary => binary with { Left = Child(binary.Left), Right = Child(binary.Right) },
            IrConvert conversion => conversion with { Operand = Child(conversion.Operand) },
            IrIndexCheck index => index with { Operand = Child(index.Operand) },
            IrEdge edge => edge with { Operand = Child(edge.Operand) },
            IrCall call => call with { Arguments = [.. call.Arguments.Select(Child)] },
            IrInterfaceCall call => call with { Arguments = [.. call.Arguments.Select(Child)] },
            IrIecFbCall call => call with { Inputs = [.. call.Inputs.Select(arg => (arg.Input, Child(arg.Value)))] },
            IrIecFnCall call => call with { Arguments = [.. call.Arguments.Select(arg => (arg.Input, Child(arg.Value)))] },
            IrStringConcat concat => concat with { Parts = [.. concat.Parts.Select(Child)] },
            IrStringOp op => op with { Arguments = [.. op.Arguments.Select(Child)] },
            IrStringSuffix suffix => suffix with { Source = Child(suffix.Source), Offset = Child(suffix.Offset) },
            _ => expression,
        };
        return replace(result);
    }

    private static IrConst? StoredConstant(IrType type, IrConst constant)
    {
        if (constant.Type != type || type is not IrScalarType scalar) return null;
        if (scalar.Kind == IrScalar.Bool) return constant.Value is bool ? constant : null;
        if (scalar.Kind == IrScalar.Float && constant.Value is double real && float.IsFinite((float)real))
            return new(type, (double)(float)real);
        if (constant.Value is not long value) return null;
        var fits = scalar.Kind switch
        {
            IrScalar.SByte => value is >= sbyte.MinValue and <= sbyte.MaxValue,
            IrScalar.Byte => value is >= byte.MinValue and <= byte.MaxValue,
            IrScalar.Short => value is >= short.MinValue and <= short.MaxValue,
            IrScalar.UShort or IrScalar.Word => value is >= ushort.MinValue and <= ushort.MaxValue,
            IrScalar.Int or IrScalar.Time or IrScalar.TimeOfDay => value is >= int.MinValue and <= int.MaxValue,
            IrScalar.UInt or IrScalar.DWord => value is >= uint.MinValue and <= uint.MaxValue,
            _ => false,
        };
        return fits ? constant : null;
    }

    private static bool SameConstant(IrConst a, IrConst b) => a.Type == b.Type
        && (a.Value is double x && b.Value is double y
            ? BitConverter.DoubleToInt64Bits(x) == BitConverter.DoubleToInt64Bits(y)
            : Equals(a.Value, b.Value));

    /// <summary>
    /// <c>IsNaN</c>, <c>IsFinite</c> or <c>IsInfinity</c> of a captured value. The backend reads the bits of a local, so the test of
    /// a constant must be folded here.
    /// </summary>
    internal static IrExpr RealTest(IrUnaryOp op, IrExpr value)
    {
        if (value is not IrConst constant) return new IrUnary(op, value, IrTypes.Bool);
        var real = constant.Value is double d ? value.Type == IrTypes.Float ? (float)d : d : 0.0;
        return new IrConst(IrTypes.Bool, op switch
        {
            IrUnaryOp.IsNaN => double.IsNaN(real),
            IrUnaryOp.IsFinite => double.IsFinite(real),
            IrUnaryOp.IsInfinity => double.IsInfinity(real),
            _ => throw new ArgumentOutOfRangeException(nameof(op)),
        });
    }

    private static IrExpr Fold(IrExpr expression)
    {
        if (expression is IrUnary { Op: IrUnaryOp.Not, Operand: IrConst { Value: bool not } })
            return new IrConst(IrTypes.Bool, !not);
        if (expression is IrUnary { Op: IrUnaryOp.IsNaN or IrUnaryOp.IsFinite or IrUnaryOp.IsInfinity } test)
            return RealTest(test.Op, test.Operand);
        if (expression is IrBinary { Left: IrConst left, Right: IrConst right } binary)
        {
            object? value = null;
            if (left.Value is bool a && right.Value is bool b)
            {
                value = binary.Op switch
                {
                    IrBinaryOp.And => a & b,
                    IrBinaryOp.Or => a | b,
                    IrBinaryOp.Xor => a ^ b,
                    IrBinaryOp.Eq => a == b,
                    IrBinaryOp.Ne => a != b,
                    _ => null,
                };
            }
            else if (left.Type == right.Type && (left.Type == IrTypes.Int || left.Type == IrTypes.UInt)
                && left.Value is long x && right.Value is long y)
            {
                // Overflow and division/remainder stay in the target instructions.
                try
                {
                    value = binary.Op switch
                    {
                        IrBinaryOp.Add => checked(x + y),
                        IrBinaryOp.Sub => checked(x - y),
                        IrBinaryOp.Mul => checked(x * y),
                        IrBinaryOp.Eq => x == y,
                        IrBinaryOp.Ne => x != y,
                        IrBinaryOp.Lt => x < y,
                        IrBinaryOp.Le => x <= y,
                        IrBinaryOp.Gt => x > y,
                        IrBinaryOp.Ge => x >= y,
                        _ => null,
                    };
                }
                catch (OverflowException) { }
            }

            if (value is not null && StoredConstant(binary.Type, new(binary.Type, value)) is { } folded)
                return folded;
        }
        return expression;
    }
}
