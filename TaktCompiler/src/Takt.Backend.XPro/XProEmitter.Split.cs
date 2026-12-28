using System.Collections.Immutable;
using Takt.Compiler.IR;

namespace Takt.Backend.XPro;

/// <summary>
/// D-056: an expression that needs more than the 8 levels of the PLC operand stack is split before emission. The deepest
/// part that does not fit is computed by a statement of its own into a temporary local in the Y frame (the same storage
/// as the temporaries of the lowering) and the expression then loads it. The measure is the one of
/// <see cref="CheckDepth"/> (<see cref="Depth"/>, <see cref="AddressDepth"/>), so whatever the pass leaves too deep is
/// still reported as TK9002 (fallback).
/// <para>Calls are hoisted by the lowering, so a part moved in front of its statement contains loads, operators,
/// conversions and range checks only: computing it earlier changes no side effect, and evaluation order (D-027) is kept.
/// A narrow integer part keeps its 32-bit intermediate in an <c>int</c>/<c>uint</c> temporary, like the captures of the
/// lowering (D-030).</para>
/// </summary>
public sealed partial class XProEmitter
{
    /// <summary>The module with every function rewritten so that its expressions fit the operand stack (D-056).</summary>
    internal static IrModule SplitDeepExpressions(IrModule module)
    {
        var changed = false;
        var functions = module.Functions.Select(f =>
        {
            var split = new StackSplitter(f).Run();
            changed |= !ReferenceEquals(split, f);
            return split;
        }).ToImmutableArray();
        return changed ? module with { Functions = functions } : module;
    }

    private sealed class StackSplitter(IrFunction function)
    {
        private readonly HashSet<string> _names = new(
            function.Locals.Select(l => l.Name).Concat(function.Parameters.Select(p => p.Name)), StringComparer.Ordinal);
        private readonly List<IrVariable> _temps = [];
        private readonly HashSet<string> _inUse = new(StringComparer.Ordinal);
        private List<IrStmt> _before = [];
        private int _next = 1;

        public IrFunction Run()
        {
            var body = new List<IrStmt>(function.Body.Length);
            foreach (var s in function.Body)
            {
                _before = [];
                _inUse.Clear();   // a temporary lives until the end of its statement; later statements reuse it
                var rewritten = Statement(s);
                body.AddRange(_before);
                body.Add(rewritten);
            }

            if (_temps.Count == 0) return function;
            return function with { Locals = [.. function.Locals, .. _temps], Body = [.. body] };
        }

        private IrStmt Statement(IrStmt s) => s switch
        {
            IrAssign { Target.Type: IrStringType } a => a with { Target = Place(a.Target, 0), Value = StringValue(a.Value) },
            IrAppendStringLiteral a => a with { Target = Place(a.Target, 0) },
            IrAppendStringVariable a => a with { Target = Place(a.Target, 0), Source = Place(a.Source, 0) },
            IrAppendStringValue a => a with { Target = Place(a.Target, 0), Value = StringValue(a.Value) },
            IrAssign { Target.Type: IrStructType { IsData: true } } a when a.Value is IrLoad { Place: var source }
                => new IrAssign(Place(a.Target, 2), new IrLoad(Place(source, 1))),
            IrAssign { Target.Type: IrStructType { IsData: true } } a => a,
            IrAssign a => Assign(a),
            IrEval e => e with { Expression = Fit(e.Expression, 0) },
            IrJumpIfFalse j => j with { Condition = Fit(j.Condition, 0) },
            IrReturn { Value: { } v } r => r with { Value = Fit(v, 0) },
            _ => s,
        };

        private IrAssign Assign(IrAssign a)
        {
            var value = Fit(a.Value, 0);
            return new IrAssign(Place(a.Target, Width(value.Type)), value);
        }

        /// <summary>The expression rewritten so that it needs at most <c>8 − offset</c> levels.</summary>
        private IrExpr Fit(IrExpr e, int offset)
        {
            if (Depth(e) + offset <= StackLevels) return e;
            var rewritten = Children(e);
            if (Depth(rewritten) + offset <= StackLevels || offset == 0) return rewritten;
            return Spill(rewritten);
        }

