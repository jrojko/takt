using System.Collections.Immutable;
using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;

namespace Takt.Compiler.IR;

internal sealed partial class FunctionLowering
{
    private ParameterSymbol? _inlineParameter;
    private IrExpr? _inlineValue;
    private IrPlace? _inlineReceiver;
    private bool _exportRead;

    /// <summary>
    /// O05 in the generated export: the getters read by one <c>&lt;export&gt;</c> method are inlined into it (D-089). Each value is
    /// only stored in a cell of the same type, so narrow and wide results are allowed as well.
    /// </summary>
    internal sealed class ExportReads
    {
        private readonly FunctionLowering _reads;

        /// <param name="firstLabel">The first label number the export method does not use itself.</param>
        public ExportReads(IrLowering lowering, MethodSymbol getter, ComponentTypeSymbol program, int firstLabel) =>
            _reads = new FunctionLowering(lowering, getter, program) { _exportRead = true, _nextLabel = firstLabel };

        public ImmutableArray<IrVariable> Locals => [.. _reads._locals];

        /// <summary>The value of the getter, or null when it must be called. Statements it needs go to <paramref name="body"/>.</summary>
        public IrExpr? TryInline(MethodSymbol getter, IrPlace receiver, IrType type, ImmutableArray<IrStmt>.Builder body)
        {
            var previous = _reads._l.IndexExpression;
            _reads._l.IndexExpression = _reads.LowerIndex;
            var value = _reads.TryInlineScalarReturn(getter, receiver, [], type);
            _reads._l.IndexExpression = previous;
            body.AddRange(_reads._body);
            _reads._body.Clear();
            if (value is not null) _reads._l.Report.Add("O05", "inlined-returns");
            return value;
        }
    }

