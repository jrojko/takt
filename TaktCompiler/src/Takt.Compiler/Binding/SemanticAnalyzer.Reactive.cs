using System.Collections.Immutable;
using Takt.Compiler.Builtins;
using Takt.Compiler.Symbols;
using Takt.Syntax.Ast;
using static Takt.Compiler.SemanticErrors;
using B = Takt.Compiler.Symbols.BuiltinTypeSymbol;

namespace Takt.Compiler.Binding;

/// <summary>R12-R21: reactive generators, repetition, sequences, the control modifiers and local signals.</summary>
internal sealed partial class SemanticAnalyzer
{
    /// <summary>A hidden bool or counter which an activation of an enclosing reactive expression clears.</summary>
    private int AllocateFlag(ComponentTypeSymbol owner, TypeSymbol? type = null)
    {
        var slot = owner.AllocateState(type ?? B.Bool);
        _ctx.ResetSlots.Add(slot);
        return slot;
    }

    /// <summary>The instance which owns the state of the generator, or null with a diagnostic.</summary>
    private ComponentTypeSymbol? ReactiveOwner(string operation, Node syntax)
    {
        if (_ctx.Projection is { } projection)
        {
            Error(AggregateOperand, syntax.Span, projection.Name, "does not support stateful operators within a per-element projection");
            return null;
        }
        return StatefulOwner(operation, syntax);
    }

    private BoundExpression BindReactiveOperand(Expression operand)
    {
        _ctx.ReactiveOperandDepth++;
        try { return BindValue(operand); }
        finally { _ctx.ReactiveOperandDepth--; }
    }

    private static bool IsFinite(BoundExpression e) => e switch
    {
        BoundPulse or BoundDelay or BoundRepeat => true,
        BoundThen sequence => IsFinite(sequence.Phases[^1]),
        _ => false,
    };

    private static bool IsReactiveNode(BoundExpression e) => e is BoundPulse or BoundDelay or BoundBlink or BoundHold
        or BoundRepeat or BoundThen
        or BoundTiming { Operator: TimingOperator.After or TimingOperator.Every }
        or BoundSample { Operator: SampleOperator.Rising or SampleOperator.Falling or SampleOperator.Changed };

    /// <summary>An event is true for single evaluations; every other bool expression is a level.</summary>
    private static bool IsEvent(BoundExpression e) => e switch
    {
        BoundSample { Operator: SampleOperator.Rising or SampleOperator.Falling or SampleOperator.Changed } => true,
        BoundTiming { Operator: TimingOperator.After or TimingOperator.Every } => true,
        BoundRepeat repeated => repeated.EventSource,
        BoundBinary { Operator: BinaryOperator.LogicalOr } or => IsEvent(or.Left) && IsEvent(or.Right),
        BoundBinary { Operator: BinaryOperator.LogicalAnd } and => IsEvent(and.Left) || IsEvent(and.Right),
        _ => false,
    };

    private void WarnAboutRoot(Node syntax, bool runsOnce)
    {
        if (_ctx.ReactiveOperandDepth != 0 || _ctx.UnreachableExecution) return;
        if (_ctx.LoopDepth > 0) Error(ReactiveInLoop, syntax.Span);
        if (runsOnce && _ctx.ConditionalExecution) Error(ReactiveRunsOnce, syntax.Span);
    }

