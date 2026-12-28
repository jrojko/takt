using System.Collections.Immutable;
using Takt.Compiler.Binding;
using Takt.Compiler.Iec;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using Takt.Syntax.Text;

namespace Takt.Compiler.IR;

/// <summary>Lowers one method or function body.</summary>
internal sealed partial class FunctionLowering
{
    private readonly IrLowering _l;
    private readonly CallableSymbol _callable;
    private readonly ComponentTypeSymbol? _owner;
    private readonly string _name;
    private readonly string _paramBlock;
    private readonly IReadOnlyList<string> _paramNames;
    private readonly IrPlace _self;
    private readonly List<IrStmt> _body = [];
    private readonly List<IrVariable> _locals = [];
    private readonly Dictionary<VariableSymbol, string> _localNames = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<VariableSymbol, IrPlace> _aliases = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<BoundCall, ImmutableArray<IrExpr>> _projectedArguments = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> _usedNames = new(StringComparer.Ordinal);
    private readonly HashSet<IrLocalPlace> _temporaries = [];
    private readonly Stack<(int? Continue, int Break)> _jumpTargets = new();
    private int _nextLabel;
    private int _nextTemp;
    private string? _lastLineKey;

    private readonly BoundIf? _specializedBranch;
    private readonly bool _specializedValue;
    private readonly PortSymbol? _specializedInput;
    private readonly bool? _specializedComputed;
    private readonly MethodSymbol? _specializedGetter;

    public FunctionLowering(IrLowering lowering, CallableSymbol callable, ComponentTypeSymbol? owner,
        string? specializedName = null, BoundIf? specializedBranch = null, bool specializedValue = false,
        PortSymbol? specializedInput = null, bool? specializedComputed = null, MethodSymbol? specializedGetter = null)
    {
        _l = lowering;
        _callable = callable;
        _owner = owner;
        _specializedBranch = specializedBranch;
        _specializedValue = specializedValue;
        _specializedInput = specializedInput;
        _specializedComputed = specializedComputed;
        _specializedGetter = specializedGetter;
        _name = specializedName ?? callable switch
        {
            MethodSymbol m => IrLowering.MethodName(m),
            FunctionSymbol f => f.FullName,
            _ => throw new InvalidOperationException(),
        };

        // Both entry points for an interface implementation receive arguments in the interface's block (X4).
        var implemented = callable is MethodSymbol method ? _l.ImplementedInterfaceMethod(method) : null;
        var inputAccessor = callable is MethodSymbol getter && owner?.InputGetters.Contains(getter) is true
            ? _l.InputAccessor(_l.MapType(callable.ReturnType, callable.Location)).Methods[0]
            : null;
        _paramBlock = inputAccessor?.FullName ?? (implemented is null ? _name : IrLowering.MethodName(implemented));
        IsInputGetter = inputAccessor is not null;
        _paramNames = (implemented ?? callable).Parameters.Select(p => p.Name).ToList();
        IsVirtual = implemented is not null || inputAccessor is not null;
        SavesParameters = IsVirtual || callable is MethodSymbol own && _l.IsReentrant(own);
        _self = owner is null ? new IrThisPlace(IrTypes.Void) : new IrThisPlace(new IrStructType(owner.FullName));
        // A13/A14: the generated methods of an adapter work on the array which their 'this' points to.
        if (owner?.Group is { } group) _aliases[group.Items] = new IrThisPlace(_l.GroupStorageType(group));
    }

    private bool IsVirtual { get; }

    /// <summary>
    /// The activation copies its parameters into its frame: an interface implementation (shared block) or a method that
    /// a nested activation in another instance can overwrite (R3-02).
    /// </summary>
    private bool SavesParameters { get; }
    private bool IsInputGetter { get; }

    /// <summary>Hidden parameter that holds a string result (D-050).</summary>
    internal const string ResultSlot = "__result";

    public IrFunction Lower()
    {
        var parameters = _callable.Parameters
            .Select(p => new IrVariable(p.Name, _l.ParameterType(p)))
            .ToImmutableArray();
        // D-050: a string result is built in a hidden slot of the parameter block; A0 returns its address (like ST)
        if (_l.MapType(_callable.ReturnType, _callable.Location) is IrStringType resultType)
        {
            parameters = parameters.Add(new IrVariable(ResultSlot, resultType));
        }
        foreach (var p in _callable.Parameters)
        {
            if (SavesParameters)
            {
                // A nested call to another implementation, or to this method in another instance, can overwrite the block.
                // Save each value or ref/out address in this activation's frame before lowering the body.
                var type = parameters[p.Ordinal].Type;
                var local = new IrLocalPlace(DeclareLocal(p.Name, type), type);
                var incoming = new IrParamPlace(_paramBlock, _paramNames[p.Ordinal], type);
                _body.Add(new IrAssign(local, new IrLoad(incoming)));
                _localNames[p] = local.Name;
            }
            else
            {
                _usedNames.Add(p.Name);
            }
        }

        var bodyStart = _body.Count;
        var previous = _l.IndexExpression;
        _l.IndexExpression = LowerIndex;
        if (_callable.Body is { } body)
        {
            LowerStatement(body);
        }

        _l.IndexExpression = previous;
        _body.InsertRange(bodyStart, _referencePrologue);

        var returnType = _l.MapType(_callable.ReturnType, _callable.Location);
        var kind = _callable is MethodSymbol ? IrFunctionKind.Method : IrFunctionKind.Function;
        return new IrFunction(_name, kind, _owner?.FullName, returnType, parameters, [.. _locals], [.. _body], _callable.Location,
            _paramBlock, IsVirtual) { IsInputGetter = IsInputGetter, SavesParameters = SavesParameters };
    }

    private int NewLabel() => _nextLabel++;

    private string DeclareLocal(string baseName, IrType type)
    {
        var name = baseName;
        for (var i = 2; !_usedNames.Add(name); i++) name = $"{baseName}_{i}";
        _locals.Add(new IrVariable(name, type));
        return name;
    }

    private IrLocalPlace Temp(IrType type)
    {
        if (type is IrStringType str) return StringTemp(str.Capacity, str.IsTracked);
        var place = new IrLocalPlace(DeclareLocal($"__t{_nextTemp++}", type), type);
        _temporaries.Add(place);
        return place;
    }

    // --- statements ------------------------------------------------------------------------

    private void SourceLine(Node syntax)
    {
        var span = syntax.Span;
        var key = $"{span.FilePath}:{span.StartLine}";
        if (key == _lastLineKey) return;
        _lastLineKey = key;
        var text = "";
        if (_l.Compilation.SourceTexts.TryGetValue(span.FilePath, out var source))
        {
            var lineStart = span.StartOffset - (span.StartColumn - 1);
            var end = source.IndexOf('\n', span.StartOffset);
            text = source[Math.Max(0, lineStart)..(end < 0 ? source.Length : end)].Trim();
        }

        _body.Add(new IrSourceLine(span.FilePath, span.StartLine, text));
    }

    private void LowerStatement(BoundStatement s)
    {
        if (s is not BoundBlock) SourceLine(s.Syntax);
        // A string temporary lives only within the statement that builds it: the next statement may reuse it (D-050).
        _stringTempsInUse.Clear();

        switch (s)
        {
            case BoundBlock b:
                foreach (var st in b.Statements) LowerStatement(st);
                break;

            case BoundLocalDeclaration d:
                LowerLocal(d);
                break;

            case BoundMultiAssignment multi:
                LowerMultiAssignment(multi);
                break;

            case BoundChainedAssignment chain:
                LowerChainedAssignment(chain);
                break;

            case BoundExpressionStatement e:
                switch (e.Expression)
                {
                    case BoundAssignment a when TryLowerPublicAggregateAssignment(a):
                        break;
                    case BoundAssignment a:
                    {
                        var place = Place(a.Target);
                        if (place.Type is IrScalarType or IrPointerType && HasRuntimeAddress(place))
                        {
                            // D-068: the address is taken first only when the value could show the difference
                            var mark = _body.Count;
                            var value = Expr(a.Value, root: true);
                            var direct = _body.Count == mark && PlainRead(value) && PlainRead(place);
                            _body.Add(new IrAssign(direct ? place : CapturePlace(place, mark), value));
                            break;
                        }

                        var target = CapturePlace(place);
                        if (target.Type is IrStringType) AssignString(target, Expr(a.Value, root: true));
                        else _body.Add(new IrAssign(target, Expr(a.Value, root: true)));
                        break;
                    }
                    case BoundUpdate update:
                        LowerUpdate(update, discard: true);
                        break;
                    case BoundStringAppend append:
                        LowerStringAppend(append);
                        break;
                    case BoundBitAssignment bits:
                        LowerBitAssignment(bits);
                        break;
                    case BoundFlagUpdate flags:
                        LowerFlagUpdate(flags);
                        break;
                    case BoundEmit emit:
                        LowerEmit(emit);
                        break;
                    case BoundArrayCall call:
                        LowerArrayCall(call);
                        break;
                    case BoundCall call when TryInlineOwnVoidCall(call):
                        _l.Report.Add("O05", "inlined-methods");
                        break;
                    case BoundNativeTask { Enable: bool enable } task:
                        _body.Add(new IrAssign(new IrExternPlace(task.Entry.ActivationBit, IrTypes.Bool), new IrConst(IrTypes.Bool, enable)));
                        break;
                    case BoundError or BoundOmittedCall:
                        break;
                    default:
                        _body.Add(new IrEval(Expr(e.Expression, root: true)));
                        break;
                }

                break;

            // The instance initializer proves the outcome of this configuration branch.
            case BoundIf specialized when ReferenceEquals(specialized, _specializedBranch):
                if ((_specializedValue ? specialized.Then : specialized.Else) is { } known) LowerStatement(known);
                break;

            // Binding still checks both branches. Only the branch the PLC can reach needs IR.
            case BoundIf { Condition.ConstantValue: bool condition } constantIf:
                if ((condition ? constantIf.Then : constantIf.Else) is { } selected) LowerStatement(selected);
                break;

            case BoundIf i:
            {
                var elseLabel = NewLabel();
                _body.Add(new IrJumpIfFalse(Expr(i.Condition, root: true), elseLabel));
                LowerStatement(i.Then);
                if (i.Else is null)
                {
                    _body.Add(new IrLabel(elseLabel));
                }
                else
                {
                    var end = NewLabel();
                    _body.Add(new IrJump(end));
                    _body.Add(new IrLabel(elseLabel));
                    LowerStatement(i.Else);
                    _body.Add(new IrLabel(end));
                }

                break;
            }

            case BoundSwitch selection:
                LowerSwitch(selection);
                break;

            case BoundOnce once:
            {
                var state = _l.StatePlace(_self, once.Slot, IrTypes.Bool);
                var skip = NewLabel();
                _body.Add(new IrJumpIfFalse(new IrUnary(IrUnaryOp.Not, new IrLoad(state), IrTypes.Bool), skip));
                _body.Add(new IrAssign(state, new IrConst(IrTypes.Bool, true)));
                LowerStatement(once.Body);
                _body.Add(new IrLabel(skip));
                break;
            }

            case BoundWhile { Condition.ConstantValue: false }:
                break;

            case BoundWhile w:
            {
                var top = NewLabel();
                var end = NewLabel();
                _body.Add(new IrLabel(top));
                if (w.Condition.ConstantValue is not true)
                {
                    _body.Add(new IrJumpIfFalse(Expr(w.Condition, root: true), end));
                }
                _jumpTargets.Push((top, end));
                LowerStatement(w.Body);
                _jumpTargets.Pop();
                _body.Add(new IrJump(top));
                _body.Add(new IrLabel(end));
                break;
            }

            case BoundDoWhile w:
            {
                var top = NewLabel();
                var test = NewLabel();
                var end = NewLabel();
                _body.Add(new IrLabel(top));
                _jumpTargets.Push((test, end));
                LowerStatement(w.Body);
                _jumpTargets.Pop();
                _body.Add(new IrLabel(test));
                if (w.Condition.ConstantValue is not true and not false)
                {
                    _body.Add(new IrJumpIfFalse(Expr(w.Condition, root: true), end));
                }

                if (w.Condition.ConstantValue is not false) _body.Add(new IrJump(top));
                _body.Add(new IrLabel(end));
                break;
            }

            case BoundFor f:
            {
                foreach (var init in f.Initializers) LowerStatement(init);
                if (f.Condition?.ConstantValue is false) break;
                var top = NewLabel();
                var next = NewLabel();
                var end = NewLabel();
                _body.Add(new IrLabel(top));
                if (f.Condition is not null && f.Condition.ConstantValue is not true)
                {
                    _body.Add(new IrJumpIfFalse(Expr(f.Condition, root: true), end));
                }

                _jumpTargets.Push((next, end));
                LowerStatement(f.Body);
                _jumpTargets.Pop();
                _body.Add(new IrLabel(next));
                foreach (var it in f.Iterators)
                {
                    LowerStatement(new BoundExpressionStatement(it.Syntax, it));
                }

                _body.Add(new IrJump(top));
                _body.Add(new IrLabel(end));
                break;
            }

            case BoundForeach fe:
                LowerForeach(fe);
                break;

            case BoundReturn { Value: null } when _inlineVoidMethod is not null:
                _body.Add(new IrJump(_inlineVoidExit ??= NewLabel()));
                break;

            case BoundReturn { Value: { } value } when _callable.ReturnType is StringTypeSymbol result:
            {
                var slot = new IrParamPlace(_paramBlock, ResultSlot, _l.MapType(result, value.Syntax.Span));
                AssignString(slot, Expr(value, root: true));
                _body.Add(new IrReturn(new IrAddressOf(slot)));
                break;
            }

            case BoundReturn r:
                _body.Add(new IrReturn(r.Value is null ? null : Expr(r.Value, root: true)));
                break;

            case BoundBreak:
                _body.Add(new IrJump(_jumpTargets.Peek().Break));
                break;

            case BoundContinue:
                _body.Add(new IrJump(_jumpTargets.First(target => target.Continue.HasValue).Continue!.Value));
                break;

            default:
                throw new InvalidOperationException(s.GetType().Name);
        }
    }

    private void LowerSwitch(BoundSwitch selection)
    {
        var selector = CaptureValue(Expr(selection.Selector, root: true));
        var end = NewLabel();
        var fallback = end;
        var labels = selection.Sections.Select(_ => NewLabel()).ToArray();
        for (var i = 0; i < selection.Sections.Length; i++)
        {
            var section = selection.Sections[i];
            if (section.HasDefault) fallback = labels[i];
            foreach (var value in section.Cases)
            {
                JumpOnSwitchMatch(selector, value, labels[i]);
            }
        }
        _body.Add(new IrJump(fallback));

        _jumpTargets.Push((null, end));
        for (var i = 0; i < selection.Sections.Length; i++)
        {
            // An explicit nobreak can proceed directly into the next body since dispatch is already complete.
            _body.Add(new IrLabel(labels[i]));
            LowerStatement(selection.Sections[i].Body);
        }
        _jumpTargets.Pop();
        _body.Add(new IrLabel(end));
    }