    /// <summary>
    /// O05: inline small scalar, single-return leaf functions and direct methods.
    /// The whitelist excludes calls, stateful operations, writes, strings, short-circuit branches
    /// and narrow/wide parameter boundaries. The sole value argument is evaluated exactly once.
    /// </summary>
    private IrExpr? TryInlineScalarReturn(CallableSymbol callee, IrPlace? receiver,
        ImmutableArray<IrExpr> arguments, IrType returnType)
    {
        if (callee.Body is not { Statements: [BoundReturn { Value: { } value }] }
            || !InlineResult(returnType)
            || callee.Parameters.Count > 1
            || callee is MethodSymbol method && (method.Owner is not ComponentTypeSymbol
                || _l.ImplementedInterfaceMethod(method) is not null
                || receiver is null || !StaticReceiver(receiver)))
        {
            return null;
        }

        var parameter = callee.Parameters.SingleOrDefault();
        if (parameter is not null && (parameter.RefKind != RefKind.None
            || !InlineScalar(_l.ParameterType(parameter))
            || arguments[0].Type != _l.ParameterType(parameter)))
        {
            return null;
        }

        var nodes = 0;
        var uses = 0;
        var hasMemoryRead = false;
        var constantIndexesInRange = true;
        if (!Eligible(value) || uses != arguments.Length || nodes > 12) return null;

        var savedReceiver = _inlineReceiver;
        var savedParameter = _inlineParameter;
        var savedValue = _inlineValue;
        _inlineReceiver = receiver;
        _inlineParameter = parameter;
        // A parameter used in an array index or alongside another memory read must be materialized
        // before any reads in the body. In particular a constant argument must not silently turn a
        // checked run-time subscript into an unchecked (possibly out-of-bounds) constant subscript.
        _inlineValue = parameter is null ? null : arguments[0];
        if (hasMemoryRead && _inlineValue is { } actual
            && (actual is not IrConst || !constantIndexesInRange))
        {
            var slot = Temp(actual.Type);
            _body.Add(new IrAssign(slot, actual));
            _inlineValue = new IrLoad(slot);
        }

        try
        {
            return Expr(value, root: true);
        }
        finally
        {
            _inlineReceiver = savedReceiver;
            _inlineParameter = savedParameter;
            _inlineValue = savedValue;
        }

        bool Eligible(BoundExpression expression)
        {
            if (++nodes > 12) return false;
            if (expression.ConstantValue is not null && expression is not BoundVariableAccess) return true;
            switch (expression)
            {
                case BoundVariableAccess { Variable: ParameterSymbol p } when ReferenceEquals(p, parameter):
                    uses++;
                    return true;
                // A zero-argument getter on the same instance keeps the ordinary port reader,
                // including a computed input call and all its sequencing.
                case BoundVariableAccess { Receiver: null, Variable: PortSymbol port }
                    when parameter is null && (_exportRead || ReferenceEquals(receiver, _self) && ReferenceEquals(port.Owner, _owner))
                        && _l.MapType(port.Type, port.Location) is IrScalarType:
                    hasMemoryRead = true;
                    return true;
                // The member of a data structure behind a reference port.
                case BoundVariableAccess { Receiver: BoundVariableAccess { Receiver: null, Variable: PortSymbol { CanBeComputed: false, Type: StructTypeSymbol } }, Variable: StructFieldSymbol }
                    when _exportRead:
                    hasMemoryRead = true;
                    return true;
                case BoundVariableAccess { Variable: FieldSymbol or GlobalSymbol or StructFieldSymbol or IecVariableSymbol } access:
                    hasMemoryRead = true;
                    return access.Receiver is null || Eligible(access.Receiver);
                case BoundElementAccess element when element.Array.Type is ArrayTypeSymbol { Length: { } length }:
                    hasMemoryRead = true;
                    constantIndexesInRange &= IndexInRange(element.Index, length);
                    return Eligible(element.Array) && Eligible(element.Index);
                case BoundArrayIndex index:
                    return index.Indices.All(Eligible);
                case BoundUnary unary when _l.MapType(unary.Operand.Type, unary.Syntax.Span) is IrScalarType:
                    return Eligible(unary.Operand);
                case BoundBinary binary when binary.Operator is not (BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr)
                    && _l.MapType(binary.Left.Type, binary.Syntax.Span) is IrScalarType
                    && _l.MapType(binary.Right.Type, binary.Syntax.Span) is IrScalarType:
                    return Eligible(binary.Left) && Eligible(binary.Right);
                case BoundConversion conversion when InlineResult(_l.MapType(conversion.Type, conversion.Syntax.Span))
                    && _l.MapType(conversion.Operand.Type, conversion.Syntax.Span) is IrScalarType:
                    return Eligible(conversion.Operand);
                default:
                    return false;
            }
        }

        bool InlineResult(IrType type) => _exportRead ? type is IrScalarType : InlineScalar(type);

        bool IndexInRange(BoundExpression index, int length)
        {
            if (index is BoundArrayIndex dimensions)
            {
                for (var i = 0; i < dimensions.Dimensions.Length; i++)
                {
                    if (IndexConstant(dimensions.Indices[i]) is not long value
                        || value - dimensions.Dimensions[i].Lower < 0
                        || value - dimensions.Dimensions[i].Lower >= dimensions.Dimensions[i].Length)
                        return false;
                }
                return true;
            }

            return IndexConstant(index) is long flat && flat >= 0 && flat < length;
        }

        long? IndexConstant(BoundExpression index) => index.ConstantValue is long constant
            ? constant
            : index is BoundVariableAccess { Variable: ParameterSymbol p }
                && ReferenceEquals(p, parameter) && arguments[0] is IrConst { Value: long argument }
                ? argument : null;
    }