    /// <summary><c>pulse(T)</c>, <c>delay(T)</c> and <c>blink(on, off)</c>.</summary>
    private BoundExpression BindGenerator(CallExpression call, string name)
    {
        var owner = ReactiveOwner(name, call);
        if (owner is null) return new BoundError(call);
        var blink = name == "blink";
        if (call.Arguments.Length is 0 || call.Arguments.Length > (blink ? 2 : 1)
            || call.Arguments.Any(a => a.Kind != ArgumentKind.Positional))
        {
            Error(TimingOperand, call.Span, name, blink
                ? "requires one or two positive constant time intervals"
                : "requires one positive constant time interval");
            return new BoundError(call);
        }

        var intervals = new long[call.Arguments.Length];
        for (var i = 0; i < intervals.Length; i++)
        {
            var argument = call.Arguments[i].Value;
            var value = BindValue(argument);
            if (value.Type.IsError) return new BoundError(call);
            if (value.Type != B.Time || value.ConstantValue is not long milliseconds || milliseconds <= 0)
            {
                Error(TimingOperand, argument.Span, name, "requires a positive constant time interval");
                return new BoundError(call);
            }
            intervals[i] = milliseconds;
        }

        if (_ctx.OmittingCallArguments) return new BoundOmittedCall(call, B.Bool);
        WarnAboutRoot(call, runsOnce: !blink);
        if (blink)
        {
            return new BoundBlink(call, intervals[0], intervals[^1], AllocateFlag(owner), owner.AllocateState(B.Bool),
                owner.AllocateState(B.UInt), owner.AllocateState(B.UInt));
        }

        var started = AllocateFlag(owner);
        var timestamp = owner.AllocateState(B.UInt);
        var elapsed = owner.AllocateState(B.UInt);
        return name == "delay"
            ? new BoundDelay(call, intervals[0], started, timestamp, elapsed)
            : new BoundPulse(call, intervals[0], started, timestamp, elapsed);
    }

    /// <summary><c>hold(input, T)</c>. The input is a reactive operand: its state is reset with the node.</summary>
    private BoundExpression BindHold(CallExpression call)
    {
        var owner = ReactiveOwner("hold", call);
        if (owner is null) return new BoundError(call);
        if (call.Arguments.Length != 2 || call.Arguments.Any(a => a.Kind != ArgumentKind.Positional))
        {
            Error(TimingOperand, call.Span, "hold", "requires a bool input and a positive constant time interval");
            return new BoundError(call);
        }

        _ctx.ReactiveOperandDepth++;
        BoundExpression input;
        try { input = BindCondition(call.Arguments[0].Value); }
        finally { _ctx.ReactiveOperandDepth--; }

        var intervalSyntax = call.Arguments[1].Value;
        var interval = BindValue(intervalSyntax);
        if (input.Type.IsError || interval.Type.IsError || input.Type != B.Bool) return new BoundError(call);
        if (interval.Type != B.Time || interval.ConstantValue is not long milliseconds || milliseconds <= 0)
        {
            Error(TimingOperand, intervalSyntax.Span, "hold", "requires a positive constant time interval");
            return new BoundError(call);
        }

        if (_ctx.OmittingCallArguments) return new BoundOmittedCall(call, B.Bool);
        WarnAboutRoot(call, runsOnce: false);
        var hold = new BoundHold(call, input, milliseconds, AllocateFlag(owner), AllocateFlag(owner),
            owner.AllocateState(B.UInt), owner.AllocateState(B.UInt));
        owner.Timers.Add(new(true, hold.HighSlot, hold.TailSlot, hold.TimestampSlot, hold.ElapsedSlot));
        return hold;
    }

    /// <summary><c>a then b</c>: every operand is a reactive node, all but the last finish by themselves.</summary>
    private BoundExpression BindThen(ThenExpression syntax)
    {
        var owner = ReactiveOwner("then", syntax);
        if (owner is null) return new BoundError(syntax);

        var failed = false;
        var phases = ImmutableArray.CreateBuilder<BoundExpression>();
        for (var i = 0; i < syntax.Operands.Length; i++)
        {
            var operandSyntax = syntax.Operands[i];
            var operand = BindReactiveOperand(operandSyntax);
            if (operand.Type.IsError || operand is BoundReactive)
            {
                failed = true; // a modified operand was reported as TK2091
            }
            else if (operand is BoundOmittedCall)
            {
                continue;
            }
            else if (!IsReactiveNode(operand))
            {
                Error(ReactiveOperand, operandSyntax.Span, "then");
                failed = true;
            }
            else if (i < syntax.Operands.Length - 1 && !IsFinite(operand))
            {
                Error(ThenOperandNotFinite, operandSyntax.Span);
                failed = true;
            }
            else if (operand is BoundThen nested)
            {
                // the inner sequence changes phases exactly as the flat one does
                phases.AddRange(nested.Phases);
            }
            else
            {
                phases.Add(operand);
            }
        }

        if (failed) return new BoundError(syntax);
        if (_ctx.OmittingCallArguments) return new BoundOmittedCall(syntax, B.Bool);
        if (phases.Count > byte.MaxValue)
        {
            Error(NotSupported, syntax.Span, "more than 255 phases of 'then'");
            return new BoundError(syntax);
        }

        var result = new BoundThen(syntax, phases.ToImmutable(), AllocateFlag(owner, B.Byte));
        WarnAboutRoot(syntax, runsOnce: IsFinite(result));
        return result;
    }