    private void JumpOnSwitchMatch(IrExpr selector, BoundExpression constant, int label,
        BinaryOperator comparison = BinaryOperator.Equal)
    {
        var value = Expr(constant);
        if (comparison == BinaryOperator.Equal)
        {
            _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ne, selector, value, IrTypes.Bool), label));
            return;
        }

        var matches = Comparison(ComparisonOperator(comparison), selector, value);
        _body.Add(new IrJumpIfFalse(new IrUnary(IrUnaryOp.Not, matches, IrTypes.Bool), label));
    }

    private void LowerLocal(BoundLocalDeclaration d)
    {
        var local = d.Local;
        if (local.Signal is { } snapshot)
        {
            LowerSignal(d, snapshot);
            return;
        }

        if (local.IsRef && local.Type is InterfaceSymbol iface)
        {
            var type = new IrInterfaceRefType(iface.FullName);
            var name = DeclareLocal(local.Name, type);
            _localNames[local] = name;
            if (_l.Compilation.Options.Optimizations.HasFlag(OptimizationPasses.Devirtualization)
                && KnownInterfaceReceiver(d.Initializer!) is { } concrete)
                _interfaceLocalTypes[local] = concrete;
            foreach (var stmt in _l.BindInterface(new IrLocalPlace(name, type), iface, d.Initializer!, _self, LocalPlace, d.Syntax.Span))
            {
                _body.Add(stmt);
            }

            return;
        }

        var valueType = _l.MapType(local.Type, local.Location);
        var slotType = local.IsRef ? new IrPointerType(valueType) : valueType;
        var slotName = DeclareLocal(local.Name, slotType);
        _localNames[local] = slotName;
        var place = new IrLocalPlace(slotName, slotType);
        if (local.IsRef)
        {
            _body.Add(new IrAssign(place, PointerToLocal(d.Initializer!)));
        }
        else if (valueType is IrStructType { IsData: true } && local.Type is StructTypeSymbol st)
        {
            // D-049: a local struct is a copy of its initializer, otherwise cleared (copy of the zero instance) plus defaults.
            if (d.Initializer is not null)
            {
                _body.Add(new IrAssign(place, Expr(d.Initializer, root: true)));
            }
            else
            {
                InitializeStructLocal(place, st, d.Syntax.Span);
            }
        }
        else if (valueType is IrArrayType)
        {
            // D-036: constant elements from the initializer, otherwise zero (D-017).
            var values = d.ArrayInitializer?.Elements.OfType<BoundValueInitializer>().Select(e => _l.Constant(e.Value, e.Syntax.Span))
                .ToImmutableArray() ?? [];
            _body.Add(new IrInitArray(place, values));
        }
        else
        {
            // D-017: locals start at their default value (the Mosaic ST compiler does not clear temporaries).
            var value = d.Initializer is null ? Default(valueType) : Expr(d.Initializer, root: true);
            if (valueType is IrStringType) AssignString(place, value);
            else _body.Add(new IrAssign(place, value));
        }
    }

    private void InitializeStructLocal(IrPlace place, StructTypeSymbol type, SourceSpan at)
    {
        _body.Add(new IrAssign(place, new IrLoad(new IrStructZeroPlace(place.Type))));
        _body.AddRange(_l.StructDefaults(place, type, at));
    }

    /// <summary>
    /// <c>foreach</c> → index loop over a fixed array or a slice. The iteration variable is an alias of the current
    /// element: the element itself (values), its target (references to scalars/instances) or – for interface references –
    /// the element reached through a pointer temporary, which keeps the dispatch sequence of X4.
    /// </summary>
    private void LowerForeach(BoundForeach fe)
    {
        var collection = CapturePlace(Place(fe.Collection));
        if (_l.Compilation.Options.Optimizations.HasFlag(OptimizationPasses.LoopUnrolling)
            && collection.Type is IrArrayType { Length: <= 8 } array && StaticReceiver(collection)
            && fe.Body.Syntax.Span.EndOffset - fe.Body.Syntax.Span.StartOffset <= 320
            && SimpleLoopBody(fe.Body))
        {
            _l.Report.Add("O06", "unrolled-loops");
            _l.Report.Add("O06", "unrolled-iterations", array.Length);
            var end = NewLabel();
            for (var i = 0; i < array.Length; i++)
            {
                var next = NewLabel();
                _aliases[fe.Variable] = IterationElement(collection, new IrConst(IrTypes.Int, (long)i), array.Element, true);
                _jumpTargets.Push((next, end));
                LowerStatement(fe.Body);
                _jumpTargets.Pop();
                _aliases.Remove(fe.Variable);
                _body.Add(new IrLabel(next));
            }
            _body.Add(new IrLabel(end));
            return;
        }
        LowerArrayLoop(fe.Syntax, collection, (element, _) =>
        {
            _aliases[fe.Variable] = element;
            LowerStatement(fe.Body);
            _aliases.Remove(fe.Variable);
        }, incremental: true);
    }

    // Bound the expansion and leave bodies with declarations, once blocks or nested loops
    // to the normal loop lowering. Break and continue target the expanded loop itself.
    private static bool SimpleLoopBody(BoundStatement statement) => statement switch
    {
        BoundBlock block => block.Statements.All(SimpleLoopBody),
        BoundIf branch => SimpleLoopBody(branch.Then) && (branch.Else is null || SimpleLoopBody(branch.Else)),
        BoundExpressionStatement { Expression: not BoundArrayCall } or BoundBreak or BoundContinue => true,
        _ => false,
    };

    private void LowerArrayCall(BoundArrayCall call)
    {
        var collection = CapturePlace(Place(call.Collection));
        var arguments = CaptureValueArguments(call.Arguments);
        if (TrySpecializedArrayCall(call, collection)) return;
        if (TryUnrollArrayCalls(collection, arguments.IsEmpty ? 64 : 8, element =>
            _body.Add(new IrEval(MakeCall(call.Method, element, arguments, IrTypes.Void, call.Arguments))))) return;
        LowerArrayLoop(call.Syntax, collection, (element, _) =>
            _body.Add(new IrEval(MakeCall(call.Method, element, arguments, IrTypes.Void, call.Arguments))), incremental: true);
    }

    private IrExpr? LowerEmit(BoundEmit emit)
    {
        var arguments = CaptureValueArguments(emit.Arguments);
        if (emit.Event.Subscriptions.Count == 0)
            return emit.Event.ReturnsVoid ? null : new IrConst(IrTypes.Bool, false);

        var consumed = emit.Event.ReturnsVoid ? null : Temp(IrTypes.Bool);
        var end = consumed is null ? (int?)null : NewLabel();
        if (consumed is not null) _body.Add(new IrAssign(consumed, new IrConst(IrTypes.Bool, false)));

        foreach (var (source, handler, position) in emit.Event.Subscriptions)
        {
            var passed = position is { } item ? arguments.Insert(0, new IrConst(IrTypes.Int, (long)item)) : arguments;
            var root = new IrRootPlace(_l.MapType(handler.Owner, emit.Syntax.Span));
            var sourcePlace = _l.PlaceOf(source, root, null, source.Syntax.Span);
            var matches = new IrBinary(IrBinaryOp.Eq, new IrAddressOf(_self), new IrAddressOf(sourcePlace), IrTypes.Bool);
            var skip = NewLabel();
            _body.Add(new IrJumpIfFalse(matches, skip));
            if (consumed is null)
            {
                _body.Add(new IrEval(MakeCall(handler, root, passed, IrTypes.Void)));
            }
            else
            {
                _body.Add(new IrJumpIfFalse(MakeCall(handler, root, passed, IrTypes.Bool), skip));
                _body.Add(new IrAssign(consumed, new IrConst(IrTypes.Bool, true)));
                _body.Add(new IrJump(end!.Value));
            }
            _body.Add(new IrLabel(skip));
        }

        if (consumed is null) return null;
        _body.Add(new IrLabel(end!.Value));
        return new IrLoad(consumed);
    }

    private IrExpr LowerArrayAggregate(BoundArrayAggregate aggregate)
    {
        var collection = CapturePlace(Place(aggregate.Collection));
        foreach (var call in aggregate.ProjectedCalls)
        {
            _projectedArguments.Add(call, CaptureValueArguments(call.Arguments));
        }
        var result = aggregate.Operator is ArrayAggregate.Any or ArrayAggregate.All or ArrayAggregate.None or ArrayAggregate.Count
            ? LowerBooleanAggregate(aggregate.Syntax, aggregate.Operator, collection, Project)
            : LowerNumericAggregate(aggregate, collection, Project);
        foreach (var call in aggregate.ProjectedCalls) _projectedArguments.Remove(call);
        return result;

        IrExpr Project(IrPlace element)
        {
            // A member of an indirectly addressed array element uses the reference-member path in xPRO.
            if (element is IrElementPlace { Type: IrStructType } entry && HasReferenceBase(entry.Array))
            {
                element = CapturePlace(entry);
            }
            _aliases[aggregate.Element] = element;
            var value = Expr(aggregate.Projection, root: true);
            _aliases.Remove(aggregate.Element);
            return value;
        }
    }

    private IrExpr LowerArrayMembership(BoundArrayMembership membership)
    {
        var value = Expr(membership.Comparison.Left, root: true);
        if (value.Type is IrStringType && value is not IrConst)
        {
            // A later array selector can mutate the original string, so save its contents.
            var snapshot = StringTemp(Capacity(value));
            AssignString(snapshot, value);
            value = new IrLoad(snapshot);
        }
        else
        {
            value = CaptureValue(value);
        }

        var collection = CapturePlace(Place(membership.Collection));
        return LowerBooleanAggregate(membership.Syntax, ArrayAggregate.Any, collection, element =>
        {
            _aliases.Add(membership.Element, element);
            var candidate = Expr(membership.Comparison.Right);
            _aliases.Remove(membership.Element);
            return Comparison(IrBinaryOp.Eq, value, candidate);
        });
    }

    private IrExpr LowerBooleanAggregate(Node syntax, ArrayAggregate op, IrPlace collection, Func<IrPlace, IrExpr> project)
    {
        var count = op == ArrayAggregate.Count;
        var any = op == ArrayAggregate.Any;
        var initial = count ? new IrConst(IrTypes.Int, 0L) : new IrConst(IrTypes.Bool, !any);
        var result = Temp(initial.Type);
        _body.Add(new IrAssign(result, initial));

        LowerArrayLoop(syntax, collection, (element, _) =>
        {
            var (next, end) = _jumpTargets.Peek();
            var predicate = project(element);
            if (op == ArrayAggregate.All)
            {
                predicate = new IrUnary(IrUnaryOp.Not, predicate, IrTypes.Bool);
            }
            _body.Add(new IrJumpIfFalse(predicate, next!.Value));
            IrExpr update = count
                ? new IrBinary(IrBinaryOp.Add, new IrLoad(result), new IrConst(IrTypes.Int, 1L), IrTypes.Int)
                : new IrConst(IrTypes.Bool, any);
            _body.Add(new IrAssign(result, update));
            if (!count) _body.Add(new IrJump(end));
        }, incremental: true);
        return new IrLoad(result);
    }

    private IrExpr LowerNumericAggregate(BoundArrayAggregate aggregate, IrPlace collection, Func<IrPlace, IrExpr> project)
    {
        var at = aggregate.Syntax.Span;
        var resultType = _l.MapType(aggregate.Type, at);
        if (collection.Type is not (IrArrayType or IrSliceType))
        {
            _l.Error(at, "iteration over this collection");
            return Default(resultType);
        }
        var extrema = aggregate.Operator is ArrayAggregate.Min or ArrayAggregate.Max;
        // R3-07: min and max of a narrow projection keep its 32-bit intermediate, as ?: does (R3-04)
        var result = Temp(extrema ? IntermediateStorage(resultType) : resultType);
        var length = ArrayLength(collection);
        var fallback = collection.Type is IrArrayType { Length: > 0 } ? null : aggregate.EmptyFallback;
        int? emptyLabel = null;
        if (fallback is not null)
        {
            length = CaptureValue(length);
            emptyLabel = NewLabel();
            _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ne, length, Default(length.Type), IrTypes.Bool), emptyLabel.Value));
        }
        if (!extrema) _body.Add(new IrAssign(result, Default(resultType)));
        // A06: like clamp, min and max of reals give NaN when any element is NaN, whatever its position. Every element
        // is still evaluated; once a NaN is found nothing is compared with it any more.
        var invalid = extrema && resultType is IrScalarType { Kind: IrScalar.Float or IrScalar.Double }
            ? Temp(IrTypes.Bool)
            : null;
        if (invalid is not null) _body.Add(new IrAssign(invalid, new IrConst(IrTypes.Bool, false)));

        LowerArrayLoop(aggregate.Syntax, collection, (element, index) =>
        {
            var sample = Hoist(project(element));
            if (extrema)
            {
                // Use the same sample for comparison and storage, even if a field can change externally.
                sample = CaptureValue(sample);
                if (invalid is not null)
                {
                    var number = NewLabel();
                    _body.Add(new IrJumpIfFalse(IrLocalOptimizer.RealTest(IrUnaryOp.IsNaN, sample), number));
                    _body.Add(new IrAssign(result, sample));
                    _body.Add(new IrAssign(invalid, new IrConst(IrTypes.Bool, true)));
                    _body.Add(new IrJump(_jumpTargets.Peek().Continue!.Value));
                    _body.Add(new IrLabel(number));
                    _body.Add(new IrJumpIfFalse(new IrUnary(IrUnaryOp.Not, new IrLoad(invalid), IrTypes.Bool),
                        _jumpTargets.Peek().Continue!.Value));
                }
                var store = NewLabel();
                _body.Add(new IrJumpIfFalse(
                    new IrBinary(IrBinaryOp.Ne, new IrLoad(index!), new IrConst(IrTypes.Int, 0L), IrTypes.Bool), store));
                var comparison = aggregate.Operator == ArrayAggregate.Min ? IrBinaryOp.Lt : IrBinaryOp.Gt;
                _body.Add(new IrJumpIfFalse(
                    new IrBinary(comparison, sample, Loaded(result, resultType), IrTypes.Bool), _jumpTargets.Peek().Continue!.Value));
                _body.Add(new IrLabel(store));
                _body.Add(new IrAssign(result, sample));
            }
            else
            {
                if (sample.Type != resultType) sample = new IrConvert(sample, resultType);
                _body.Add(new IrAssign(result, new IrBinary(IrBinaryOp.Add, new IrLoad(result), sample, resultType)));
            }
        }, length);
        IrExpr value = Loaded(result, resultType);
        if (aggregate.Operator == ArrayAggregate.Average)
        {
            IrExpr divisor = length is IrConst { Value: long count }
                ? new IrConst(IrTypes.Double, (double)count)
                : new IrConvert(length, IrTypes.Double);
            value = new IrBinary(IrBinaryOp.Div, value, divisor, IrTypes.Double);
            if (emptyLabel is not null) _body.Add(new IrAssign(result, value));
        }

        if (emptyLabel is not int empty || fallback is null) return value;
        var end = NewLabel();
        _body.Add(new IrJump(end));
        _body.Add(new IrLabel(empty));
        _body.Add(new IrAssign(result, Expr(fallback, root: true)));
        _body.Add(new IrLabel(end));
        return Loaded(result, resultType);
    }

    private ImmutableArray<IrExpr> CaptureValueArguments(ImmutableArray<BoundArgument> arguments)
    {
        var values = new IrExpr[arguments.Length];
        // A callee can mutate the sources of value arguments before the next call.
        foreach (var (arg, parameter) in BoundArgument.InSourceOrder(arguments))
        {
            values[parameter] = CaptureValue(LowerArgument(arg));
        }
        return [.. values];
    }

    private static IrExpr ArrayLength(IrPlace collection) => collection.Type switch
    {
        IrArrayType a => new IrConst(IrTypes.Int, (long)a.Length),
        IrSliceType => new IrLoad(new IrFieldPlace(collection, "count", IrTypes.UInt)),
        _ => throw new InvalidOperationException(collection.Type.ToString()),
    };

    private void LowerArrayLoop(Node syntax, IrPlace collection, Action<IrPlace, IrLocalPlace?> lowerBody, IrExpr? length = null,
        bool incremental = false)
    {
        var elementType = collection.Type switch
        {
            IrArrayType a => a.Element,
            IrSliceType s => s.Element,
            _ => null,
        };
        if (elementType is null)
        {
            _l.Error(syntax.Span, "iteration over this collection");
            return;
        }

        if (incremental && length is null && TryIncrementalLoop(collection, lowerBody)) return;

        var count = length ?? ArrayLength(collection);
        var index = new IrLocalPlace(DeclareLocal($"__i{_nextTemp++}", IrTypes.Int), IrTypes.Int);
        _body.Add(new IrAssign(index, new IrConst(IrTypes.Int, 0L)));
        var top = NewLabel();
        var next = NewLabel();
        var end = NewLabel();
        _body.Add(new IrLabel(top));
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Lt, new IrLoad(index), count, IrTypes.Bool), end));

        // The private loop index starts at zero and is advanced only here, after the body.
        // For a fixed array the loop guard already proves the index is within its bounds.
        var element = IterationElement(collection, new IrLoad(index), elementType,
            collection.Type is IrArrayType array && count is IrConst { Value: long n } && n >= 0 && n <= array.Length);

        _jumpTargets.Push((next, end));
        lowerBody(element, index);
        _jumpTargets.Pop();
        _body.Add(new IrLabel(next));
        _body.Add(new IrAssign(index, new IrBinary(IrBinaryOp.Add, new IrLoad(index), new IrConst(IrTypes.Int, 1L), IrTypes.Int)));
        _body.Add(new IrJump(top));
        _body.Add(new IrLabel(end));
    }

    /// <summary>
    /// O06: incremental addressing over a fixed array of instances or data structures at a static address. A private pointer
    /// starts at element 0 and is advanced by the element size after the body, so the body reaches the element through the
    /// pointer instead of base + index × size at every access. The loop guard compares the pointer with the address of the
    /// last element. The order of iterations, break and continue are those of the index loop; no index exists for the body.
    /// </summary>
    private bool TryIncrementalLoop(IrPlace collection, Action<IrPlace, IrLocalPlace?> lowerBody)
    {
        if (!_l.Compilation.Options.Optimizations.HasFlag(OptimizationPasses.LoopUnrolling)
            || collection.Type is not IrArrayType { Length: > 0, Element: IrStructType { IsIec: false } elementType } array
            || !StaticReceiver(collection))
            return false;

        _l.Report.Add("O06", "incremental-loops");
        var pointerType = new IrPointerType(elementType);
        var pointer = new IrLocalPlace(DeclareLocal($"__p{_nextTemp++}", pointerType), pointerType);
        _body.Add(new IrAssign(pointer, new IrAddressOf(
            new IrElementPlace(collection, new IrConst(IrTypes.Int, 0L), elementType) { IndexInRange = true })));
        var last = new IrAddressOf(
            new IrElementPlace(collection, new IrConst(IrTypes.Int, (long)(array.Length - 1)), elementType) { IndexInRange = true });
        var top = NewLabel();
        var next = NewLabel();
        var end = NewLabel();
        _body.Add(new IrLabel(top));
        _body.Add(new IrJumpIfFalse(new IrUnary(IrUnaryOp.Not,
            new IrBinary(IrBinaryOp.Gt, new IrLoad(pointer), last, IrTypes.Bool), IrTypes.Bool), end));

        _jumpTargets.Push((next, end));
        lowerBody(new IrDerefPlace(new IrLoad(pointer), elementType), null);
        _jumpTargets.Pop();
        _body.Add(new IrLabel(next));
        // The next element: element 1 of a two-element array at the pointer (pointer + element size).
        _body.Add(new IrAssign(pointer, new IrAddressOf(new IrElementPlace(
            new IrDerefPlace(new IrLoad(pointer), new IrArrayType(elementType, 2)), new IrConst(IrTypes.Int, 1L), elementType)
            { IndexInRange = true })));
        _body.Add(new IrJump(top));
        _body.Add(new IrLabel(end));
        return true;
    }

    private IrPlace IterationElement(IrPlace collection, IrExpr index, IrType elementType, bool inRange)
    {
        IrPlace element = new IrElementPlace(collection, index, elementType) { IndexInRange = inRange };
        switch (elementType)
        {
            case IrPointerType p:
                element = new IrDerefPlace(new IrLoad(element), p.Target);
                break;
            case IrInterfaceRefType:
            {
                var pointer = Temp(IrTypes.Pointer);
                _body.Add(new IrAssign(pointer, new IrAddressOf(element)));
                element = new IrDerefPlace(new IrLoad(pointer), elementType);
                break;
            }
        }

        return element;
    }

    private bool TryUnrollArrayCalls(IrPlace collection, int limit, Action<IrPlace> lowerBody)
    {
        if (!_l.Compilation.Options.Optimizations.HasFlag(OptimizationPasses.LoopUnrolling)
            || collection.Type is not IrArrayType array || array.Length > limit || !StaticReceiver(collection))
            return false;
        _l.Report.Add("O06", "unrolled-loops");
        _l.Report.Add("O06", "unrolled-iterations", array.Length);
        for (var i = 0; i < array.Length; i++)
            lowerBody(IterationElement(collection, new IrConst(IrTypes.Int, (long)i), array.Element, true));
        return true;
    }

    private static IrConst Default(IrType type) => type switch
    {
        IrStringType => new IrConst(type, ""),
        IrScalarType { Kind: IrScalar.Bool } => new IrConst(type, false),
        IrScalarType { Kind: IrScalar.Float or IrScalar.Double } => new IrConst(type, 0.0),
        _ => new IrConst(type, 0L),
    };

    // --- places --------------------------------------------------------------------------------

    private IrPlace? LocalPlace(VariableSymbol v)
    {
        if (_aliases.TryGetValue(v, out var alias)) return alias;
        switch (v)
        {
            case LocalSymbol l when _localNames.TryGetValue(l, out var name):
            {
                if (l.IsRef && l.Type is InterfaceSymbol i)
                {
                    return new IrLocalPlace(name, new IrInterfaceRefType(i.FullName));
                }

                var valueType = _l.MapType(l.Type, l.Location);
                return l.IsRef
                    ? new IrDerefPlace(new IrLoad(new IrLocalPlace(name, new IrPointerType(valueType))), valueType)
                    : new IrLocalPlace(name, valueType);
            }
            case ParameterSymbol p when _callable.Parameters.Contains(p):
            {
                var type = _l.ParameterType(p);
                IrPlace slot = _localNames.TryGetValue(p, out var localName)
                    ? new IrLocalPlace(localName, type)
                    : new IrParamPlace(_paramBlock, _paramNames[p.Ordinal], type);
                return type is IrPointerType pointer
                    ? new IrDerefPlace(new IrLoad(slot), pointer.Target)
                    : slot;
            }
            default:
                return null;
        }
    }

    private IrPlace Place(BoundExpression e) => CacheBitReference(_l.PlaceOf(e, _inlineReceiver ?? _self, LocalPlace, e.Syntax.Span));

    // --- published structs and arrays (D-074) --------------------------------------------------------

    /// <summary>A published struct or array is a set of cells of the mirror: the assignment to or from it copies member by member.</summary>
    private bool TryLowerPublicAggregateAssignment(BoundAssignment a)
    {
        if (a.Target.Type is not (StructTypeSymbol { IsIec: false } or ArrayTypeSymbol { Length: not null })) return false;
        if (!IsPublishedPlace(a.Target) && !IsPublishedPlace(a.Value)) return false;
        if (a.Target is not (BoundVariableAccess or BoundElementAccess) || a.Value is not (BoundVariableAccess or BoundElementAccess))
        {
            _l.Error(a.Syntax.Span, "assignment of a published struct or array from or to a computed value (copy the members one by one)");
            return true;
        }

        var target = Stabilize(Place(a.Target));
        var source = Stabilize(Place(a.Value));
        // D-075: a struct whose published side has an address (root, named element, constant index) is one block move: the mirror type
        // and the Takt type have the same members in the same order, so Mosaic gives them the same layout.
        if (target.Type is IrStructType { IsData: true, IsIec: false } && !NeedsMemberCopy(target) && !NeedsMemberCopy(source))
        {
            _body.Add(new IrAssign(target, new IrLoad(source)));
            return true;
        }

        CopyMembers(target, source, a.Target.Type, a.Syntax.Span);
        return true;
    }

    /// <summary>A place under an element of a published array with a run-time index has no fixed address.</summary>
    private static bool NeedsMemberCopy(IrPlace place) => place switch
    {
        IrPublicArrayPlace => true,
        IrFieldPlace f => NeedsMemberCopy(f.Base),
        IrElementPlace e => NeedsMemberCopy(e.Array),
        _ => false,
    };

    private bool IsPublishedPlace(BoundExpression e) => e switch
    {
        BoundVariableAccess { Variable: GlobalSymbol g } => _l.IsPublished(g),
        BoundVariableAccess { Receiver: { } receiver } => IsPublishedPlace(receiver),
        BoundElementAccess element => IsPublishedPlace(element.Array),
        _ => false,
    };

    /// <summary>The run-time index of an element is evaluated once, before its members are copied.</summary>
    private IrPlace Stabilize(IrPlace place) => place is IrPublicArrayPlace { Index: { } index } published && index is not IrConst
        ? published with { Index = CaptureValue(index) }
        : CapturePlace(place);

    private void CopyMembers(IrPlace target, IrPlace source, TypeSymbol type, SourceSpan at)
    {
        switch (type)
        {
            case StructTypeSymbol { IsIec: false } s:
                foreach (var field in s.Fields)
                {
                    var t = _l.MapType(field.Type, at);
                    CopyMembers(_l.FieldOf(target, field.Name, t), _l.FieldOf(source, field.Name, t), field.Type, at);
                }

                break;

            case ArrayTypeSymbol { Length: { } n } array:
            {
                var element = _l.MapType(array.Element, at);
                for (var i = 0; i < n; i++)
                {
                    var index = new IrConst(IrTypes.Int, (long)i);
                    CopyMembers(_l.ElementOf(target, index, element, at), _l.ElementOf(source, index, element, at), array.Element, at);
                }

                break;
            }

            default:
                if (target.Type is IrStringType) AssignString(target, new IrLoad(source));
                else _body.Add(new IrAssign(target, new IrLoad(source)));
                break;
        }
    }

    private (IrPlace Array, IrExpr Index) LowerIndex(IrPlace array, BoundExpression index)
    {
        var before = _body.Count;
        var value = Expr(index);
        if (_body.Count != before) array = CapturePlace(array, before);
        if (_exportRead && Integer(value) is { } known && array.Type is IrArrayType { Length: var length } && known >= 0 && known < length)
            value = new IrConst(IrTypes.Int, known);
        return (array, value);

        static long? Integer(IrExpr e) => e switch
        {
            IrConst { Value: long v } => v,
            IrConvert { Type: IrScalarType { Kind: IrScalar.Int or IrScalar.UInt } } c => Integer(c.Operand),
            _ => null,
        };
    }

    // Fixed addresses and already bound references cannot change inside an expression.
    // A computed index must be checked before evaluating the next operand or argument.
    private static bool HasRuntimeAddress(IrPlace place) => place switch
    {
        IrElementPlace e => e.Array.Type is IrSliceType || e.Index is not IrConst || HasRuntimeAddress(e.Array),
        IrFieldPlace f => HasRuntimeAddress(f.Base),
        IrDerefPlace { Pointer: IrLoad l } => HasRuntimeAddress(l.Place),
        _ => false,
    };

    private static bool HasReferenceBase(IrPlace place) => place switch
    {
        IrDerefPlace => true,
        IrFieldPlace field => HasReferenceBase(field.Base),
        IrElementPlace element => HasReferenceBase(element.Array),
        _ => false,
    };

    /// <summary>
    /// L53: the target addresses are taken first, then every value is read into a temporary (a string into a temporary
    /// of the target's kind), and only then the targets are written in their order.
    /// </summary>
    private void LowerMultiAssignment(BoundMultiAssignment multi)
    {
        var targets = multi.Assignments.Select(a => CapturePlace(Place(a.Target))).ToArray();
        var values = new IrExpr[targets.Length];
        for (var i = 0; i < targets.Length; i++)
        {
            var source = multi.Assignments[i].Value;
            if (targets[i].Type is IrStringType text)
            {
                var copy = StringTemp(text.Capacity, text.IsTracked);
                AssignString(copy, Expr(source));
                values[i] = new IrLoad(copy);
            }
            else
            {
                var value = Expr(source);
                values[i] = CaptureValue(value);
            }
        }

        for (var i = 0; i < targets.Length; i++)
        {
            if (targets[i].Type is IrStringType) AssignString(targets[i], values[i]);
            else _body.Add(new IrAssign(targets[i], values[i]));
        }
    }

    private void LowerChainedAssignment(BoundChainedAssignment chain)
    {
        var places = chain.Targets.Select(target => target is BoundPropertyAccess property
            ? property.Receiver is { } receiver ? CapturePlace(Place(receiver)) : _self
            : CapturePlace(Place(target))).ToArray();
        var value = CaptureValue(Expr(chain.Value));
        for (var i = places.Length - 1; i >= 0; i--)
        {
            if (chain.Targets[i] is BoundPropertyAccess property)
                _body.Add(new IrEval(MakeCall(property.Property.Setter!, places[i], [value], IrTypes.Void)));
            else
                _body.Add(new IrAssign(places[i]!, value));
        }
    }

    /// <summary>
    /// Does evaluating <paramref name="value"/> only read? Constants, loads, operators, conversions and range checks do; a call,
    /// an edge (it updates its bit) or anything else is not known to (D-068).
    /// </summary>
    private static bool PlainRead(IrExpr value) => value switch
    {
        IrConst => true,
        IrLoad l => PlainRead(l.Place),
        IrAddressOf a => PlainRead(a.Place),
        IrBinary b => PlainRead(b.Left) && PlainRead(b.Right),
        IrUnary u => PlainRead(u.Operand),
        IrConvert c => PlainRead(c.Operand),
        IrIndexCheck ic => PlainRead(ic.Operand),
        _ => false,
    };

    private static bool PlainRead(IrPlace place) => place switch
    {
        IrElementPlace e => PlainRead(e.Index) && PlainRead(e.Array),
        IrFieldPlace f => PlainRead(f.Base),
        IrDerefPlace d => PlainRead(d.Pointer),
        _ => true,
    };

    private IrPlace CapturePlace(IrPlace place, int? before = null) => HasRuntimeAddress(place)
        ? new IrDerefPlace(CaptureValue(PointerTo(place), before), place.Type)
        : place;

    private void LowerBitAssignment(BoundBitAssignment assignment)
    {
        var selection = assignment.Target;
        var target = CapturePlace(Place(selection.Receiver));
        var registerMask = ((BuiltinTypeSymbol)selection.Receiver.Type).IntegerRange.Max;
        IrConst Bits(long value) => new(target.Type, value);
        var mask = CaptureValue(BitMask(selection, target.Type));
        IrExpr keepMask = mask is IrConst { Value: long constantMask }
            ? Bits(registerMask & ~constantMask)
            : new IrUnary(IrUnaryOp.BitNot, mask, target.Type);

        if (assignment.Value.ConstantValue is true)
        {
            _body.Add(new IrAssign(target, new IrBinary(IrBinaryOp.Or, new IrLoad(target), mask, target.Type)));
            return;
        }

        IrExpr inserted;
        switch (assignment.Value.ConstantValue)
        {
            case long value:
                inserted = Bits(value << selection.Low);
                break;
            case false:
                inserted = Bits(0);
                break;
            case null when selection.Type == BuiltinTypeSymbol.Bool:
            {
                var slot = Temp(target.Type);
                var done = NewLabel();
                _body.Add(new IrAssign(slot, Bits(0)));
                _body.Add(new IrJumpIfFalse(Expr(assignment.Value, root: true), done));
                _body.Add(new IrAssign(slot, mask));
                _body.Add(new IrLabel(done));
                inserted = new IrLoad(slot);
                break;
            }
            default:
                inserted = LowerBitRangeValue(assignment.Value, selection, target.Type);
                break;
        }

        // Read after evaluating the RHS so any changes it makes to other bits survive the write.
        var kept = new IrBinary(IrBinaryOp.And, new IrLoad(target), keepMask, target.Type);
        var valueToStore = keepMask is IrConst { Value: 0L } ? inserted : inserted is IrConst { Value: 0L } ? kept
            : new IrBinary(IrBinaryOp.Or, kept, inserted, target.Type);
        _body.Add(new IrAssign(target, valueToStore));
    }

    private IrExpr LowerBitRangeValue(BoundExpression expression, BoundBitSelection selection, IrType registerType)
    {
        var type = (BuiltinTypeSymbol)expression.Type;
        IrExpr value = new IrConvert(Expr(expression), IrTypes.UInt);
        if (selection.Width < 32 || type.IsSigned)
        {
            value = CaptureValue(value);
            // The logical shift exposes any bits outside the field, including the sign bit of a negative value.
            var highBits = new IrBinary(IrBinaryOp.Shr, value,
                new IrConst(IrTypes.Int, (long)Math.Min(selection.Width, 31)), IrTypes.UInt);
            _body.Add(new IrAssign(Temp(IrTypes.Int), new IrIndexCheck(highBits, 1)));
        }

        return selection.Low == 0 ? new IrConvert(value, registerType)
            : new IrBinary(IrBinaryOp.Shl, value, new IrConst(IrTypes.Int, (long)selection.Low), registerType);
    }

    private void LowerFlagUpdate(BoundFlagUpdate update)
    {
        var target = CapturePlace(Place(update.Target));
        IrExpr original = new IrLoad(target);
        var beforeMask = _body.Count;
        var mask = Expr(update.Mask);
        if (_body.Count != beforeMask) original = CaptureValue(original, beforeMask);
        var op = update.Operator switch
        {
            BinaryOperator.BitwiseOr => IrBinaryOp.Or,
            BinaryOperator.BitwiseAnd => IrBinaryOp.And,
            BinaryOperator.BitwiseXor => IrBinaryOp.Xor,
            _ => throw new InvalidOperationException(update.Operator.ToString()),
        };
        _body.Add(new IrAssign(target, new IrBinary(op, original, mask, target.Type)));
    }

    private readonly Dictionary<BoundUpdateInput, IrExpr> _updateInputs = new(ReferenceEqualityComparer.Instance);

    private IrExpr LowerUpdate(BoundUpdate update, bool discard)
    {
        var property = update.Target as BoundPropertyAccess;
        var valueType = _l.MapType(update.Type, update.Syntax.Span);
        IrPlace? receiver = null;
        IrPlace? target = null;
        IrExpr original;
        if (property is not null)
        {
            receiver = property.Receiver is { } owner ? CapturePlace(Place(owner)) : _self;
            original = MakeCall(property.Property.Getter!, receiver, [], valueType);
        }
        else
        {
            target = CapturePlace(Place(update.Target));
            original = new IrLoad(target);
        }

        // Snapshot the old value before a call or update in the RHS can change it.
        if (property is not null || update.Syntax is not UpdateExpression || (update.Postfix && !discard))
            original = CaptureValue(original);
        _updateInputs.Add(update.Input, original);
        var value = Expr(update.Value);
        _updateInputs.Remove(update.Input);

        if (!discard && !update.Postfix)
        {
            // The value of a prefix update has the storage width, including after overflow.
            var result = Temp(valueType);
            _body.Add(new IrAssign(result, value));
            value = new IrLoad(result);
        }

        if (property is not null)
            _body.Add(new IrEval(MakeCall(property.Property.Setter!, receiver, [value], IrTypes.Void)));
        else
            _body.Add(new IrAssign(target!, value));
        return update.Postfix ? original : value;
    }

    // --- expressions ----------------------------------------------------------------------------

    /// <summary>
    /// Lowers an expression. Calls that are not at the root are evaluated into temporaries (D-027);
    /// at the root a call stays in place (statement, assignment value, condition, return value).
    /// </summary>
    private IrExpr Expr(BoundExpression e, bool root = false)
    {
        var result = ExprCore(e);
        return root || result is not (IrCall or IrIecFnCall or IrInterfaceCall) ? result : Hoist(result);
    }

    // --- strings (D-050) --------------------------------------------------------------------------

    private void LowerStringAppend(BoundStringAppend append)
    {
        var target = CapturePlace(Place(append.Target));
        if (IsJson(append.Value))
        {
            LowerJsonAppend(target, append.Value);
            return;
        }

        if (target.Type is IrStringType { IsTracked: true } tracked)
        {
            IrLocalPlace? original = null;
            if (NeedsShortCircuit(append.Value))
            {
                original = StringTemp(tracked.Capacity, tracked: true);
                _body.Add(new IrAssign(original, new IrLoad(target)));
            }

            var addition = StringOperand(append.Value, captureAddress: true);
            if (addition is IrLoad { Place: var source } && !AreDisjointStrings(target, source)
                && (source is not IrLocalPlace local || !_temporaries.Contains(local)))
            {
                var snapshot = StringTemp(Capacity(addition), ((IrStringType)addition.Type).IsTracked);
                _body.Add(new IrAssign(snapshot, addition));
                addition = new IrLoad(snapshot);
            }

            if (original is not null) AssignString(target, new IrLoad(original));
            if (addition is not IrConst { Value: "" }) LowerStringAppendAtTerminator(target, addition);
            return;
        }
        if (ByteString.LengthOf(append.Value.ConstantValue) is int textLength)
        {
            if (textLength != 0)
            {
                LowerStringAppendAtTerminator(target, new IrConst(_l.MapType(append.Value.Type, append.Value.Syntax.Span), append.Value.ConstantValue!));
            }
            return;
        }

        // Evaluating a value without calls or checks cannot change the target: its parts can be built first. Parts which
        // do not share storage with the target are then written at its terminator, all with one search for it (X11).
        if (!NeedsShortCircuit(append.Value))
        {
            var value = Expr(append.Value);
            var parts = (value is IrStringConcat concat ? concat.Parts : [value])
                .Select((part, i) => part is IrConst or IrLoad || part is IrConvert && i == 0 ? part : Materialize(part))
                .ToImmutableArray();
            IrExpr suffixValue = parts.Length == 1 ? parts[0] : new IrStringConcat(parts);
            if (parts.All(part => CanReadWhileWriting(target, part)))
            {
                LowerStringAppendAtTerminator(target, suffixValue);
                return;
            }

            // a part reads the target: build the whole result beside it
            AssignString(target, new IrStringConcat([new IrLoad(target), .. parts.Select(AfterOtherText)]));
            return;
        }

        var prefix = StringTemp(((IrStringType)target.Type).Capacity);
        // The right operand can write to the target. Read the original contents before evaluating it.
        _body.Add(new IrAssign(prefix, new IrLoad(target)));
        var suffix = StringOperand(append.Value);
        AssignString(target, new IrStringConcat([new IrLoad(prefix), suffix]));
    }

    /// <summary>
    /// True when two places certainly do not share bytes. Both must be reached without a reference: from a local, a global
    /// or <c>this</c>, by fields and constant indices. Different locals and globals are separate storage, a local is no part
    /// of the instance <c>this</c>, and neither is a global string. A member of a global may be a member of <c>this</c>.
    /// Two paths with the same root are separate when they differ in a field or index.
    /// </summary>
    private static bool AreDisjointStrings(IrPlace target, IrPlace source)
    {
        if (DirectPath(target) is not var (targetRoot, targetSteps) || DirectPath(source) is not var (sourceRoot, sourceSteps))
            return false;
        if (targetRoot != sourceRoot)
        {
            // the method may run on a global instance: g.text is then this.text
            if (targetRoot == "this" && sourceRoot.StartsWith("global ", StringComparison.Ordinal)) return sourceSteps.Count == 0;
            if (sourceRoot == "this" && targetRoot.StartsWith("global ", StringComparison.Ordinal)) return targetSteps.Count == 0;
            return true;
        }
        return targetSteps.Zip(sourceSteps).Any(pair => !Equals(pair.First, pair.Second));
    }

    private static (string Root, List<object> Steps)? DirectPath(IrPlace place)
    {
        switch (place)
        {
            case IrLocalPlace local:
                return ("local " + local.Name, []);
            case IrGlobalPlace global:
                return ("global " + global.Name, []);
            case IrThisPlace:
                return ("this", []);
            case IrFieldPlace field when DirectPath(field.Base) is var (root, steps):
                steps.Add(field.Field);
                return (root, steps);
            case IrElementPlace { Index: IrConst { Value: long index }, Array.Type: not IrSliceType } element
                when DirectPath(element.Array) is var (root, steps):
                steps.Add(index);
                return (root, steps);
            default:
                return null;
        }
    }

    private void LowerStringAppendAtTerminator(IrPlace target, IrExpr suffix)
    {
        var type = (IrStringType)target.Type;
        var capacity = new IrConst(IrTypes.Int, (long)type.Capacity);
        var length = Temp(IrTypes.Int);
        var done = NewLabel();
        var targetValue = new IrLoad(target);
        _body.Add(new IrAssign(length, new IrStringOp("LEN", [targetValue], IrTypes.Int)));
        if (type.IsTracked)
        {
            var remaining = new IrBinary(IrBinaryOp.Sub, capacity, new IrLoad(length), IrTypes.Int);
            IrExpr lengthOfSuffix = suffix is IrConst literal && ByteString.LengthOf(literal.Value) is int suffixLength
                ? new IrConst(IrTypes.Int, (long)suffixLength)
                : new IrStringOp("LEN", [suffix], IrTypes.Int);
            var overflow = new IrBinary(IrBinaryOp.Gt, lengthOfSuffix, remaining, IrTypes.Bool);
            IrExpr lost = new IrBinary(IrBinaryOp.Or, new IrStringOp("TRUNCATED", [targetValue], IrTypes.Bool),
                overflow, IrTypes.Bool);
            if (suffix.Type is IrStringType { IsTracked: true })
                lost = new IrBinary(IrBinaryOp.Or, lost, new IrStringOp("TRUNCATED", [suffix], IrTypes.Bool), IrTypes.Bool);
            var bit = new IrBinary(IrBinaryOp.And, new IrConvert(lost, IrTypes.UInt), new IrConst(IrTypes.UInt, 1L), IrTypes.UInt);
            _body.Add(new IrAssign(new IrDerefPlace(PointerTo(target), new IrScalarType(IrScalar.Byte)), bit));
        }
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Lt, new IrLoad(length), capacity, IrTypes.Bool), done));
        _body.Add(suffix switch
        {
            IrConst literal => new IrAppendStringLiteral(target, length, literal),
            IrLoad load => new IrAppendStringVariable(target, length, load.Place),
            _ => new IrAppendStringValue(target, length, suffix),
        });
        _body.Add(new IrLabel(done));
    }

    /// <summary>
    /// <c>target = value</c> for a string. The backend copies a constant or a variable directly; any other value (a
    /// concatenation, a string function, a conversion, a function result) is built in a fresh temporary first, because
    /// building clears the destination and the value may read the target (<c>s = s.Left(3)</c>), as the ST compiler does.
    /// </summary>
    private void AssignString(IrPlace target, IrExpr value)
    {
        var text = (IrStringType)target.Type;
        if (text.IsTracked)
        {
            if (value is IrCall or IrIecFnCall or IrInterfaceCall)
            {
                var pointer = Temp(IrTypes.Pointer);
                _body.Add(new IrAssign(pointer, value));
                value = new IrLoad(new IrDerefPlace(new IrLoad(pointer), value.Type));
            }

            // TaktFuzz N-015: SCNV cuts without a trace, so a text which may be longer is converted in full beside the target
            if (value is IrConvert { Type: IrStringType } conversion && TextLimit(conversion.Operand.Type) is var limit && limit > text.Capacity)
            {
                var full = StringTemp(limit);
                _body.Add(new IrAssign(full, conversion with { Type = new IrStringType(limit) }));
                value = new IrLoad(full);
            }

            if (value is IrLoad { Place: var source })
            {
                if (source == target) return;
                source = CapturePlace(source);
                value = new IrLoad(source);
                if (!AreDisjointStrings(target, source) && (source is not IrLocalPlace local || !_temporaries.Contains(local)))
                {
                    var snapshot = StringTemp(Math.Min(text.Capacity, Capacity(value)), tracked: true);
                    _body.Add(new IrAssign(snapshot, value));
                    value = new IrLoad(snapshot);
                }
            }
        }

        // TaktFuzz N-004: the backend clears the target before it copies, so a source that may be the target at run time
        // (a[i] = a[j], a reference, a ref parameter) is copied only when the addresses differ. Two string places either
        // are the same string or share no byte, so equal addresses are the only overlap.
        if (!text.IsTracked && value is IrLoad { Place: var aliased } && aliased != target
            && !AreDisjointStrings(target, aliased) && !DifferentMembers(target, aliased)
            && !IsTemporary(aliased) && !IsTemporary(target))
        {
            var to = CapturePlace(target);
            var from = CapturePlace(aliased);
            var same = NewLabel();
            _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ne, PointerTo(to), PointerTo(from), IrTypes.Bool), same));
            _body.Add(new IrAssign(to, new IrLoad(from)));
            _body.Add(new IrLabel(same));
            return;
        }

        // TaktFuzz N-010: the target is cleared first, so an address which reads it is computed before (s = a[s.Length & 3])
        if (!text.IsTracked && value is IrLoad { Place: not IrDerefPlace and var indexed } && !IsTemporary(target)
            && PlaceReadsOverlap(indexed, target)) value = new IrLoad(CapturePlace(indexed));

        // SRGT and SDEL need room for their whole result: into a shorter destination SRGT keeps the end of the text and
        // SDEL writes a wrong text without its terminator (measured on the F2 simulator; the others keep the start)
        var needsRoom = value is IrStringOp { Function: "RIGHT" or "DELETE" } && Capacity(value) > text.Capacity;
        if (!needsRoom && (value is IrConst or IrLoad || target is IrLocalPlace l && _temporaries.Contains(l)
            || !text.IsTracked && value is IrStringOp { ZeroBased: true } method && CanBuildInPlace(target, method)
            || !text.IsTracked && value is IrStringConcat { Direct: true } template
                && template.Parts.All(part => CanReadWhileWriting(target, part))))
        {
            _body.Add(new IrAssign(target, value));
            return;
        }

        // otherwise the value ends up truncated to the target, so a temporary of the target's capacity is enough
        var temp = StringTemp(needsRoom ? Capacity(value) : Math.Min(text.Capacity, Capacity(value)), text.IsTracked);
        _body.Add(new IrAssign(temp, value));
        _body.Add(new IrAssign(target, new IrLoad(temp)));
    }

    /// <summary>
    /// Two places that are certainly separate strings: from the same root their paths differ in a member (not just in an
    /// index), or one lies in a local or a by-value parameter, which is storage of its own (a ref parameter is a pointer).
    /// </summary>
    private static bool DifferentMembers(IrPlace a, IrPlace b)
    {
        if (PlacePath(a) is not { } left || PlacePath(b) is not { } right) return false;
        if (left[0] != right[0]) return IsOwnStorage(left[0]) || IsOwnStorage(right[0]);
        return left.Zip(right).Any(pair => pair.First != pair.Second);

        static bool IsOwnStorage(string root) => root.StartsWith("l:", StringComparison.Ordinal) || root.StartsWith("p:", StringComparison.Ordinal);
    }

    private bool IsTemporary(IrPlace place) => place is IrLocalPlace local && _temporaries.Contains(local);

    /// <summary>
    /// String temporary of at least <paramref name="capacity"/> characters in the frame (Y). Temporaries are reused from
    /// statement to statement and sized to their value: every frame is allocated on the system stack at each call of a
    /// method of the POU, and 20 temporaries of 256 bytes overflowed the stack of the K series (E-93 80, D-050).
    /// </summary>
    private IrLocalPlace StringTemp(int capacity, bool tracked = false, int? unusedFrom = null)
    {
        capacity = Math.Clamp(capacity, 1, StringTypeSymbol.MaxCapacity);
        var free = _stringTemps.Where(slot => !_stringTempsInUse.Contains(slot)
            && ((IrStringType)_locals[slot].Type).IsTracked == tracked
            && (unusedFrom is not int from || !_stringReleasedAt.TryGetValue(slot, out var released) || released <= from));
        var index = free.Where(slot => AllocatedCapacity(slot) >= capacity).OrderBy(AllocatedCapacity).FirstOrDefault(-1);
        if (index < 0)
        {
            var type = new IrStringType(capacity, tracked);
            index = free.OrderByDescending(AllocatedCapacity).FirstOrDefault(-1);
            if (index < 0)
            {
                index = _locals.Count;
                DeclareLocal($"__s{_stringTemps.Count}", type);
                _stringTemps.Add(index);
            }
            else
            {
                // Widen the frame slot only. Earlier IR still uses the capacity it had when it wrote the string.
                _locals[index] = _locals[index] with { Type = type };
            }
        }

        _stringTempsInUse.Add(index);
        var local = _locals[index];
        // TaktFuzz N-003: a reused slot may be larger than asked for; the place still has the requested type, so a
        // value written into it needs no string conversion (the backend has none) and keeps the requested bound
        var place = new IrLocalPlace(local.Name, new IrStringType(capacity, tracked));
        _temporaries.Add(place);
        return place;

        int AllocatedCapacity(int slot) => ((IrStringType)_locals[slot].Type).Capacity;
    }

    private readonly List<int> _stringTemps = [];
    private readonly HashSet<int> _stringTempsInUse = [];

    /// <summary>Body position at which a string temporary was released inside a statement (code before it may use it).</summary>
    private readonly Dictionary<int, int> _stringReleasedAt = [];

    /// <summary>Upper bound of the length of a string value (1..255): what a temporary must hold.</summary>
    private static int Capacity(IrExpr value)
    {
        int Of(IrExpr e) => e.Type is IrStringType s ? s.Capacity : StringTypeSymbol.MaxCapacity;
        var n = value switch
        {
            IrConst literal when ByteString.LengthOf(literal.Value) is int length => Math.Max(1, length),
            IrLoad l => Of(l),
            IrStringConcat c => c.Parts.Sum(Capacity),
            IrStringOp { ZeroBased: true } method => Of(method),   // bounded when the method was lowered
            IrStringOp { Function: "LEFT" or "RIGHT" or "MID", Arguments: [var source, IrConst { Value: long count }, ..] }
                when count is > 0 and <= StringTypeSymbol.MaxCapacity => Math.Min(Capacity(source), (int)count),
            IrStringOp { Function: "LEFT" or "RIGHT" or "MID" or "DELETE" } op => Capacity(op.Arguments[0]),
            IrStringOp { Function: "INSERT" or "REPLACE" } op => Capacity(op.Arguments[0]) + Capacity(op.Arguments[1]),
            IrConvert { Type: IrStringType converted } => converted.Capacity,   // *_TO_STRING writes into 80 (X14) or less
            _ => Of(value),                                                          // function result: declared capacity
        };
        return Math.Clamp(n, 1, StringTypeSymbol.MaxCapacity);
    }

    /// <summary>A string operand the backend can address (LEA): a constant or a variable, otherwise built in a temporary.</summary>
    private IrExpr StringOperand(BoundExpression e, bool captureAddress = false)
    {
        var value = Expr(e);
        if (captureAddress && value is IrLoad load) return new IrLoad(CapturePlace(load.Place));
        if (value is IrConst or IrLoad) return value;
        var temp = StringTemp(Capacity(value), value.Type is IrStringType { IsTracked: true });
        _body.Add(new IrAssign(temp, value));
        return new IrLoad(temp);
    }

    /// <summary>Parts of a concatenation <c>a + b + …</c>, flattened, each addressable.</summary>
    private void ConcatParts(BoundExpression e, List<IrExpr> parts, bool tracked)
    {
        if (e is BoundBinary { Operator: BinaryOperator.Add, Type: StringTypeSymbol, ConstantValue: null } b)
        {
            ConcatParts(b.Left, parts, tracked);
            ConcatParts(b.Right, parts, tracked);
            return;
        }

        AddStringOperand(e, parts, tracked);
    }

    /// <summary>
    /// Adds an operand evaluated left to right: when it runs statements (k++, a call), the operands before it are
    /// captured first, so they keep the values they had (TaktFuzz N-007: for k = 1, a[k &amp; 1] + a[(k++) &amp; 1] gave "aalo" instead of "lolo").
    /// </summary>
    private void AddStringOperand(BoundExpression expression, List<IrExpr> operands, bool tracked)
    {
        var before = _body.Count;
        var value = Builtins.BuiltinMembers.IsString(expression.Type) ? StringOperand(expression, tracked) : Expr(expression);
        if (_body.Count != before)
        {
            for (var i = 0; i < operands.Count; i++)
            {
                var count = _body.Count;
                operands[i] = CaptureValue(operands[i], before);
                before += _body.Count - count;
            }
        }
        operands.Add(value);
    }

    private IrExpr LowerStringCall(BoundStringCall call, SourceSpan at)
    {
        var tracked = call.Type is StringTypeSymbol { IsTracked: true };
        if (tracked)
        {
            var operands = new List<IrExpr>();
            foreach (var argument in call.Arguments) AddStringOperand(argument, operands, tracked: true);
            if (call.Function == "CONCAT") return new IrStringConcat([.. operands], IsTracked: true);

            return BuiltInTemporary(MayExceedLargest(call.Function, operands)
                ? ComposeIecInsertion(call.Function, operands, tracked: true)
                : new IrStringOp(call.Function, SafeLength(call.Function, [.. operands]), _l.MapType(call.Type, at)));
        }

        if (call.Function == "CONCAT")
        {
            var parts = new List<IrExpr>();
            foreach (var a in call.Arguments) parts.Add(StringOperand(a));
            return new IrStringConcat([.. parts]);
        }

        var args = call.Arguments.Select(a => a.Type is StringTypeSymbol ? StringOperand(a) : Expr(a)).ToImmutableArray();
        return MayExceedLargest(call.Function, args)
            ? ComposeIecInsertion(call.Function, args, tracked: false)
            : new IrStringOp(call.Function, SafeLength(call.Function, args), _l.MapType(call.Type, at));
    }

    /// <summary>
    /// The arguments of SDEL and SREP: a length with all 32 bits set (-1, <c>uint.MaxValue</c>) stops the simulator, while
    /// every other value which is negative as <c>int</c> removes the rest of the text (measured on F2). All of those are
    /// passed as -32768. A <c>byte</c> or <c>ushort</c> length cannot be one of them.
    /// </summary>
    private ImmutableArray<IrExpr> SafeLength(string function, ImmutableArray<IrExpr> arguments)
    {
        if (function is not ("DELETE" or "REPLACE")) return arguments;
        var index = function == "DELETE" ? 1 : 2;
        var length = arguments[index];
        // a stored byte or ushort is never negative; an intermediate may be (R3-01)
        if (length.Type is IrScalarType { Kind: IrScalar.Word }
            || length.Type is IrScalarType { Kind: IrScalar.Byte or IrScalar.UShort } && length is IrLoad) return arguments;
        if (length is IrConst { Value: long constant })
            return constant is >= 0 and <= int.MaxValue ? arguments : arguments.SetItem(index, Int(RestOfText));

        var safe = Assigned(IrTypes.Int, AsInt(length));
        When(new IrBinary(IrBinaryOp.Lt, new IrLoad(safe), Int(0), IrTypes.Bool),
            () => _body.Add(new IrAssign(safe, Int(RestOfText))));
        return arguments.SetItem(index, new IrLoad(safe));
    }

    private const long RestOfText = -32768;

    private static bool MayExceedLargest(string function, IReadOnlyList<IrExpr> operands) =>
        function is "INSERT" or "REPLACE"
        && Capacity(operands[0]) + Capacity(operands[1]) > StringTypeSymbol.MaxCapacity;

    private static IrExpr AsInt(IrExpr value) => value.Type == IrTypes.Int ? value : new IrConvert(value, IrTypes.Int);

    private IrExpr Hoist(IrExpr value)
    {
        if (value is not (IrCall or IrIecFnCall or IrInterfaceCall)) return value;
        var place = Temp(value.Type);
        if (value.Type is IrStringType { IsTracked: true }) AssignString(place, value);
        else _body.Add(new IrAssign(place, value));
        return new IrLoad(place);
    }

    /// <summary>
    /// Can reading <paramref name="value"/> see the storage of <paramref name="place"/>, or is that not known? Anything which is
    /// not a constant, a plain load or an operator on them counts as yes (D-065).
    /// </summary>
    private static bool MayReadPlace(IrExpr value, IrPlace place) => value switch
    {
        IrConst => false,
        IrLoad l => PlacesMayOverlap(l.Place, place),
        IrAddressOf a => PlaceReadsOverlap(a.Place, place),
        IrBinary b => MayReadPlace(b.Left, place) || MayReadPlace(b.Right, place),
        IrUnary u => MayReadPlace(u.Operand, place),
        IrConvert c => MayReadPlace(c.Operand, place),
        IrIndexCheck ic => MayReadPlace(ic.Operand, place),
        _ => true,
    };

    /// <summary>Do the indexes of <paramref name="p"/> read <paramref name="place"/>?</summary>
    private static bool PlaceReadsOverlap(IrPlace p, IrPlace place) => p switch
    {
        IrElementPlace e => MayReadPlace(e.Index, place) || PlaceReadsOverlap(e.Array, place),
        IrFieldPlace f => PlaceReadsOverlap(f.Base, place),
        IrDerefPlace => true,
        _ => false,
    };

    private static bool PlacesMayOverlap(IrPlace a, IrPlace b)
    {
        if (PlaceReadsOverlap(a, b)) return true;
        var left = PlacePath(a);
        var right = PlacePath(b);
        if (left is null || right is null) return true;
        for (var i = 0; i < Math.Min(left.Count, right.Count); i++)
        {
            if (left[i] != right[i]) return false;
        }

        return true;   // one is the other or lies inside it
    }

    /// <summary>Names from the root to the place; an element of an array is <c>[]</c>; null when it cannot be told.</summary>
    private static List<string>? PlacePath(IrPlace p)
    {
        switch (p)
        {
            case IrGlobalPlace g: return [$"g:{g.Name}"];
            case IrExternPlace x: return [$"x:{x.PlcSymbol}"];
            case IrLocalPlace l: return [$"l:{l.Name}"];
            case IrParamPlace pp: return [$"p:{pp.Function}.{pp.Name}"];
            case IrRootPlace: return ["root"];
            case IrThisPlace: return ["this"];
            case IrFieldPlace f when PlacePath(f.Base) is { } path:
                path.Add(f.Field);
                return path;
            case IrElementPlace e when PlacePath(e.Array) is { } path:
                path.Add("[]");
                return path;
            default: return null;
        }
    }

    private IrExpr CaptureValue(IrExpr value, int? before = null)
    {
        if (value is IrConst || value is IrLoad { Place: IrLocalPlace l } && _temporaries.Contains(l)
            || value is IrAddressOf a && !HasRuntimeAddress(a.Place)) return value;

        // Keep the full 32-bit intermediate when sequencing an expression of a narrow integer type (D-030).
        var storage = value.Type switch
        {
            IrScalarType { Kind: IrScalar.Short or IrScalar.SByte } => IrTypes.Int,
            IrScalarType { Kind: IrScalar.Byte or IrScalar.UShort or IrScalar.Word } => IrTypes.UInt,
            _ => value.Type,
        };
        // R3-06: a string captured before code already lowered must not take a temporary that code used and released
        var slot = storage is IrStringType text && before is int from ? StringTemp(text.Capacity, text.IsTracked, from) : Temp(storage);
        var assign = new IrAssign(slot, value);
        if (before is int position)
        {
            _body.Insert(position, assign);
            foreach (var (index, released) in _stringReleasedAt.ToList())
                if (released > position) _stringReleasedAt[index] = released + 1;
        }
        else _body.Add(assign);
        var load = new IrLoad(slot);
        return storage == value.Type ? load : new IrConvert(load, value.Type);
    }

    private IrExpr ExprCore(BoundExpression e)
    {
        var at = e.Syntax.Span;
        if (e.ConstantValue is { } c && e is not BoundVariableAccess)
        {
            var type = _l.MapType(e.Type, at);
            return new IrConst(type, type is IrScalarType { IsReal: true } && c is long l ? (double)l : c);
        }

        switch (e)
        {
            case BoundUpdateInput input:
                return _updateInputs[input];

            case BoundUpdate update:
                return LowerUpdate(update, discard: false);

            case BoundVariableAccess { Variable: ParameterSymbol parameter }
                when ReferenceEquals(parameter, _inlineParameter):
                return _inlineValue!;

            case BoundVariableAccess { Variable: ParameterSymbol parameter }
                when _inlineVoidConstants.TryGetValue(parameter, out var constantArgument):
                return constantArgument;

            case BoundVariableAccess { Receiver: null, Variable: FieldSymbol constant } when _exportRead && _l.ExportedConstant(constant) is { } known:
                return known;

            case BoundVariableAccess or BoundElementAccess:
            {
                var place = Place(e);
                return _l.IsInputAccessor(place.Type)
                    ? ReadInput(place, _l.MapType(e.Type, at), (e as BoundVariableAccess)?.Variable as PortSymbol)
                    : new IrLoad(place);
            }

            case BoundArrayPropertyAccess property:
            {
                var array = (ArrayTypeSymbol)property.Receiver.Type;
                if (property.Property == ArrayProperty.Length && array.Length is null)
                    return ArrayLength(Place(property.Receiver));
                if (property.Property == ArrayProperty.UpperBound && array.Length is null)
                    return new IrBinary(IrBinaryOp.Sub, ArrayLength(Place(property.Receiver)), new IrConst(IrTypes.Int, 1L), IrTypes.Int);
                throw new InvalidOperationException($"Non-constant array property {property.Property} was not expected.");
            }

            case BoundArrayIndex ai:
                return ArrayIndex(ai);

            case BoundBitSelection bits:
                return LowerBitSelection(bits);

            case BoundConditional ce:
                return Conditional(ce, at);

            case BoundSwitchExpression selection:
                return LowerSwitchExpression(selection);

            case BoundEmit emit:
                return LowerEmit(emit) ?? throw new InvalidOperationException("A void event has no value.");

            case BoundComparisonSequence comparisons:
                return LowerComparisons(comparisons);

            case BoundClamp clamp:
                return LowerClamp(clamp, at);

            case BoundMathFunction math:
                return LowerMathFunction(math, at);

            case BoundPower power:
                return LowerPower(power, at);

            case BoundSaturatingArithmetic arithmetic:
                return LowerSaturatingArithmetic(arithmetic, at);

            case BoundArrayMembership membership:
                return LowerArrayMembership(membership);

            case BoundSample sample:
                return LowerSample(sample);

            case BoundFirstCycle:
                return _l.ReadFirstCycle();

            case BoundCycleValue cycle:
                return LowerCycleValue(cycle);
            case BoundNativeTask task:
                return new IrLoad(new IrExternPlace(task.Entry.ActivationBit, IrTypes.Bool));

            case BoundElapsed elapsed:
                return LowerElapsed(elapsed);

            case BoundTiming timing:
                return LowerTiming(timing);

            case BoundPulse or BoundDelay or BoundBlink or BoundHold or BoundRepeat or BoundThen or BoundReactive:
                return LowerReactiveRoot(e);

            case BoundCalendarShift shift:
                return LowerCalendarShift(shift);

            case BoundCalendarDifference difference:
            {
                var milliseconds = CalendarArithmetic(difference.Left, difference.Right, IrBinaryOp.Sub);
                return LowerIntegerClamp(milliseconds, int.MinValue, int.MaxValue, IrTypes.Time);
            }

            case BoundCalendarPart part:
                return LowerCalendarPart(part);

            case BoundDayOfWeek day:
                return LowerDayOfWeek(day.Receiver);

            case BoundRealPredicate test:
            {
                var receiver = CaptureValue(Expr(test.Receiver));
                return IrLocalOptimizer.RealTest(test.Predicate switch
                {
                    RealPredicate.IsNaN => IrUnaryOp.IsNaN,
                    RealPredicate.IsFinite => IrUnaryOp.IsFinite,
                    RealPredicate.IsInfinity => IrUnaryOp.IsInfinity,
                    _ => throw new InvalidOperationException(),
                }, receiver);
            }

            case BoundUnary u:
            {
                var operand = Expr(u.Operand);
                return u.Operator switch
                {
                    UnaryOperator.Not => LogicalNot(operand),
                    UnaryOperator.Minus => new IrUnary(IrUnaryOp.Negate, operand, _l.MapType(u.Type, at)),
                    UnaryOperator.BitwiseNot => new IrUnary(IrUnaryOp.BitNot, InTypeWidth(operand), _l.MapType(u.Type, at)),
                    _ => operand,
                };
            }

            case BoundBinary { Left.Type: StringTypeSymbol } sb:
            {
                if (sb.Operator == BinaryOperator.Add)
                {
                    var parts = new List<IrExpr>();
                    var tracked = sb.Type is StringTypeSymbol { IsTracked: true };
                    ConcatParts(sb, parts, tracked);
                    return new IrStringConcat([.. parts], tracked);
                }

                var operands = new List<IrExpr>();
                AddStringOperand(sb.Left, operands, tracked: false);
                AddStringOperand(sb.Right, operands, tracked: false);
                return new IrBinary(ComparisonOperator(sb.Operator), operands[0], operands[1], IrTypes.Bool);
            }

            case BoundStringCall sc:
                return LowerStringCall(sc, at);

            case BoundStringMethod method:
                return LowerStringMethod(method, at);

            case BoundJsonRead json:
                return LowerJsonRead(json, at);

            case BoundInterpolation template:
                return LowerInterpolation(template);

            case BoundConversion { Type: StringTypeSymbol target, Operand.Type: StringTypeSymbol } copy:
            {
                var slot = StringTemp(target.Capacity, target.IsTracked);
                AssignString(slot, Expr(copy.Operand, root: true));
                return new IrLoad(slot);
            }

            case BoundConversion { IsExplicit: true, Operand.Type: StringTypeSymbol } fromString:
                return new IrConvert(StringOperand(fromString.Operand), _l.MapType(fromString.Type, at), Explicit: true);

            case BoundBinary b:
            {
                // In a closed program a direct memory read or a constant getter has no observable
                // evaluation effect. The proof is deliberately limited to scalar input bindings.
                if (b.Operator is BinaryOperator.BitwiseAnd or BinaryOperator.BitwiseOr
                    && b.Type == BuiltinTypeSymbol.Bool
                    && b.Right is BoundVariableAccess { Receiver: null, Variable: PortSymbol port }
                    && _l.PureConstantInput(port))
                {
                    _l.Report.Add("O09", "lazy-conditions");
                    return ShortCircuit(b with
                    {
                        Operator = b.Operator == BinaryOperator.BitwiseAnd ? BinaryOperator.LogicalAnd : BinaryOperator.LogicalOr,
                    });
                }

                if (b.Operator is BinaryOperator.LogicalAnd or BinaryOperator.LogicalOr && NeedsShortCircuit(b.Right))
                {
                    return ShortCircuit(b);
                }

                var op = b.Operator switch
                {
                    BinaryOperator.Add => IrBinaryOp.Add,
                    BinaryOperator.Subtract => IrBinaryOp.Sub,
                    BinaryOperator.Multiply => IrBinaryOp.Mul,
                    BinaryOperator.Divide => IrBinaryOp.Div,
                    BinaryOperator.Remainder => IrBinaryOp.Rem,
                    BinaryOperator.Equal or BinaryOperator.NotEqual or BinaryOperator.Less or BinaryOperator.LessOrEqual
                        or BinaryOperator.Greater or BinaryOperator.GreaterOrEqual => ComparisonOperator(b.Operator),
                    BinaryOperator.LogicalAnd or BinaryOperator.BitwiseAnd => IrBinaryOp.And,
                    BinaryOperator.LogicalOr or BinaryOperator.BitwiseOr => IrBinaryOp.Or,
                    BinaryOperator.BitwiseXor => IrBinaryOp.Xor,
                    BinaryOperator.ShiftLeft => IrBinaryOp.Shl,
                    BinaryOperator.ShiftRight => IrBinaryOp.Shr,
                    _ => throw new InvalidOperationException(b.Operator.ToString()),
                };
                var left = Expr(b.Left);
                // D-098: the left operand is narrowed before it may be captured; a temporary of the captured
                // 32-bit intermediate would hide it from InTypeWidth ((b - 2) | a[k--], TaktFuzz N-006)
                if (op is IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.Shl or IrBinaryOp.Shr) left = InTypeWidth(left);
                var beforeRight = _body.Count;
                var right = Expr(b.Right);
                if (_body.Count != beforeRight) left = CaptureValue(left, beforeRight);
                if (op is IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor) right = InTypeWidth(right);
                var type = _l.MapType(b.Type, at);
                return SimplifyIdentity(op, left, right, type)
                    ?? (IsComparison(op) ? Comparison(op, left, right) : new IrBinary(op, left, right, type));
            }

            case BoundConversion conv:
            {
                var operand = Expr(conv.Operand);
                var target = _l.MapType(conv.Type, at);
                if (conv.IsExplicit && operand.Type is IrScalarType { Kind: IrScalar.DateAndTime }
                    && target is IrScalarType { Kind: IrScalar.TimeOfDay })
                {
                    // Mosaic's DT_TO_TOD returns the signed remainder for dates before the epoch.
                    // Normalize it to the same non-negative time of day as constant folding.
                    const int day = 86_400_000;
                    var raw = new IrConvert(new IrConvert(operand, target, Explicit: true), IrTypes.Int);
                    var length = new IrConst(IrTypes.Int, (long)day);
                    var normalized = new IrBinary(IrBinaryOp.Rem,
                        new IrBinary(IrBinaryOp.Add, raw, length, IrTypes.Int), length, IrTypes.Int);
                    return new IrConvert(normalized, target);
                }
                // An explicit narrow cast materializes the target width even for a same-type expression.
                if (conv.IsExplicit && target is IrScalarType { IsNarrowInteger: true }) return new IrConvert(operand, target, Explicit: true);
                if (target is IrStringType { IsTracked: true } text && operand.Type is not IrStringType)
                {
                    var slot = StringTemp(text.Capacity, tracked: true);
                    AssignString(slot, new IrConvert(operand, new IrStringType(StringTypeSymbol.DefaultCapacity), Explicit: true));
                    return new IrLoad(slot);
                }
                return operand.Type == target ? operand : new IrConvert(operand, target, conv.IsExplicit);
            }

            case BoundCall call:
                return LowerCall(call);

            case BoundArrayAggregate aggregate:
                return LowerArrayAggregate(aggregate);

            case BoundIecFbCall fb:
            {
                var instance = Place(fb.Instance);
                var address = HasRuntimeAddress(instance) && fb.Inputs.Length > 0
                    ? CaptureValue(PointerTo(instance))
                    : null;
                // D-050: a string input is copied into the instance before the call (a block copy, not a WR)
                foreach (var i in fb.Inputs.Where(i => i.Input.Type is StringTypeSymbol && i.Input.Parameter.Direction != IecParameterDirection.InOut))
                {
                    var slot = new IrFieldPlace(address is null ? instance : new IrDerefPlace(address, instance.Type),
                        i.Input.Parameter.Name, _l.MapType(i.Input.Type, at));
                    AssignString(slot, Expr(i.Value));
                }

                // D-065: the inputs are written one after another. A value stays an expression, read when its input is
                // written, unless that would show a different value: a later input adds statements (a call), or it
                // reads this instance (not the first input), whose inputs the earlier writes have already changed.
                var pending = new List<(string Name, IrExpr Value, int After)>();
                foreach (var i in fb.Inputs.Where(i => i.Input.Type is not StringTypeSymbol || i.Input.Parameter.Direction == IecParameterDirection.InOut))
                {
                    // D-071: a VAR_IN_OUT is written as the address of the variable (the block works on it in place)
                    var value = i.Input.Parameter.Direction == IecParameterDirection.InOut
                        ? PointerTo(CapturePlace(Place(i.Value)))
                        : Expr(i.Value);
                    pending.Add((i.Input.Parameter.Name, value, _body.Count));
                }

                var end = _body.Count;
                var captured = new (string, IrExpr)[pending.Count];
                for (var k = pending.Count - 1; k >= 0; k--)
                {
                    var (name, value, after) = pending[k];
                    // D-067: the first input is written before anything else, so the writes cannot have changed what it reads
                    captured[k] = (name, end > after || k > 0 && MayReadPlace(value, instance)
                        ? CaptureValue(value, after) : value);
                }

                var inputs = captured.ToImmutableArray();
                return new IrIecFbCall(instance, ((IecFbTypeSymbol)fb.Instance.Type).Pou.Name, inputs, address);
            }

            case BoundIecFunctionCall fn:
            {
                var values = LowerArguments(fn.Arguments);
                var args = values.Select((a, i) => (fn.Function.Inputs[i].Parameter.Name, a)).ToImmutableArray();
                return new IrIecFnCall(fn.Function.Pou.Name, args, _l.MapType(fn.Type, at))
                {
                    // D-050: declared input types, so that the backend copies a string into an input of its capacity
                    InputTypes = [.. fn.Function.Inputs.Select((p, i) => fn.Arguments[i].Mode == RefKind.Ref
                        ? (IrType)IrTypes.Pointer
                        : p.Type is { } t ? _l.MapType(t, at) : IrTypes.Int)],
                };
            }

            default:
                _l.Error(at, $"expression '{e.GetType().Name}'");
                return new IrConst(IrTypes.Int, 0L);
        }
    }

    /// <summary>
    /// D-098: <c>&amp; | ^ ~ &lt;&lt; &gt;&gt;</c> see a narrow integer operand in the width of its own type. An arithmetic
    /// intermediate is 32-bit (D-030) and may lie outside its type, (b0 - b1) for byte is -1, so it is narrowed first,
    /// also under an implicit widening to the common type.
    /// </summary>
    private static IrExpr InTypeWidth(IrExpr e) => e switch
    {
        IrConvert { Explicit: false, Operand.Type: IrScalarType { IsNarrowInteger: true } } c
            => c with { Operand = InTypeWidth(c.Operand) },
        { Type: IrScalarType { IsNarrowInteger: true } t } when MayLeaveRange(e) => new IrConvert(e, t, Explicit: true),
        _ => e,
    };

    /// <summary>False when the value of a narrow integer expression always lies in its type.</summary>
    private static bool MayLeaveRange(IrExpr e) => e switch
    {
        IrLoad or IrConst or IrCall or IrConvert { Explicit: true } => false,
        IrConvert c => c.Operand.Type is not IrScalarType { IsNarrowInteger: true } || MayLeaveRange(c.Operand),
        IrUnary { Op: IrUnaryOp.BitNot } => false,
        IrBinary { Op: IrBinaryOp.And or IrBinaryOp.Or or IrBinaryOp.Xor or IrBinaryOp.Shl or IrBinaryOp.Shr } => false,
        _ => true,
    };

    /// <summary>
    /// O04: removes an operator whose constant operand does not change the other one. The other operand stays, so it is
    /// evaluated as before; rules which would drop it (<c>x * 0</c>, <c>x &amp;&amp; false</c>) are left out. Only
    /// <c>int</c>, <c>uint</c> and <c>bool</c>: narrow integers have their own width rules and no real rule is safe for
    /// every value (-0.0, NaN, rounding).
    /// </summary>
    private static IrExpr? SimplifyIdentity(IrBinaryOp op, IrExpr left, IrExpr right, IrType type)
    {
        if (left.Type == IrTypes.Bool && right.Type == IrTypes.Bool && type == IrTypes.Bool)
        {
            return (op, left, right) switch
            {
                (IrBinaryOp.And or IrBinaryOp.Eq, IrConst { Value: true }, _) or
                (IrBinaryOp.Or or IrBinaryOp.Ne, IrConst { Value: false }, _) => right,
                (IrBinaryOp.And or IrBinaryOp.Eq, _, IrConst { Value: true }) or
                (IrBinaryOp.Or or IrBinaryOp.Ne, _, IrConst { Value: false }) => left,
                (IrBinaryOp.Eq, IrConst { Value: false }, _) => LogicalNot(right),
                (IrBinaryOp.Eq, _, IrConst { Value: false }) => LogicalNot(left),
                _ => null,
            };
        }

        if (type is not IrScalarType { Kind: IrScalar.Int or IrScalar.UInt } || left.Type != type)
        {
            return null;
        }

        // The count of a shift has a type of its own.
        if (op is IrBinaryOp.Shl or IrBinaryOp.Shr)
        {
            return right is IrConst { Value: 0L } ? left : null;
        }

        if (right.Type != type)
        {
            return null;
        }

        return (op, left, right) switch
        {
            (IrBinaryOp.Add or IrBinaryOp.Or or IrBinaryOp.Xor, IrConst { Value: 0L }, _) or
            (IrBinaryOp.Mul, IrConst { Value: 1L }, _) => right,
            (IrBinaryOp.Add or IrBinaryOp.Sub or IrBinaryOp.Or or IrBinaryOp.Xor, _, IrConst { Value: 0L }) or
            (IrBinaryOp.Mul or IrBinaryOp.Div, _, IrConst { Value: 1L }) => left,
            _ => null,
        };
    }

    /// <summary><c>!x</c>; a double negation gives its operand back.</summary>
    private static IrExpr LogicalNot(IrExpr operand) =>
        operand is IrUnary { Op: IrUnaryOp.Not, Operand: var inner } && inner.Type == IrTypes.Bool
            ? inner
            : new IrUnary(IrUnaryOp.Not, operand, IrTypes.Bool);

    /// <summary>D-072: sin..sqrt are one instruction; deg and rad multiply by the factor of the type of the operand.</summary>
    private IrExpr LowerMathFunction(BoundMathFunction math, SourceSpan at)
    {
        var operand = Expr(math.Operand);
        var type = _l.MapType(math.Type, at);
        IrUnaryOp op;
        switch (math.Function)
        {
            case MathFunction.Deg:
                return new IrBinary(IrBinaryOp.Mul, operand, new IrConst(type, 180.0 / Math.PI), type);
            case MathFunction.Rad:
                return new IrBinary(IrBinaryOp.Mul, operand, new IrConst(type, Math.PI / 180.0), type);
            case MathFunction.Sin: op = IrUnaryOp.Sin; break;
            case MathFunction.Cos: op = IrUnaryOp.Cos; break;
            case MathFunction.Tan: op = IrUnaryOp.Tan; break;
            case MathFunction.Asin: op = IrUnaryOp.Asin; break;
            case MathFunction.Acos: op = IrUnaryOp.Acos; break;
            case MathFunction.Atan: op = IrUnaryOp.Atan; break;
            case MathFunction.Exp: op = IrUnaryOp.Exp; break;
            case MathFunction.Ln: op = IrUnaryOp.Ln; break;
            case MathFunction.Log: op = IrUnaryOp.Log; break;
            case MathFunction.Abs: op = IrUnaryOp.Abs; break;
            default: op = IrUnaryOp.Sqrt; break;
        }

        return new IrUnary(op, operand, type);
    }

    /// <summary>D-072: both operands are evaluated once, base first; a statement of the exponent must not change the base.</summary>
    private IrExpr LowerPower(BoundPower power, SourceSpan at)
    {
        var left = Expr(power.Base);
        var beforeRight = _body.Count;
        var right = Expr(power.Exponent);
        if (_body.Count != beforeRight) left = CaptureValue(left, beforeRight);
        return new IrBinary(IrBinaryOp.Pow, left, right, _l.MapType(power.Type, at));
    }

    private IrExpr LowerSaturatingArithmetic(BoundSaturatingArithmetic arithmetic, SourceSpan at)
    {
        var left = Expr(arithmetic.Left);
        var beforeRight = _body.Count;
        var right = Expr(arithmetic.Right);
        if (_body.Count != beforeRight) left = CaptureValue(left, beforeRight);

        // The sum or difference of two 32-bit integers fits exactly in an LREAL significand.
        var op = arithmetic.Operator == BinaryOperator.Add ? IrBinaryOp.Add : IrBinaryOp.Sub;
        var wide = new IrBinary(op, new IrConvert(left, IrTypes.Double), new IrConvert(right, IrTypes.Double), IrTypes.Double);
        var (min, max) = ((BuiltinTypeSymbol)arithmetic.Type).IntegerRange;
        return LowerIntegerClamp(wide, min, max, _l.MapType(arithmetic.Type, at));
    }

    /// <summary>
    /// L55: the three operands are evaluated once, from left to right. Integers with constant bounds keep the short
    /// form. A NaN operand is tested on its bits and becomes the result, so no comparison with NaN is executed.
    /// </summary>
    private IrExpr LowerClamp(BoundClamp clamp, SourceSpan at)
    {
        var type = _l.MapType(clamp.Type, at);
        if (clamp.Lower.ConstantValue is long min && clamp.Upper.ConstantValue is long max)
            return LowerIntegerClamp(Expr(clamp.Value), min, max, type);

        var values = new IrExpr[3];
        BoundExpression[] operands = [clamp.Value, clamp.Lower, clamp.Upper];
        for (var i = 0; i < operands.Length; i++)
        {
            var before = _body.Count;
            var expression = Expr(operands[i]);
            if (i > 0 && _body.Count != before)
            {
                // the statements of this operand must not change an earlier one that is still unread
                for (var k = i - 1; k >= 0; k--) values[k] = CaptureValue(values[k], before);
            }

            values[i] = expression;
        }

        for (var i = 0; i < values.Length; i++) values[i] = CaptureValue(values[i]);

        var result = Temp(type);
        var end = NewLabel();
        if (clamp.Type is BuiltinTypeSymbol { Kind: BuiltinKind.Float or BuiltinKind.Double })
        {
            for (var i = 0; i < values.Length; i++)
            {
                var isNaN = IrLocalOptimizer.RealTest(IrUnaryOp.IsNaN, values[i]);
                if (isNaN is IrConst { Value: false }) continue;
                var number = NewLabel();
                if (isNaN is IrConst)
                {
                    _body.Add(new IrAssign(result, values[i])); // a constant NaN
                    _body.Add(new IrJump(end));
                    continue;
                }

                _body.Add(new IrJumpIfFalse(isNaN, number));
                _body.Add(new IrAssign(result, values[i]));
                _body.Add(new IrJump(end));
                _body.Add(new IrLabel(number));
            }
        }

        var raised = NewLabel();
        _body.Add(new IrAssign(result, values[0]));
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Lt, values[0], values[1], IrTypes.Bool), raised));
        _body.Add(new IrAssign(result, values[1]));
        _body.Add(new IrLabel(raised));
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Gt, new IrLoad(result), values[2], IrTypes.Bool), end));
        _body.Add(new IrAssign(result, values[2]));
        _body.Add(new IrLabel(end));
        return new IrLoad(result);
    }

    private IrExpr LowerIntegerClamp(IrExpr value, long min, long max, IrType resultType)
    {
        value = CaptureValue(value);
        var result = Temp(resultType);
        var upper = NewLabel();
        var inRange = NewLabel();
        var end = NewLabel();

        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Lt, value, Limit(min), IrTypes.Bool), upper));
        _body.Add(new IrAssign(result, new IrConst(resultType, min)));
        _body.Add(new IrJump(end));
        _body.Add(new IrLabel(upper));
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Gt, value, Limit(max), IrTypes.Bool), inRange));
        _body.Add(new IrAssign(result, new IrConst(resultType, max)));
        _body.Add(new IrJump(end));
        _body.Add(new IrLabel(inRange));
        _body.Add(new IrAssign(result, value.Type == resultType ? value : new IrConvert(value, resultType, Explicit: true)));
        _body.Add(new IrLabel(end));
        return new IrLoad(result);

        IrConst Limit(long bound) => new(value.Type, value.Type == IrTypes.Double ? (object)(double)bound : bound);
    }

    private IrExpr LowerCalendarShift(BoundCalendarShift shift)
    {
        var op = shift.Operator == BinaryOperator.Subtract ? IrBinaryOp.Sub : IrBinaryOp.Add;
        var shifted = CalendarArithmetic(shift.Left, shift.Right, op);
        var seconds = new IrBinary(IrBinaryOp.Div, shifted, new IrConst(IrTypes.Double, 1_000.0), IrTypes.Double);
        return new IrConvert(seconds, _l.MapType(shift.Type, shift.Syntax.Span));
    }

    private IrExpr CalendarArithmetic(BoundExpression first, BoundExpression second, IrBinaryOp op)
    {
        var left = Milliseconds(first);
        var beforeRight = _body.Count;
        var right = Milliseconds(second);
        if (_body.Count != beforeRight) left = CaptureValue(left, beforeRight);
        return new IrBinary(op, left, right, IrTypes.Double);

        IrExpr Milliseconds(BoundExpression operand)
        {
            if (TypeRules.CalendarShiftMilliseconds(operand.ConstantValue) is double constant)
                return new IrConst(IrTypes.Double, constant);
            var value = new IrConvert(Expr(operand), IrTypes.Double);
            if (operand.Type is not BuiltinTypeSymbol { IsCalendar: true }) return value;
            // LREAL calendar values are stored in seconds. Do the arithmetic in whole milliseconds.
            var milliseconds = new IrBinary(IrBinaryOp.Mul, value, new IrConst(IrTypes.Double, 1_000.0), IrTypes.Double);
            return new IrUnary(IrUnaryOp.RoundDouble, milliseconds, IrTypes.Double);
        }
    }

    /// <summary>T05: the integer steps of <see cref="TypeRules.CalendarPartOfDay"/>, intermediate values in temporaries.</summary>
    private IrExpr LowerCalendarPart(BoundCalendarPart node)
    {
        var shifted = Keep(Integer(IrBinaryOp.Add, DayNumber(node.Receiver), Number(TypeRules.CivilEpochShift)));
        var era = Keep(Integer(IrBinaryOp.Div, shifted, Number(TypeRules.DaysPerEra)));
        var dayOfEra = Keep(Integer(IrBinaryOp.Sub, shifted, Integer(IrBinaryOp.Mul, era, Number(TypeRules.DaysPerEra))));
        var yearOfEra = Keep(Integer(IrBinaryOp.Div,
            Integer(IrBinaryOp.Sub,
                Integer(IrBinaryOp.Add,
                    Integer(IrBinaryOp.Sub, dayOfEra, Integer(IrBinaryOp.Div, dayOfEra, Number(1460))),
                    Integer(IrBinaryOp.Div, dayOfEra, Number(36524))),
                Integer(IrBinaryOp.Div, dayOfEra, Number(146096))),
            Number(365)));
        var dayOfYear = Keep(Integer(IrBinaryOp.Sub, dayOfEra,
            Integer(IrBinaryOp.Sub,
                Integer(IrBinaryOp.Add, Integer(IrBinaryOp.Mul, yearOfEra, Number(365)),
                    Integer(IrBinaryOp.Div, yearOfEra, Number(4))),
                Integer(IrBinaryOp.Div, yearOfEra, Number(100)))));
        var marchMonth = Keep(Integer(IrBinaryOp.Div,
            Integer(IrBinaryOp.Add, Integer(IrBinaryOp.Mul, dayOfYear, Number(5)), Number(2)), Number(153)));

        return node.Part switch
        {
            CalendarPart.Year => Integer(IrBinaryOp.Add,
                Integer(IrBinaryOp.Add, yearOfEra, Integer(IrBinaryOp.Mul, era, Number(400))),
                Integer(IrBinaryOp.Div, marchMonth, Number(10))),
            CalendarPart.Month => Integer(IrBinaryOp.Add,
                Integer(IrBinaryOp.Rem, Integer(IrBinaryOp.Add, marchMonth, Number(2)), Number(12)), Number(1)),
            _ => Integer(IrBinaryOp.Add,
                Integer(IrBinaryOp.Sub, dayOfYear, Integer(IrBinaryOp.Div,
                    Integer(IrBinaryOp.Add, Integer(IrBinaryOp.Mul, marchMonth, Number(153)), Number(2)), Number(5))),
                Number(1)),
        };

        static IrConst Number(long value) => new(IrTypes.Int, value);
        static IrBinary Integer(IrBinaryOp op, IrExpr left, IrExpr right) => new(op, left, right, IrTypes.Int);

        IrExpr Keep(IrExpr value) => CaptureValue(value);
    }

    /// <summary>Whole days from 1970-01-01 to the day containing a date or dt value.</summary>
    private IrExpr DayNumber(BoundExpression receiver)
    {
        var seconds = new IrConvert(Expr(receiver), IrTypes.Double);
        var days = new IrBinary(IrBinaryOp.Div, seconds, new IrConst(IrTypes.Double, TypeRules.SecondsPerDay), IrTypes.Double);
        var wholeDays = new IrUnary(IrUnaryOp.FloorDouble, days, IrTypes.Double);
        return new IrConvert(wholeDays, IrTypes.Int, Explicit: true);
    }

    private IrExpr LowerDayOfWeek(BoundExpression receiver)
    {
        var day = DayNumber(receiver);
        var mondayBased = Integer(IrBinaryOp.Add, day, TypeRules.EpochMondayOffset);
        // MODS preserves the sign. Normalize before converting to the one-based weekday.
        var nonNegative = Integer(IrBinaryOp.Add, Integer(IrBinaryOp.Rem, mondayBased, 7), 7);
        return Integer(IrBinaryOp.Add, Integer(IrBinaryOp.Rem, nonNegative, 7), 1);

        static IrBinary Integer(IrBinaryOp op, IrExpr value, long operand) =>
            new(op, value, new IrConst(IrTypes.Int, operand), IrTypes.Int);
    }

    private IrExpr LowerTiming(BoundTiming timing)
    {
        var duration = timing.Operator == TimingOperator.Duration;
        var active = _l.StatePlace(_self, timing.ActiveSlot, IrTypes.Bool);
        var previous = _l.StatePlace(_self, timing.TimestampSlot, IrTypes.UInt);
        var elapsed = _l.StatePlace(_self, timing.ElapsedSlot, IrTypes.UInt);
        var result = Temp(duration ? IrTypes.Time : IrTypes.Bool);
        if (duration && _l.UsesTimerRoutine(_self, timing.ActiveSlot))
        {
            var input = timing.Condition is { } held ? Expr(held, root: true) : new IrConst(IrTypes.Bool, true);
            _body.Add(new IrAssign(result, _l.CallTimer(_self, timing.ActiveSlot, input, null)!));
            return new IrLoad(result);
        }

        var end = NewLabel();
        var first = NewLabel();
        var reset = timing.Condition is null ? end : NewLabel();
        _body.Add(new IrAssign(result, Default(result.Type)));
        if (timing.Condition is { } condition)
        {
            _body.Add(new IrJumpIfFalse(Expr(condition, root: true), reset));
        }

        var now = SampleClock();
        _body.Add(new IrJumpIfFalse(new IrLoad(active), first));
        var limit = new IrConst(IrTypes.UInt, duration ? (long)int.MaxValue : timing.Interval);
        if (timing.Operator == TimingOperator.After)
        {
            // A reached limit doubles as the latch until a false condition is observed.
            _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Lt, new IrLoad(elapsed), limit, IrTypes.Bool), end));
        }

        // SUB yields the elapsed milliseconds modulo the counter width, including a rollover between samples.
        var delta = Temp(IrTypes.UInt);
        _body.Add(new IrAssign(delta, new IrBinary(IrBinaryOp.Sub, now, new IrLoad(previous), IrTypes.UInt)));
        _body.Add(new IrAssign(previous, now));

        // Compare against the time still needed before adding, so the accumulated time cannot wrap.
        var remaining = new IrBinary(IrBinaryOp.Sub, limit, new IrLoad(elapsed), IrTypes.UInt);
        var below = NewLabel();
        var sampled = NewLabel();
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ge, new IrLoad(delta), remaining, IrTypes.Bool), below));
        IrExpr reached = limit;
        if (timing.Operator == TimingOperator.Every)
        {
            // Keep the phase but emit only one pulse, even when several periods were missed.
            var overdue = new IrBinary(IrBinaryOp.Sub, new IrLoad(delta), remaining, IrTypes.UInt);
            reached = new IrBinary(IrBinaryOp.Rem, overdue, limit, IrTypes.UInt);
        }
        _body.Add(new IrAssign(elapsed, reached));
        if (!duration) _body.Add(new IrAssign(result, new IrConst(IrTypes.Bool, true)));
        _body.Add(new IrJump(sampled));
        _body.Add(new IrLabel(below));
        _body.Add(new IrAssign(elapsed, new IrBinary(IrBinaryOp.Add, new IrLoad(elapsed), new IrLoad(delta), IrTypes.UInt)));
        _body.Add(new IrLabel(sampled));
        if (duration) _body.Add(new IrAssign(result, new IrConvert(new IrLoad(elapsed), IrTypes.Time)));
        _body.Add(new IrJump(end));

        _body.Add(new IrLabel(first));
        _body.Add(new IrAssign(previous, now));
        _body.Add(new IrAssign(elapsed, Default(IrTypes.UInt)));
        _body.Add(new IrAssign(active, new IrConst(IrTypes.Bool, true)));
        if (reset != end)
        {
            _body.Add(new IrJump(end));
            _body.Add(new IrLabel(reset));
            _body.Add(new IrAssign(active, new IrConst(IrTypes.Bool, false)));
        }
        _body.Add(new IrLabel(end));
        return new IrLoad(result);
    }

    private IrExpr LowerSample(BoundSample expression)
    {
        var declaredType = _l.MapType(expression.Operand.Type, expression.Syntax.Span);
        // R3-01: a narrow integer is sampled with its 32-bit intermediate, like the binder's state slot
        var operandType = IrLowering.SampleStorage(declaredType);
        if (expression.Operator == SampleOperator.Rising)
        {
            // D-066: LETX keeps the previous value in one bit of the instance. Evaluated here, in order, as a statement.
            var edge = Temp(IrTypes.Bool);
            _body.Add(new IrAssign(edge, new IrEdge(Expr(expression.Operand, root: true),
                _l.StatePlace(_self, expression.PreviousSlot, IrTypes.Bool))));
            return new IrLoad(edge);
        }

        var previous = _l.StatePlace(_self, expression.PreviousSlot, operandType);
        var initialized = _l.StatePlace(_self, expression.InitializedSlot, IrTypes.Bool);
        var sample = Temp(operandType);
        var operand = Expr(expression.Operand, root: true);
        _body.Add(new IrAssign(sample, operandType == declaredType ? operand : new IrConvert(operand, operandType)));
        IrExpr current = new IrLoad(sample);
        IrExpr before = new IrLoad(previous);

        bool previousValue = expression.Operator == SampleOperator.Previous;
        var result = Temp(previousValue ? operandType : IrTypes.Bool);
        if (expression.Operator is SampleOperator.Previous or SampleOperator.Changed)
        {
            var initial = NewLabel();
            var ready = NewLabel();
            _body.Add(new IrJumpIfFalse(new IrLoad(initialized), initial));
            _body.Add(new IrAssign(result, previousValue ? before : Comparison(IrBinaryOp.Ne, before, current)));
            _body.Add(new IrJump(ready));
            _body.Add(new IrLabel(initial));
            _body.Add(new IrAssign(result, previousValue ? current : new IrConst(IrTypes.Bool, false)));
            _body.Add(new IrLabel(ready));
        }
        else
        {
            var transition = expression.Operator == SampleOperator.Rising
                ? new IrBinary(IrBinaryOp.And, new IrUnary(IrUnaryOp.Not, before, IrTypes.Bool), current, IrTypes.Bool)
                : new IrBinary(IrBinaryOp.And, before, new IrUnary(IrUnaryOp.Not, current, IrTypes.Bool), IrTypes.Bool);
            _body.Add(new IrAssign(result, new IrBinary(IrBinaryOp.And, new IrLoad(initialized), transition, IrTypes.Bool)));
        }

        // Capture the result before updating the slot, including for strings whose loads carry an address.
        _body.Add(new IrAssign(previous, current));
        _body.Add(new IrAssign(initialized, new IrConst(IrTypes.Bool, true)));
        return previousValue && operandType != declaredType ? new IrConvert(new IrLoad(result), declaredType) : new IrLoad(result);
    }

    /// <summary>
    /// <c>a &amp;&amp; f()</c> / <c>a || f()</c> with a side effect or possible error on the right side: the right side
    /// runs only when the left side does not decide the result (D-035). Otherwise both sides are evaluated and combined
    /// with AND/OR, which is indistinguishable. ST has no short-circuit operator (its AND/OR always evaluate a call, X0); the pattern is
    /// that of the ST compiler for the nested IF that expresses it: <c>t := a; IF t THEN t := f(); END_IF</c>
    /// (<c>LD t / JMC</c>), for || <c>IF NOT t</c> (<c>LD t / NEG / JMC</c>).
    /// </summary>
    private IrExpr ShortCircuit(BoundBinary b)
    {
        var result = Temp(IrTypes.Bool);
        _body.Add(new IrAssign(result, Expr(b.Left, root: true)));
        var skip = NewLabel();
        IrExpr decided = new IrLoad(result);
        if (b.Operator == BinaryOperator.LogicalOr) decided = new IrUnary(IrUnaryOp.Not, decided, IrTypes.Bool);
        _body.Add(new IrJumpIfFalse(decided, skip));
        _body.Add(new IrAssign(result, Expr(b.Right, root: true)));   // calls inside the right side are hoisted here, after the jump
        _body.Add(new IrLabel(skip));
        return new IrLoad(result);
    }

    private IrExpr LowerBitSelection(BoundBitSelection selection)
    {
        var register = Expr(selection.Receiver);
        if (selection.Type == BuiltinTypeSymbol.Bool)
        {
            var beforeIndex = _body.Count;
            var mask = BitMask(selection, register.Type);
            if (_body.Count != beforeIndex) register = CaptureValue(register, beforeIndex);
            var selected = new IrBinary(IrBinaryOp.And, register, mask, register.Type);
            return new IrBinary(IrBinaryOp.Ne, selected, new IrConst(register.Type, 0L), IrTypes.Bool);
        }

        IrExpr bits = new IrConvert(register, IrTypes.UInt);
        if (selection.Low != 0)
        {
            bits = new IrBinary(IrBinaryOp.Shr, bits, new IrConst(IrTypes.Int, (long)selection.Low), IrTypes.UInt);
        }

        return selection.Width == 32 ? bits
            : new IrBinary(IrBinaryOp.And, bits, new IrConst(IrTypes.UInt, selection.Mask), IrTypes.UInt);
    }

    private IrExpr BitMask(BoundBitSelection selection, IrType registerType)
    {
        if (selection.DynamicIndex is not { } index)
            return new IrConst(registerType, selection.Mask << selection.Low);

        var width = ((BuiltinTypeSymbol)selection.Receiver.Type).Size * 8;
        return new IrBinary(IrBinaryOp.Shl, new IrConst(registerType, 1L),
            new IrIndexCheck(Expr(index), width), registerType);
    }

    private IrExpr LowerComparisons(BoundComparisonSequence sequence)
    {
        IrExpr Operand(BoundExpression operand) => operand.Type is StringTypeSymbol ? StringOperand(operand) : Expr(operand);

        IrExpr Compare(BoundBinary pair, IrExpr left, IrExpr right) =>
            Comparison(ComparisonOperator(pair.Operator), ConvertOperand(left, pair.Left), ConvertOperand(right, pair.Right));

        IrExpr ConvertOperand(IrExpr value, BoundExpression typed)
        {
            if (typed.ConstantValue is not null) return Expr(typed);
            // TaktFuzz N-009: strings of different capacities compare as they are; the backend has no string conversion here
            if (value.Type is IrStringType) return value;
            var type = _l.MapType(typed.Type, typed.Syntax.Span);
            return value.Type == type ? value : new IrConvert(value, type);
        }

        var first = CaptureValue(Operand(sequence.Operands[0]));
        if (sequence.Kind == ComparisonSequenceKind.Range)
        {
            // Both bounds are evaluated even when the lower-bound test would already fail.
            var lower = CaptureValue(Operand(sequence.Operands[1]));
            var upper = CaptureValue(Operand(sequence.Operands[2]));
            return new IrBinary(IrBinaryOp.And, Compare(sequence.Comparisons[0], first, lower),
                Compare(sequence.Comparisons[1], first, upper), IrTypes.Bool);
        }

        if (sequence.Comparisons.IsEmpty) return new IrConst(IrTypes.Bool, false);
        if (sequence.Comparisons.Length == 1) return Compare(sequence.Comparisons[0], first, Operand(sequence.Operands[1]));

        var result = Temp(IrTypes.Bool);
        var end = NewLabel();
        var list = sequence.Kind == ComparisonSequenceKind.List;
        for (var i = 0; i < sequence.Comparisons.Length; i++)
        {
            var last = i == sequence.Comparisons.Length - 1;
            var next = Operand(sequence.Operands[i + 1]);
            if (!list && !last) next = CaptureValue(next);
            _body.Add(new IrAssign(result, Compare(sequence.Comparisons[i], first, next)));
            if (last) break;

            IrExpr test = new IrLoad(result);
            if (list) test = new IrUnary(IrUnaryOp.Not, test, IrTypes.Bool);
            _body.Add(new IrJumpIfFalse(test, end));
            if (!list) first = next;
        }

        _body.Add(new IrLabel(end));
        return new IrLoad(result);
    }

    /// <summary>
    /// A comparison which the program asks for: an operator of the source, a label of a switch, <c>contains</c> and
    /// <c>changed</c>. The lowering's own comparisons never see NaN and do not need this.
    /// <para>D-062: on the real CP-1001 and on F2 before the fix, GTF and GTDF (and LTF/LTDF negated for &gt;=) are true
    /// when an operand is NaN, LTF/LTDF and the negated GTF/GTDF are false. IEEE 754 results therefore come from the
    /// mirrored comparison: a &gt; b is b &lt; a and a &gt;= b is b &lt;= a. Calls are already hoisted, so the operands
    /// may be loaded in the other order.</para>
    /// <para>This holds for the real CP-1001 (series L, D-083); series K is taken as equal to it. The built-in simulator of
    /// K and L differs for NaN (<c>==</c> and <c>&lt;=</c> true, <c>!=</c> false); the code does not compensate for that.</para>
    /// <para>F2 since the fix of GTF/GTDF (simulator 2.6.083, December 2026): GTF/GTDF, LTF/LTDF and EQF/EQDF are all
    /// false with NaN, so the negated GTF/GTDF of &lt;= is true. There &lt;= (and &gt;= mirrored to it) is LTF/LTDF OR the
    /// equality flag (<see cref="IrBinaryOp.LeByEqualFlag"/>), as the ST compiler now builds it. The mode platform on F2
    /// takes over both forms of the ST compiler: &lt;= as above and &gt;= as GTF/GTDF OR the equality flag
    /// (<see cref="IrBinaryOp.GeByEqualFlag"/>), without mirroring.</para>
    /// </summary>
    private IrExpr Comparison(IrBinaryOp op, IrExpr left, IrExpr right)
    {
        if (left.Type is not IrScalarType { IsReal: true })
            return new IrBinary(op, left, right, IrTypes.Bool);
        if (_l.RealComparisons != RealComparisonMode.Ieee)
        {
            if (_l.Target == TargetPlatform.F2)
                op = op switch { IrBinaryOp.Le => IrBinaryOp.LeByEqualFlag, IrBinaryOp.Ge => IrBinaryOp.GeByEqualFlag, _ => op };
            return new IrBinary(op, left, right, IrTypes.Bool);
        }

        if (op is IrBinaryOp.Gt or IrBinaryOp.Ge)
        {
            (left, right) = (right, left);
            op = op == IrBinaryOp.Gt ? IrBinaryOp.Lt : IrBinaryOp.Le;
        }

        if (op == IrBinaryOp.Le && _l.Target == TargetPlatform.F2) op = IrBinaryOp.LeByEqualFlag;
        return new IrBinary(op, left, right, IrTypes.Bool);
    }

    private static bool IsComparison(IrBinaryOp op) =>
        op is IrBinaryOp.Eq or IrBinaryOp.Ne or IrBinaryOp.Lt or IrBinaryOp.Le or IrBinaryOp.Gt or IrBinaryOp.Ge;

    private static IrBinaryOp ComparisonOperator(BinaryOperator op) => op switch
    {
        BinaryOperator.Equal => IrBinaryOp.Eq,
        BinaryOperator.NotEqual => IrBinaryOp.Ne,
        BinaryOperator.Less => IrBinaryOp.Lt,
        BinaryOperator.LessOrEqual => IrBinaryOp.Le,
        BinaryOperator.Greater => IrBinaryOp.Gt,
        BinaryOperator.GreaterOrEqual => IrBinaryOp.Ge,
        _ => throw new InvalidOperationException(op.ToString()),
    };

    /// <summary>
    /// D-054: index into the block of elements: (i₀ − lo₀) · n₁ + (i₁ − lo₁) … row by row. With several dimensions every
    /// index is range-checked against its own dimension (RCHK, as the ST compiler does, X15); the element access checks
    /// the result against the whole block.
    /// </summary>
    private IrExpr ArrayIndex(BoundArrayIndex ai)
    {
        IrExpr? flat = null;
        for (var k = 0; k < ai.Indices.Length; k++)
        {
            var d = ai.Dimensions[k];
            var before = _body.Count;
            var index = Expr(ai.Indices[k]);
            // TaktFuzz N-008: an index already evaluated must not see the effects of a later one (m[i, ++i])
            if (flat is not null && _body.Count != before) flat = CaptureValue(flat, before);
            IrExpr term = index is IrConst { Value: long c }
                ? new IrConst(IrTypes.Int, c - d.Lower)
                : d.Lower == 0 ? index : new IrBinary(IrBinaryOp.Sub, index, new IrConst(IrTypes.Int, (long)d.Lower), IrTypes.Int);
            if (ai.Indices.Length > 1 && term is not IrConst) term = new IrIndexCheck(term, d.Length);
            flat = flat switch
            {
                null => term,
                IrConst { Value: long f } when term is IrConst { Value: long t } => new IrConst(IrTypes.Int, f * d.Length + t),
                _ => new IrBinary(IrBinaryOp.Add, new IrBinary(IrBinaryOp.Mul, flat, new IrConst(IrTypes.Int, (long)d.Length), IrTypes.Int), term, IrTypes.Int),
            };
        }

        return flat!;
    }

    /// <summary>
    /// <c>c ? a : b</c> (D-055): only the chosen branch runs. The value goes through a temporary, as the ST compiler does for
    /// the IF that expresses it: <c>IF c THEN t := a; ELSE t := b; END_IF</c>.
    /// </summary>
    private IrExpr Conditional(BoundConditional ce, SourceSpan at, Action<IrPlace, BoundExpression>? store = null)
    {
        store ??= StoreBranchValue;
        var type = _l.MapType(ce.Type, at);
        var result = Temp(IntermediateStorage(type));
        var otherwise = NewLabel();
        var end = NewLabel();
        _body.Add(new IrJumpIfFalse(Expr(ce.Condition, root: true), otherwise));
        store(result, ce.WhenTrue);
        _body.Add(new IrJump(end));
        _body.Add(new IrLabel(otherwise));
        store(result, ce.WhenFalse);
        _body.Add(new IrLabel(end));
        return Loaded(result, type);
    }

    /// <summary>
    /// R3-01: the result of ?: or a switch expression of a narrow integer type keeps its 32-bit intermediate, as the
    /// branch would without the selection (byte b = 1; (c ? b - 2 : b) is -1).
    /// </summary>
    private static IrType IntermediateStorage(IrType type) => IrLowering.SampleStorage(type);

    private static IrExpr Loaded(IrLocalPlace place, IrType type) =>
        place.Type == type ? new IrLoad(place) : new IrConvert(new IrLoad(place), type);

    private IrExpr LowerSwitchExpression(BoundSwitchExpression selection, Action<IrPlace, BoundExpression>? store = null)
    {
        if (selection.SelectedArm is int chosen) return Expr(selection.Arms[chosen].Value, root: true);

        store ??= StoreBranchValue;
        var selector = CaptureValue(Expr(selection.Selector, root: true));
        var type = _l.MapType(selection.Type, selection.Syntax.Span);
        var result = Temp(IntermediateStorage(type));
        var labels = selection.Arms.Select(_ => NewLabel()).ToArray();
        var end = NewLabel();
        for (var i = 0; i + 1 < selection.Arms.Length; i++)
        {
            var test = selection.Arms[i].Test!;
            JumpOnSwitchMatch(selector, test.Right, labels[i], test.Operator);
        }
        _body.Add(new IrJump(labels[^1]));

        for (var i = 0; i < selection.Arms.Length; i++)
        {
            _body.Add(new IrLabel(labels[i]));
            store(result, selection.Arms[i].Value);
            if (i + 1 < selection.Arms.Length) _body.Add(new IrJump(end));
        }
        _body.Add(new IrLabel(end));
        return Loaded(result, type);
    }

    /// <summary>The longest text of a converted scalar: a narrow intermediate prints as <c>int</c> (<c>-2147483648</c>).</summary>
    private static int TextLimit(IrType type) => type is IrScalarType
        { Kind: IrScalar.Int or IrScalar.UInt or IrScalar.Short or IrScalar.UShort or IrScalar.SByte or IrScalar.Byte }
        ? 11 : StringTypeSymbol.DefaultCapacity;

    private void StoreBranchValue(IrPlace result, BoundExpression branch)
    {
        if (result.Type is IrStringType) AssignString(result, StringOperand(branch));
        else _body.Add(new IrAssign(result, Expr(branch, root: true)));
    }

    private IrExpr ReadInput(IrPlace slot, IrType type, PortSymbol? port)
    {
        if (!IsDirectReference(slot))
            slot = new IrDerefPlace(CaptureValue(PointerTo(slot)), slot.Type);

        var method = _l.InputAccessor(type).Methods[0];
        var constant = _l.ConstantComputedInput(port, type);
        if (_specializedInput is { } input && slot is IrFieldPlace { Base: IrThisPlace } field
            && field.Field == input.Name && _specializedComputed is bool computed)
        {
            return computed
                ? Computed()
                : new IrLoad(new IrDerefPlace(new IrLoad(IrLowering.InputPointer(slot)), type));
        }

        if (type is IrScalarType && _l.AlwaysComputedInput(port))
        {
            _l.Report.Add("O07", "computed-inputs");
            return Computed();
        }

        var result = Temp(type);
        var reference = NewLabel();
        var end = NewLabel();
        var selector = new IrLoad(IrLowering.InputSelector(slot));
        _body.Add(new IrJumpIfFalse(new IrBinary(IrBinaryOp.Ne, selector, Default(selector.Type), IrTypes.Bool), reference));
        Assign(Computed());
        _body.Add(new IrJump(end));
        _body.Add(new IrLabel(reference));
        Assign(new IrLoad(new IrDerefPlace(new IrLoad(IrLowering.InputPointer(slot)), type)));
        _body.Add(new IrLabel(end));
        return new IrLoad(result);

        IrExpr Computed()
        {
            if (constant is not null)
            {
                _l.Report.Add("O09", "constant-inputs");
                return constant;
            }
            var known = _specializedInput is { } specialized && slot is IrFieldPlace { Base: IrThisPlace } own
                && own.Field == specialized.Name ? _specializedGetter : null;
            if ((known ?? _l.UniqueComputedGetter(port)) is { } getter)
            {
                _l.Report.Add("O07", "direct-calls");
                return DirectInterfaceCall(getter, slot, [], type, []);
            }
            return new IrInterfaceCall(slot, ((IrInterfaceRefType)slot.Type).Interface, method.FullName, 0, [], type)
                { BiasedLabel = true };
        }

        void Assign(IrExpr value)
        {
            if (type is IrStringType) AssignString(result, value);
            else _body.Add(new IrAssign(result, value));
        }
    }

    private IrExpr LowerCall(BoundCall call)
    {
        var at = call.Syntax.Span;
        var receiver = call.Receiver is { } target ? Place(target) : call.Callee is MethodSymbol ? _self : null;
        if (_l.Compilation.Options.Optimizations.HasFlag(OptimizationPasses.InstanceSpecialization)
            && call.Arguments.IsEmpty && call.Callee is MethodSymbol method && call.Receiver is { } instance
            && receiver is not null && StaticReceiver(receiver)
            && _l.SpecializedInstanceMethod(method, instance) is { } specialized)
        {
            _l.Report.Add("O09", "specialized-calls");
            return new IrCall(specialized, receiver, [], IrTypes.Void);
        }

        var interfaceCall = call.Callee is MethodSymbol { Owner: InterfaceSymbol };
        var concrete = interfaceCall && call.Receiver is { } reference
            && _l.Compilation.Options.Optimizations.HasFlag(OptimizationPasses.Devirtualization)
            ? KnownInterfaceReceiver(reference) : null;
        if (_projectedArguments.TryGetValue(call, out var captured))
        {
            return MakeCall(call.Callee, receiver, captured, _l.MapType(call.Type, at), call.Arguments, concrete);
        }
        if (receiver is not null)
        {
            if (interfaceCall && !IsDirectReference(receiver))
            {
                receiver = new IrDerefPlace(CaptureValue(PointerTo(receiver)), receiver.Type);
            }
            else if (!call.Arguments.IsEmpty)
            {
                receiver = CapturePlace(receiver);
            }
        }

        return MakeCall(call.Callee, receiver, LowerArguments(call.Arguments), _l.MapType(call.Type, at), call.Arguments, concrete);
    }

    /// <param name="written">The bound arguments of a call in the source, to recognize omitted defaults. Calls the
    /// compiler makes itself pass none, so they write every parameter.</param>
    private IrExpr MakeCall(CallableSymbol callee, IrPlace? receiver, ImmutableArray<IrExpr> arguments, IrType returnType,
        ImmutableArray<BoundArgument> written = default, ComponentTypeSymbol? concrete = null)
    {
        if (_l.Compilation.Options.Optimizations.HasFlag(OptimizationPasses.InlineScalarReturns)
            && !written.IsDefault && TryInlineScalarReturn(callee, receiver, arguments, returnType) is { } inline)
        {
            _l.Report.Add("O05", "inlined-returns");
            return inline;
        }

        var atRest = written.IsDefault ? [] : AtRest(callee, written, arguments);
        if (callee is MethodSymbol { Owner: InterfaceSymbol } dispatched
            && _l.InterfaceImplementation(dispatched, concrete) is { } implementation)
        {
            _l.Report.Add("O07", "direct-calls");
            return DirectInterfaceCall(implementation, receiver!, arguments, returnType, atRest);
        }
        return callee switch
        {
            MethodSymbol { Owner: InterfaceSymbol iface } m =>
                new IrInterfaceCall(receiver!, iface.FullName, IrLowering.MethodName(m), iface.Methods.IndexOf(m), arguments, returnType)
                    { AtRest = atRest },
            MethodSymbol m => new IrCall(IrLowering.MethodName(m), receiver, arguments, returnType) { AtRest = atRest },
            FunctionSymbol f => new IrCall(f.FullName, null, arguments, returnType) { AtRest = atRest },
            _ => throw new InvalidOperationException(callee.GetType().Name),
        };
    }

    /// <summary>
    /// D-063: omitted arguments equal to the resting value of the parameter block. A block rests on the default of the
    /// declaration which owns it: the function or method, or the interface method for its implementations. A direct call
    /// of an implementation with another default still writes it.
    /// </summary>
    private ImmutableArray<int> AtRest(CallableSymbol callee, ImmutableArray<BoundArgument> written, ImmutableArray<IrExpr> arguments)
    {
        var owner = callee is MethodSymbol method ? _l.ImplementedInterfaceMethod(method) ?? callee : callee;
        var indexes = ImmutableArray.CreateBuilder<int>();
        for (var i = 0; i < written.Length; i++)
        {
            if (written[i].Value is not BoundDefaultArgument omitted || arguments[i] is not IrConst) continue;
            var resting = owner.Parameters[i];
            if (resting.Declaration.Default is not null && SameConstant(omitted.ConstantValue, resting.DefaultValue))
            {
                indexes.Add(i);
            }
        }

        return indexes.ToImmutable();
    }

    private static bool SameConstant(object? left, object? right) =>
        left is double a && right is double b
            ? BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b)   // 0.0 and -0.0 differ
            : Equals(left, right);

    /// <summary>
    /// Lower arguments in source order and return them in parameter block order. Calls and everything else that needs
    /// statements runs in source order. A value that stays inline has no side effect, so it is evaluated later, when the
    /// backend writes the parameter block: the order of such reads is not part of the language (reference manual 7.8).
    /// </summary>
    private ImmutableArray<IrExpr> LowerArguments(ImmutableArray<BoundArgument> args)
    {
        var values = new IrExpr[args.Length];
        var sourceOrder = BoundArgument.InSourceOrder(args).ToArray();
        // Only snapshot an earlier argument when a later one emits statements that would otherwise execute before it.
        var pending = 0;
        for (var i = 0; i < sourceOrder.Length; i++)
        {
            var (arg, parameter) = sourceOrder[i];
            var before = _body.Count;
            values[parameter] = LowerArgument(arg);
            if (_body.Count == before) continue;
            for (; pending < i; pending++)
            {
                var earlier = sourceOrder[pending].Parameter;
                var count = _body.Count;
                values[earlier] = CaptureValue(values[earlier], before);
                before += _body.Count - count;
            }
        }
        return [.. values];
    }

    private IrExpr LowerArgument(BoundArgument argument)
    {
        if (argument.Value is BoundDiscard discard)
        {
            var at = discard.Syntax.Span;
            var slot = Temp(_l.MapType(discard.Type, at));
            if (discard.Type is StructTypeSymbol st) InitializeStructLocal(slot, st, at);
            else _body.Add(new IrAssign(slot, Default(slot.Type)));
            return new IrAddressOf(slot);
        }

        if (argument.Mode is RefKind.Ref or RefKind.Out) return PointerTo(CapturePlace(Place(argument.Value)));
        return argument.Value.Type is StringTypeSymbol ? StringOperand(argument.Value) : Expr(argument.Value);
    }

    /// <summary>Interface reference addressable without run-time computation (field, constant element, local, through a pointer local).</summary>
    private static bool IsDirectReference(IrPlace p) => p switch
    {
        IrFieldPlace f => IsDirectReference(f.Base) || f.Base is IrThisPlace,
        IrThisPlace or IrLocalPlace or IrGlobalPlace => true,
        IrElementPlace { Index: IrConst } e when e.Array.Type is not IrSliceType => IsDirectReference(e.Array),
        IrDerefPlace { Pointer: IrLoad { Place: IrLocalPlace } } => true,
        _ => false,
    };

    /// <summary>Pointer for a ref/out argument or a ref local (also when the target is itself a reference).</summary>
    private IrExpr PointerToLocal(BoundExpression target) => PointerTo(Place(target));

    private IrExpr PointerTo(IrPlace place) => _l.Addressable(place) switch
    {
        IrDerefPlace d => d.Pointer,
        var p => new IrAddressOf(p),
    };

    /// <summary>
    /// Right side of &amp;&amp;/|| whose evaluation is observable when the left side already decides: a call (side effects),
    /// an element with a run-time index (range check RCHK) or a division that still runs at run time (D-035).
    /// </summary>
    private bool NeedsShortCircuit(BoundExpression e) => e switch
    {
        { ConstantValue: not null } => false,
        BoundUpdate or BoundCall or BoundEmit or BoundIecFunctionCall or BoundIecFbCall or BoundSample or BoundTiming or BoundArrayAggregate
            or BoundPulse or BoundDelay or BoundBlink or BoundHold or BoundRepeat or BoundThen or BoundReactive
            or BoundArrayMembership or BoundJsonRead => true,
        BoundStringCall call => call.Arguments.Any(NeedsShortCircuit),
        BoundInterpolation template => template.Parts.Any(part => part.Value is { } value && NeedsShortCircuit(value)),
        // the methods only read: the statements they lower to are not observable by themselves
        BoundStringMethod method => NeedsShortCircuit(method.Receiver) || method.Arguments.Any(NeedsShortCircuit),
        BoundElementAccess a => a.Array.Type is ArrayTypeSymbol { Length: null }
            || a.Index.ConstantValue is null || NeedsShortCircuit(a.Array) || NeedsShortCircuit(a.Index),
        BoundVariableAccess { Variable: PortSymbol { CanBeComputed: true } } => true,
        BoundVariableAccess { Variable: LocalSymbol local } when _aliases.TryGetValue(local, out var place) =>
            _l.IsInputAccessor(place.Type),
        BoundVariableAccess { Receiver: { } receiver } => NeedsShortCircuit(receiver),
        BoundArrayPropertyAccess property => NeedsShortCircuit(property.Receiver),
        BoundBinary { Operator: BinaryOperator.Divide or BinaryOperator.Remainder } => true,
        BoundConditional or BoundSwitchExpression or BoundComparisonSequence or BoundClamp or BoundSaturatingArithmetic
            or BoundCalendarDifference => true,
        BoundArrayIndex ai => ai.Indices.Any(i => i.ConstantValue is null || NeedsShortCircuit(i)),
        BoundBitSelection bits => bits.DynamicIndex is not null || NeedsShortCircuit(bits.Receiver),
        BoundUnary u => NeedsShortCircuit(u.Operand),
        BoundMathFunction math => NeedsShortCircuit(math.Operand),
        BoundElapsed elapsed => NeedsShortCircuit(elapsed.Start),
        BoundPower power => NeedsShortCircuit(power.Base) || NeedsShortCircuit(power.Exponent),
        BoundBinary b => NeedsShortCircuit(b.Left) || NeedsShortCircuit(b.Right),
        BoundCalendarShift shift => NeedsShortCircuit(shift.Left) || NeedsShortCircuit(shift.Right),
        BoundCalendarPart => true,
        BoundDayOfWeek day => NeedsShortCircuit(day.Receiver),
        BoundRealPredicate test => NeedsShortCircuit(test.Receiver),
        BoundConversion c => NeedsShortCircuit(c.Operand),
        _ => false,
    };
}