    private MethodSymbol? _inlineVoidMethod;
    private int? _inlineVoidExit;
    private readonly Dictionary<ParameterSymbol, IrConst> _inlineVoidConstants = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// O05: inline a same-instance method with one syntactic caller, or a very small
    /// record of assignments to its own scalar fields. Parameters are bound by value
    /// before the first assignment; the original receiver and reactive slots are kept.
    /// </summary>
    private bool TryInlineOwnVoidCall(BoundCall call)
    {
        if (!_l.Compilation.Options.Optimizations.HasFlag(OptimizationPasses.InlineScalarReturns)
            || call.Receiver is not null
            || call.Callee is not MethodSymbol { ReturnsVoid: true, Body: { } body, Declaration: { } declaration } method
            || !ReferenceEquals(method.Owner, _owner) || _owner is null || _owner.IsProgram
            || declaration.Attributes.Length != 0
            || SemanticAnalyzer.HasAttribute(_owner.Attributes, SemanticAnalyzer.IecExportAttribute)
            || _l.ImplementedInterfaceMethod(method) is not null || _l.IsReentrant(method)
            || _locals.Count > 80)
            return false;

        if (method.Parameters.Count == 0)
        {
            // Moving a single body into its caller avoids duplicating code. Count sites instead
            // of distinct caller symbols (several calls in one method still duplicate a body).
            var sites = _l.Compilation.DependencySites.Where(s => ReferenceEquals(s.Callee, method)).Take(2).ToArray();
            if (sites.Length != 1 || !ReferenceEquals(sites[0].Caller, _inlineVoidMethod ?? _callable)
                || sites[0].Elements || body.Syntax.Span.EndOffset - body.Syntax.Span.StartOffset > 2000
                || !InlineStatementTree(body))
                return false;
        }
        else
        {
            if (method.Parameters.Count > 3 || body.Statements.Length > 4
                || method.Parameters.Any(p => p.RefKind != RefKind.None || _l.ParameterType(p) is not IrScalarType)
                || !body.Statements.All(InlineScalarAssignment))
                return false;
        }

        var arguments = LowerArguments(call.Arguments);
        // Keep the original argument evaluation order and narrowing at the parameter boundary.
        // All nonconstant values are captured before any field of the receiver can be modified.
        for (var i = 0; i < method.Parameters.Count; i++)
        {
            var parameter = method.Parameters[i];
            var type = _l.ParameterType(parameter);
            if (arguments[i] is IrConst literal && literal.Type == type)
                _inlineVoidConstants.Add(parameter, literal);
            else
            {
                var slot = Temp(type);
                _body.Add(new IrAssign(slot, arguments[i]));
                _aliases.Add(parameter, slot);
            }
        }

        var savedMethod = _inlineVoidMethod;
        var savedExit = _inlineVoidExit;
        _inlineVoidMethod = method;
        _inlineVoidExit = null;
        try
        {
            LowerStatement(body);
            if (_inlineVoidExit is { } exit) _body.Add(new IrLabel(exit));
        }
        finally
        {
            _inlineVoidMethod = savedMethod;
            _inlineVoidExit = savedExit;
            foreach (var parameter in method.Parameters)
            {
                _aliases.Remove(parameter);
                _inlineVoidConstants.Remove(parameter);
            }
        }
        return true;

        bool InlineStatementTree(BoundStatement statement) => statement switch
        {
            BoundBlock block => block.Statements.All(InlineStatementTree),
            BoundIf branch => InlineStatementTree(branch.Then)
                && (branch.Else is null || InlineStatementTree(branch.Else)),
            BoundSwitch selection => selection.Sections.All(section => InlineStatementTree(section.Body)),
            BoundOnce once => InlineStatementTree(once.Body),
            BoundLocalDeclaration local => !local.Local.IsRef && local.Local.Signal is null
                && _l.MapType(local.Local.Type, local.Local.Location) is IrScalarType,
            BoundExpressionStatement or BoundReturn { Value: null } or BoundBreak => true,
            _ => false,
        };

        bool InlineScalarAssignment(BoundStatement statement) => statement is BoundExpressionStatement
        {
            Expression: BoundAssignment
            {
                Target: BoundVariableAccess { Receiver: null, Variable: FieldSymbol field },
                Value: var value,
            },
        } && ReferenceEquals(field.Owner, method.Owner) && _l.MapType(field.Type, field.Location) is IrScalarType
            && (value.ConstantValue is not null
                || value is BoundVariableAccess { Variable: ParameterSymbol parameter } && method.Parameters.Contains(parameter));
    }

    private readonly Dictionary<PortSymbol, (int Uses, IrLocalPlace? BitBase)> _referenceBits = new(ReferenceEqualityComparer.Instance);
    private readonly List<IrStmt> _referencePrologue = [];