    private BoundExpression BindRepeat(CallExpression call)
    {
        var owner = ReactiveOwner("repeat", call);
        if (owner is null) return new BoundError(call);
        if (call.Arguments.Length != 2 || call.Arguments.Any(a => a.Kind != ArgumentKind.Positional))
        {
            Error(TimingOperand, call.Span, "repeat", "requires a bool source and a constant count");
            return new BoundError(call);
        }

        var sourceSyntax = call.Arguments[0].Value;
        _ctx.ReactiveOperandDepth++;
        BoundExpression source;
        try { source = BindCondition(sourceSyntax); }
        finally { _ctx.ReactiveOperandDepth--; }

        var countSyntax = call.Arguments[1].Value;
        var count = BindValue(countSyntax);
        if (source.Type.IsError || count.Type.IsError || source.Type != B.Bool) return new BoundError(call);
        if (count.Type is not B { IsInteger: true } || count.ConstantValue is not long times || times is < 0 or > int.MaxValue)
        {
            Error(RepeatCount, countSyntax.Span);
            return new BoundError(call);
        }
        if (IsFinite(source))
        {
            Error(RepeatFiniteSource, sourceSyntax.Span);
            return new BoundError(call);
        }

        if (_ctx.OmittingCallArguments) return new BoundOmittedCall(call, B.Bool);
        WarnAboutRoot(call, runsOnce: true);
        var isEvent = IsEvent(source);
        if (times == 0) return new BoundRepeat(call, source, 0, isEvent, -1, -1, -1);
        return new BoundRepeat(call, source, (int)times, isEvent, AllocateFlag(owner, B.UInt), AllocateFlag(owner),
            isEvent ? -1 : AllocateFlag(owner));
    }

    private static string ModifierName(ReactiveModifierKind kind) => kind.ToString().ToLowerInvariant();

    private bool IsSignalType(TypeReference syntax) =>
        !syntax.IsArray && syntax.Name.Parts is [{ Text: "signal" }]
        && !LookupName("signal", _ctx.Lookup).Any(symbol => symbol is TypeSymbol || symbol is TypeAliasSymbol alias && !IsValueAlias(alias));

    /// <summary>
    /// R21: <c>signal w = reactive;</c> steps the expression once, where it is declared. <c>w</c> and its members are
    /// read-only snapshots of that step.
    /// </summary>
    private BoundLocalDeclaration BindSignal(LocalVariableStatement declaration)
    {
        var name = declaration.Name.Text;
        BoundExpression? value = null;
        if (declaration.Initializer is ExpressionInitializer initializer)
        {
            value = BindValue(initializer.Expression);
        }

        var reactive = value is BoundPulse or BoundDelay or BoundBlink or BoundHold or BoundRepeat or BoundThen or BoundReactive;
        if (!reactive && value is not { Type.IsError: true })
        {
            Error(SignalUsage, declaration.Initializer?.Span ?? declaration.Name.Span,
                $"'{name}' needs a reactive initializer: pulse, delay, blink, hold, repeat, then or an expression with 'triggered', 'until' or 'while'");
        }

        if (value is BoundReactive wrapper && IsFinite(wrapper.Operand) && _ctx.This is { } owner)
        {
            value = wrapper with { CompletedSlot = owner.AllocateState(B.Bool) };
        }

        LocalSymbol Snapshot(string symbolName) =>
            new(symbolName, declaration.Name.Span, isRef: false, isReadOnly: true) { Type = B.Bool };

        var snapshot = new SignalSnapshot(Snapshot(name + ".Active"), Snapshot(name + ".Completed"));
        // the members of a snapshot are signals themselves only for the read-only message
        var local = new LocalSymbol(name, declaration.Name.Span, isRef: false, isReadOnly: true)
        {
            Type = reactive ? B.Bool : ErrorTypeSymbol.Instance,
            Signal = snapshot,
        };
        DeclareLocal(local, declaration.Name);
        return new BoundLocalDeclaration(declaration, local, value);
    }