        /// <summary>Children of an expression rewritten to fit relative to the start of the expression itself.</summary>
        private IrExpr Children(IrExpr e)
        {
            switch (e)
            {
                case IrBinary { Left.Type: IrStringType } comparison:   // N-016: a string operand stays an address
                    return comparison with { Left = StringOperand(comparison.Left, 0), Right = StringOperand(comparison.Right, 1) };
                case IrBinary b:
                {
                    var left = Fit(b.Left, 0);
                    return b with { Left = left, Right = Fit(b.Right, Width(left.Type)) };
                }

                case IrUnary { Op: IrUnaryOp.Negate, Type: IrScalarType { Kind: IrScalar.Float } } u:
                    return u with { Operand = Fit(u.Operand, 1) };
                case IrUnary u:
                    return u with { Operand = Fit(u.Operand, 0) };
                case IrConvert c:
                    return c with { Operand = Fit(c.Operand, 0) };
                case IrIndexCheck ic:
                    return ic with { Operand = Fit(ic.Operand, 0) };
                case IrEdge edge:
                    return edge with { Operand = Fit(edge.Operand, 0) };
                case IrLoad l:
                    return l with { Place = Place(l.Place, Width(l.Type) - 1) };
                case IrAddressOf a:
                    return a with { Place = Place(a.Place, 0) };
                case IrCall c:
                    // arguments are evaluated in the next stack bank (NXT), each of them on its own (TKT-16)
                    return c with
                    {
                        Receiver = c.Receiver is { } r ? Place(r, 0) : null,
                        Arguments = [.. c.Arguments.Select(a => Fit(a, 0))],
                    };
                case IrInterfaceCall ic:
                    return ic with { Reference = Place(ic.Reference, 1), Arguments = [.. ic.Arguments.Select(a => Fit(a, 0))] };
                case IrIecFnCall fn:
                    return fn with { Arguments = [.. fn.Arguments.Select(a => (a.Input, Fit(a.Value, 0)))] };
                case IrIecFbCall fb:
                    return fb with { Instance = Place(fb.Instance, 2), Inputs = [.. fb.Inputs.Select(i => (i.Input, Fit(i.Value, 0)))] };
                case IrStringOp op:
                    return StringOp(op);
                default:
                    return e;
            }
        }

        /// <summary>
        /// A place whose address computation starts with <paramref name="extra"/> levels occupied: an index is evaluated
        /// above the array address (+1), a pointer above them; both measured as in <see cref="AddressDepth"/>.
        /// </summary>
        private IrPlace Place(IrPlace p, int extra) => p switch
        {
            IrElementPlace el => el with { Array = Place(el.Array, extra), Index = Fit(el.Index, extra + 1) },
            IrDerefPlace d => d with { Pointer = Fit(d.Pointer, extra + 1), BitPointer = d.BitPointer is { } bit ? Fit(bit, extra + 1) : null },
            IrFieldPlace f => f with { Base = Place(f.Base, extra) },
            _ => p,
        };

        /// <summary>Value of a string assignment: scalar operands of string functions and conversions.</summary>
        private IrExpr StringValue(IrExpr v) => v switch
        {
            IrStringConcat c => c with { Parts = [.. c.Parts.Select(StringValue)] },
            IrStringOp op => StringOp(op),
            IrConvert { Explicit: true, Type: IrStringType } c => c with { Operand = Fit(c.Operand, 0) },
            IrLoad l => l with { Place = Place(l.Place, 0) },
            IrCall or IrIecFnCall => Children(v),
            _ => v,
        };

        /// <summary>Operands of a string function: argument i is evaluated above the i operands before it.</summary>
        private IrStringOp StringOp(IrStringOp op) => op with
        {
            Arguments = [.. op.Arguments.Select((a, i) => a.Type is IrStringType ? StringOperand(a, i) : Fit(a, i))],
        };

        /// <summary>A string operand whose address is computed above <paramref name="extra"/> operands (N-005).</summary>
        private IrExpr StringOperand(IrExpr a, int extra) => a is IrLoad l ? l with { Place = Place(l.Place, extra) } : a;

        /// <summary>Computes the expression into a new temporary local by a statement of its own and loads it.</summary>
        private IrExpr Spill(IrExpr value)
        {
            if (value.Type is not (IrScalarType or IrPointerType)) return value;   // left to TK9002

            var storage = value.Type switch
            {
                IrScalarType { Kind: IrScalar.Short or IrScalar.SByte } => IrTypes.Int,
                IrScalarType { Kind: IrScalar.Byte or IrScalar.UShort or IrScalar.Word } => IrTypes.UInt,
                _ => value.Type,
            };
            var name = _temps.FirstOrDefault(v => v.Type == storage && !_inUse.Contains(v.Name))?.Name;
            if (name is null)
            {
                do name = $"__d{_next++}"; while (!_names.Add(name));
                _temps.Add(new IrVariable(name, storage));
            }

            _inUse.Add(name);
            var place = new IrLocalPlace(name, storage);
            _before.Add(new IrAssign(place, value));
            var load = new IrLoad(place);
            return storage == value.Type ? load : new IrConvert(load, value.Type);
        }
    }
}