    /// <summary>
    /// O08: the bit address of an immutable struct port is invariant throughout an activation.
    /// After repeated boolean member accesses, reuse a private frame member initialized at entry.
    /// Byte addresses and all normal pointer bindings remain unchanged.
    /// </summary>
    private IrPlace CacheBitReference(IrPlace place)
    {
        if (!_l.Compilation.Options.Optimizations.HasFlag(OptimizationPasses.StaticReferences)
            || _exportRead || place.Type != IrTypes.Bool || _owner is null
            || _l.ExternalInstantiationPossible(_owner))
            return place;

        IrPlace root = place;
        while (root is IrFieldPlace field) root = field.Base;
        if (root is not IrDerefPlace
            {
                Type: IrStructType { IsData: true },
                Pointer: IrLoad { Place: IrFieldPlace { Base: IrThisPlace } slot },
            } deref
            || _owner.LookupMember(slot.Field) is not PortSymbol port || port.Type is not StructTypeSymbol)
            return place;

        var (uses, bitBase) = _referenceBits.GetValueOrDefault(port);
        uses++;
        if (bitBase is null && uses >= 3)
        {
            bitBase = Temp(IrTypes.UInt);
            _l.Report.Add("O08", "cached-bit-bases");
            _referencePrologue.Add(new IrAssign(bitBase,
                new IrBinary(IrBinaryOp.Mul, new IrConvert(deref.Pointer, IrTypes.UInt),
                    new IrConst(IrTypes.UInt, 8L), IrTypes.UInt)));
        }
        _referenceBits[port] = (uses, bitBase);
        if (bitBase is null) return place;
        _l.Report.Add("O08", "bit-base-accesses");
        return Replace(place);

        IrPlace Replace(IrPlace current) => current switch
        {
            _ when ReferenceEquals(current, deref) => deref with { BitPointer = new IrLoad(bitBase!) },
            IrFieldPlace field => field with { Base = Replace(field.Base) },
            _ => current,
        };
    }

    private static bool InlineScalar(IrType type) =>
        type is IrScalarType { IsNarrowInteger: false, IsWide: false };

    private static bool StaticReceiver(IrPlace place) => place switch
    {
        IrThisPlace or IrRootPlace or IrGlobalPlace or IrLocalPlace => true,
        IrFieldPlace field => StaticReceiver(field.Base),
        IrElementPlace { Index: IrConst, Array.Type: IrArrayType } element => StaticReceiver(element.Array),
        _ => false,
    };

    private bool TrySpecializedArrayCall(BoundArrayCall call, IrPlace collection)
    {
        if (!_l.Compilation.Options.Optimizations.HasFlag(OptimizationPasses.InstanceSpecialization)
            || !call.Arguments.IsEmpty || !StaticReceiver(collection)
            || collection.Type is not IrArrayType array
            || _l.SpecializedArrayConfiguration(call.Method, call.Collection) is not { } configuration)
            return false;

        var (branch, values) = configuration;
        if (values.All(value => value == values[0]))
        {
            var name = _l.SpecializedMethod(call.Method, branch, values[0]);
            if (!TryUnrollArrayCalls(collection, 64, element => SpecializedCall(name, element)))
                LowerArrayLoop(call.Syntax, collection, (element, _) => SpecializedCall(name, element));
        }
        else
        {
            // Call sites have constant addresses and select a shared configuration variant. Keep the original
            // declaration order, even when instances interact through their ports. The array size limit
            // prevents excessive growth of the call sites; larger arrays keep the generic loop.
            for (var i = 0; i < values.Length; i++)
            {
                var name = _l.SpecializedMethod(call.Method, branch, values[i]);
                var element = new IrElementPlace(collection, new IrConst(IrTypes.Int, (long)i), array.Element);
                SpecializedCall(name, element);
            }
        }
        return true;

        void SpecializedCall(string name, IrPlace element)
        {
            _l.Report.Add("O09", "specialized-calls");
            _body.Add(new IrEval(new IrCall(name, element, [], IrTypes.Void)));
        }
    }
}