    private Resolved BindSignalMember(MemberAccessExpression syntax, SignalSnapshot snapshot)
    {
        var member = BuiltinMembers.Signal.FirstOrDefault(m => m.Name == syntax.Member.Text);
        if (syntax.Member.Text == Compilation.EditorProbeName)
        {
            _c.EditorProbeSignal = true;
        }
        else if (member is not null)
        {
            _c.BuiltinMemberUses.Add(new BuiltinMemberUse(syntax.Member.Span, member, BuiltinMembers.SignalReceiver));
        }

        if (member is null)
        {
            Error(MemberNotFound, syntax.Member.Span, BuiltinMembers.SignalReceiver, syntax.Member.Text);
            return new RError();
        }

        return new RExpr(new BoundVariableAccess(syntax, null,
            member.Id == BuiltinMemberId.SignalActive ? snapshot.Active : snapshot.Completed));
    }

    private BoundExpression BindReactive(ReactiveExpression syntax)
    {
        var failed = false;
        var nested = _ctx.ReactiveOperandDepth > 0;
        if (nested)
        {
            Error(ReactiveNestedModifier, syntax.Span);
            failed = true;
        }

        for (var i = 1; i < syntax.Modifiers.Length; i++)
        {
            if (syntax.Modifiers[i].Kind > syntax.Modifiers[i - 1].Kind) continue;
            Error(ReactiveModifierOrder, syntax.Modifiers[i].Span, ModifierName(syntax.Modifiers[i].Kind));
            failed = true;
        }

        var resetFrom = _ctx.ResetSlots.Count;
        var operand = BindReactiveOperand(syntax.Operand);
        var reset = _ctx.ResetSlots.Skip(resetFrom).ToImmutableArray();

        BoundExpression? trigger = null, until = null, whileCondition = null;
        foreach (var modifier in syntax.Modifiers)
        {
            var condition = BindCondition(modifier.Condition);
            if (condition.Type != B.Bool) failed = true;
            switch (modifier.Kind)
            {
                case ReactiveModifierKind.Triggered:
                    trigger = condition;
                    if (condition.Type == B.Bool && condition is not BoundOmittedCall && !IsEvent(condition))
                    {
                        Error(ReactiveTriggerNotEvent, modifier.Condition.Span);
                        failed = true;
                    }
                    break;
                case ReactiveModifierKind.Until:
                    until = condition;
                    break;
                default:
                    whileCondition = condition;
                    break;
            }
        }

        if (trigger is not null && whileCondition is not null)
        {
            Error(ReactiveTriggeredWhile, syntax.Span);
            failed = true;
        }

        // A nested modified operand was already reported as TK2091.
        if (!operand.Type.IsError && operand is not (BoundOmittedCall or BoundReactive) && !IsReactiveNode(operand))
        {
            Error(ReactiveOperand, syntax.Operand.Span, ModifierName(syntax.Modifiers[0].Kind));
            failed = true;
        }

        var name = ModifierName(syntax.Modifiers[0].Kind);
        var owner = ReactiveOwner(name, syntax);
        if (owner is null || failed || operand.Type.IsError) return new BoundError(syntax);
        if (_ctx.OmittingCallArguments) return new BoundOmittedCall(syntax, B.Bool);

        WarnAboutRoot(syntax, runsOnce: trigger is null && whileCondition is null && IsFinite(operand));
        var implicitStart = trigger is null && whileCondition is null;
        return new BoundReactive(syntax, operand, trigger, until, whileCondition,
            implicitStart ? owner.AllocateState(B.Bool) : -1, owner.AllocateState(B.Bool),
            whileCondition is null ? -1 : owner.AllocateState(B.Bool), reset);
    }
}
