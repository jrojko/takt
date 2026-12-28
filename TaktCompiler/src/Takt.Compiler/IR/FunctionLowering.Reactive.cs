using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;

namespace Takt.Compiler.IR;

/// <summary>
/// R12-R21. The nodes are lowered in place, without calls. One evaluation of the outermost node reads the
/// millisecond counter at most once; every timer inside it, including after() and every(), uses that sample.
/// </summary>
internal sealed partial class FunctionLowering
{
    internal const string Counter1Ms = "%SL52"; // System_S.COUNTER_1MS (SysLib, TXV 003 48.01).

    /// <summary>The shared sample while the operand of a reactive node is being lowered.</summary>
    private sealed class ClockScope(int placeholder)
    {
        public int Placeholder { get; } = placeholder;
        public bool IsUsed { get; set; }
    }

    private ClockScope? _clock;

    // Scratch values live only inside the statements of one node, so one frame slot serves every node of the method.
    private IrLocalPlace? _reactiveNow;
    private IrLocalPlace? _reactiveDelta;
    private IrLocalPlace? _reactiveLimit;

    /// <summary>
    /// D-082: Cycle.Now is the counter itself: the PLC refreshes it only between two cycles (measured on both simulators),
    /// so every read of one cycle gives the same value and the timers of the language share this time base.
    /// </summary>
    private IrExpr LowerCycleValue(BoundCycleValue cycle) => cycle.Value switch
    {
        CycleValue.Now => CycleNow(),
        CycleValue.Delta => _l.ReadCycleDelta(),
        _ => _l.ReadCycleCount(),
    };

    private static IrLoad CycleNow() => new(new IrExternPlace(Counter1Ms, IrTypes.Time));

    /// <summary>D-082: the unsigned difference survives one wrap of the counter; it stops at the largest time.</summary>
    private IrExpr LowerElapsed(BoundElapsed elapsed)
    {
        var start = Expr(elapsed.Start);
        return new IrUnary(IrUnaryOp.LimitElapsed, new IrBinary(IrBinaryOp.Sub, CycleNow(), start, IrTypes.Time), IrTypes.Time);
    }

    private IrExpr SampleClock()
    {
        if (_clock is null)
        {
            var now = Temp(IrTypes.UInt);
            _body.Add(new IrAssign(now, new IrLoad(new IrExternPlace(Counter1Ms, IrTypes.UInt))));
            return new IrLoad(now);
        }

        _reactiveNow ??= Temp(IrTypes.UInt);
        if (!_clock.IsUsed)
        {
            // The placeholder keeps the statement positions which enclosing expressions remember.
            _body[_clock.Placeholder] = new IrAssign(_reactiveNow, new IrLoad(new IrExternPlace(Counter1Ms, IrTypes.UInt)));
            _clock.IsUsed = true;
        }
        return new IrLoad(_reactiveNow);
    }

    private T WithSharedClock<T>(Func<T> lower)
    {
        if (_clock is not null) return lower();
        var scope = new ClockScope(_body.Count);
        _body.Add(new IrLabel(NewLabel()));
        _clock = scope;
        try { return lower(); }
        finally
        {
            _clock = null;
            if (!scope.IsUsed) _body.RemoveAt(scope.Placeholder);
        }
    }

    private IrExpr LowerReactiveRoot(BoundExpression node) => node switch
    {
        BoundReactive reactive => LowerReactive(reactive),
        BoundPulse pulse => WithSharedClock(() => LowerPulse(pulse)),
        BoundBlink blink => WithSharedClock(() => LowerBlink(blink)),
        BoundRepeat repeated => WithSharedClock(() => LowerRepeat(repeated)),
        BoundDelay delay => WithSharedClock(() => LowerDelay(delay)),
        BoundHold hold => WithSharedClock(() => LowerHold(hold)),
        BoundThen sequence => WithSharedClock(() => LowerThen(sequence)),
        _ => throw new InvalidOperationException(node.GetType().Name),
    };

    /// <summary>R21. One step at the declaration; the three values are copied so that reading them steps nothing.</summary>
    private void LowerSignal(BoundLocalDeclaration declaration, SignalSnapshot snapshot)
    {
        var node = declaration.Initializer!;
        var value = StoreSnapshot(declaration.Local, Expr(node, root: true));
        IrExpr active, completed;
        if (node is BoundReactive reactive)
        {
            active = new IrLoad(Flag(reactive.ActiveSlot));
            completed = reactive.CompletedSlot < 0 ? False : new IrLoad(Flag(reactive.CompletedSlot));
        }
        else if (Completion(node, value) is { } finished)
        {
            completed = finished;
            active = Not(finished);
        }
        else
        {
            active = True;
            completed = False;
        }

        StoreSnapshot(snapshot.Active, active);
        StoreSnapshot(snapshot.Completed, completed);
    }

    private IrExpr StoreSnapshot(LocalSymbol symbol, IrExpr value)
    {
        var name = DeclareLocal(symbol.Name.Replace('.', '_'), IrTypes.Bool);
        _localNames[symbol] = name;
        var place = new IrLocalPlace(name, IrTypes.Bool);
        Set(place, value);
        return new IrLoad(place);
    }

    private IrFieldPlace Flag(int slot) => _l.StatePlace(_self, slot, IrTypes.Bool);

    private IrFieldPlace Word(int slot) => _l.StatePlace(_self, slot, IrTypes.UInt);

    private static IrConst True => new(IrTypes.Bool, true);

    private static IrConst False => new(IrTypes.Bool, false);

    private static IrExpr Not(IrExpr value) => new IrUnary(IrUnaryOp.Not, value, IrTypes.Bool);

    private void Set(IrPlace place, IrExpr value) => _body.Add(new IrAssign(place, value));

    private void JumpUnless(IrExpr condition, int label) => _body.Add(new IrJumpIfFalse(condition, label));

    private void Mark(int label) => _body.Add(new IrLabel(label));

    /// <summary>Stores the time since the previous sample of the node and keeps the new sample.</summary>
    private IrExpr TimeSinceSample(IrFieldPlace previous)
    {
        var now = SampleClock();
        _reactiveDelta ??= Temp(IrTypes.UInt);
        Set(_reactiveDelta, new IrBinary(IrBinaryOp.Sub, now, new IrLoad(previous), IrTypes.UInt));
        Set(previous, now);
        return new IrLoad(_reactiveDelta);
    }

    /// <summary>
    /// Jumps to <paramref name="below"/> while the phase of length <paramref name="limit"/> still runs. The comparison
    /// uses the remaining time, so the accumulated time cannot wrap.
    /// </summary>
    private void JumpWhilePhaseRuns(IrExpr delta, IrExpr limit, IrFieldPlace elapsed, int below) =>
        JumpUnless(new IrBinary(IrBinaryOp.Ge, delta,
            new IrBinary(IrBinaryOp.Sub, limit, new IrLoad(elapsed), IrTypes.UInt), IrTypes.Bool), below);

    private void Accumulate(IrFieldPlace elapsed, IrExpr delta) =>
        Set(elapsed, new IrBinary(IrBinaryOp.Add, new IrLoad(elapsed), delta, IrTypes.UInt));

    /// <summary>R12. The result is false exactly when the pulse is finished.</summary>
    private IrExpr LowerPulse(BoundPulse pulse)
    {
        var started = Flag(pulse.StartedSlot);
        var previous = Word(pulse.TimestampSlot);
        var elapsed = Word(pulse.ElapsedSlot);
        var limit = new IrConst(IrTypes.UInt, pulse.Interval);
        var result = Temp(IrTypes.Bool);
        int first = NewLabel(), below = NewLabel(), end = NewLabel();
        Set(result, False);
        JumpUnless(new IrLoad(started), first);
        // The reached limit is the latch of the finished state.
        JumpUnless(new IrBinary(IrBinaryOp.Lt, new IrLoad(elapsed), limit, IrTypes.Bool), end);
        var delta = TimeSinceSample(previous);
        JumpWhilePhaseRuns(delta, limit, elapsed, below);
        Set(elapsed, limit);
        _body.Add(new IrJump(end));
        Mark(below);
        Accumulate(elapsed, delta);
        Set(result, True);
        _body.Add(new IrJump(end));
        Mark(first);
        Set(previous, SampleClock());
        Set(elapsed, new IrConst(IrTypes.UInt, 0L));
        Set(started, True);
        Set(result, True);
        Mark(end);
        return new IrLoad(result);
    }

    /// <summary>R15. The value is false from the first evaluation; only the completion is observable.</summary>
    private IrExpr LowerDelay(BoundDelay delay)
    {
        var started = Flag(delay.StartedSlot);
        var previous = Word(delay.TimestampSlot);
        var elapsed = Word(delay.ElapsedSlot);
        var limit = new IrConst(IrTypes.UInt, delay.Interval);
        int first = NewLabel(), below = NewLabel(), end = NewLabel();
        // Both branches need the sample, so it must be read before the first jump.
        var now = SampleClock();
        JumpUnless(new IrLoad(started), first);
        JumpUnless(new IrBinary(IrBinaryOp.Lt, new IrLoad(elapsed), limit, IrTypes.Bool), end);
        var delta = TimeSinceSample(previous);
        JumpWhilePhaseRuns(delta, limit, elapsed, below);
        Set(elapsed, limit);
        _body.Add(new IrJump(end));
        Mark(below);
        Accumulate(elapsed, delta);
        _body.Add(new IrJump(end));
        Mark(first);
        Set(previous, now);
        Set(elapsed, new IrConst(IrTypes.UInt, 0L));
        Set(started, True);
        Mark(end);
        return False;
    }

    /// <summary>R16. The tail starts at the evaluation which sees false after true; a new true cancels it.</summary>
    private IrExpr LowerHold(BoundHold hold)
    {
        var high = Flag(hold.HighSlot);
        var tail = Flag(hold.TailSlot);
        var previous = Word(hold.TimestampSlot);
        var elapsed = Word(hold.ElapsedSlot);
        var limit = new IrConst(IrTypes.UInt, hold.Interval);
        var input = Condition(hold.Input);
        if (_l.CallTimer(_self, hold.HighSlot, input, hold.Interval) is { } call)
        {
            var value = Temp(IrTypes.Bool);
            Set(value, call);
            return new IrLoad(value);
        }

        // Both the start of the tail and its steps need the sample.
        var now = SampleClock();
        var result = Temp(IrTypes.Bool);
        int low = NewLabel(), running = NewLabel(), below = NewLabel(), end = NewLabel();
        Set(result, False);
        JumpUnless(input, low);
        Set(high, True);
        Set(tail, False);
        Set(result, True);
        _body.Add(new IrJump(end));
        Mark(low);
        JumpUnless(new IrLoad(high), running);
        Set(high, False);
        Set(tail, True);
        Set(previous, now);
        Set(elapsed, new IrConst(IrTypes.UInt, 0L));
        Set(result, True);
        _body.Add(new IrJump(end));
        Mark(running);
        JumpUnless(new IrLoad(tail), end);
        var delta = TimeSinceSample(previous);
        JumpWhilePhaseRuns(delta, limit, elapsed, below);
        Set(tail, False);
        _body.Add(new IrJump(end));
        Mark(below);
        Accumulate(elapsed, delta);
        Set(result, True);
        Mark(end);
        return new IrLoad(result);
    }

    private readonly Dictionary<BoundThen, IrLocalPlace> _sequenceDone = new(ReferenceEqualityComparer.Instance);

    private static IrScalarType PhaseType { get; } = new(IrScalar.Byte);

    private static IrConst Phase(int index) => new(PhaseType, (long)index);

    private IrFieldPlace PhasePlace(BoundThen sequence) => _l.StatePlace(_self, sequence.PhaseSlot, PhaseType);

    private IrExpr IsPhase(BoundThen sequence, int index) =>
        new IrBinary(IrBinaryOp.Eq, new IrLoad(PhasePlace(sequence)), Phase(index), IrTypes.Bool);

    /// <summary>
    /// R20. Only the current phase is evaluated. The next one starts at the following evaluation, so the last value
    /// of a finished phase stays visible. The activation which resets the sequence resets its phases too.
    /// </summary>
    private IrExpr LowerThen(BoundThen sequence)
    {
        var result = Temp(IrTypes.Bool);
        var end = NewLabel();
        Set(result, False);
        // The phase number alone cannot tell the completion: the last phase may be entered but not yet stepped.
        IrLocalPlace? done = null;
        if (Completes(sequence))
        {
            done = Temp(IrTypes.Bool);
            Set(done, False);
            _sequenceDone[sequence] = done;
        }
        for (var i = 0; i < sequence.Phases.Length; i++)
        {
            var next = NewLabel();
            var last = i == sequence.Phases.Length - 1;
            if (!last) JumpUnless(IsPhase(sequence, i), next);
            else JumpUnless(IsPhase(sequence, i), end);
            var phase = sequence.Phases[i];
            Set(result, Expr(phase, root: true));
            if (last && done is not null) Set(done, Completion(phase, new IrLoad(result))!);
            if (!last)
            {
                var running = NewLabel();
                JumpUnless(Completion(phase, new IrLoad(result))!, running);
                Set(PhasePlace(sequence), Phase(i + 1));
                Mark(running);
                _body.Add(new IrJump(end));
                Mark(next);
            }
        }
        Mark(end);
        return new IrLoad(result);
    }

    /// <summary>R13. At most one change of phase per evaluation; the next phase starts at the observing evaluation.</summary>
    private IrExpr LowerBlink(BoundBlink blink)
    {
        var started = Flag(blink.StartedSlot);
        var off = Flag(blink.OffSlot);
        var previous = Word(blink.TimestampSlot);
        var elapsed = Word(blink.ElapsedSlot);
        var result = Temp(IrTypes.Bool);
        int first = NewLabel(), below = NewLabel(), end = NewLabel();
        // Both branches need the sample, so it must be read before the first jump.
        var now = SampleClock();
        JumpUnless(new IrLoad(started), first);
        var delta = TimeSinceSample(previous);
        IrExpr limit = new IrConst(IrTypes.UInt, blink.OnTime);
        if (blink.OnTime != blink.OffTime)
        {
            _reactiveLimit ??= Temp(IrTypes.UInt);
            var chosen = NewLabel();
            Set(_reactiveLimit, limit);
            JumpUnless(new IrLoad(off), chosen);
            Set(_reactiveLimit, new IrConst(IrTypes.UInt, blink.OffTime));
            Mark(chosen);
            limit = new IrLoad(_reactiveLimit);
        }
        JumpWhilePhaseRuns(delta, limit, elapsed, below);
        Set(off, Not(new IrLoad(off)));
        Set(elapsed, new IrConst(IrTypes.UInt, 0L));
        _body.Add(new IrJump(end));
        Mark(below);
        Accumulate(elapsed, delta);
        _body.Add(new IrJump(end));
        Mark(first);
        Set(previous, now);
        Set(elapsed, new IrConst(IrTypes.UInt, 0L));
        Set(off, False);
        Set(started, True);
        Mark(end);
        Set(result, Not(new IrLoad(off)));
        return new IrLoad(result);
    }

    /// <summary>R14. A finished repetition no longer evaluates its source.</summary>
    private IrExpr LowerRepeat(BoundRepeat repeated)
    {
        if (repeated.Count == 0) return False;
        var count = Word(repeated.CountSlot);
        var done = Flag(repeated.DoneSlot);
        var limit = new IrConst(IrTypes.UInt, (long)repeated.Count);
        var result = Temp(IrTypes.Bool);
        var end = NewLabel();
        Set(result, False);
        JumpUnless(Not(new IrLoad(done)), end);
        Set(result, Expr(repeated.Source, root: true));
        var increment = new IrBinary(IrBinaryOp.Add, new IrLoad(count), new IrConst(IrTypes.UInt, 1L), IrTypes.UInt);
        if (repeated.EventSource)
        {
            JumpUnless(new IrLoad(result), end);
            Set(count, increment);
            JumpUnless(new IrBinary(IrBinaryOp.Ge, new IrLoad(count), limit, IrTypes.Bool), end);
            Set(done, True);
        }
        else
        {
            var previous = Flag(repeated.PreviousSlot);
            int low = NewLabel(), store = NewLabel();
            // A level which is already true at the first sample is the first impulse.
            JumpUnless(new IrLoad(result), low);
            JumpUnless(Not(new IrLoad(previous)), store);
            Set(count, increment);
            _body.Add(new IrJump(store));
            Mark(low);
            JumpUnless(new IrBinary(IrBinaryOp.Ge, new IrLoad(count), limit, IrTypes.Bool), store);
            Set(done, True);
            Mark(store);
            Set(previous, new IrLoad(result));
        }
        Mark(end);
        return new IrLoad(result);
    }

    /// <summary>The value of an expression which an enclosing statement list must not reorder.</summary>
    private IrExpr Condition(BoundExpression condition) => CaptureValue(Expr(condition, root: true));

    /// <summary>
    /// R17-R19. Every control condition runs once per evaluation, in source order. Priority: until, a false while,
    /// activation (trigger, rise of while or the implicit first reach), one step of the operand, its completion.
    /// </summary>
    private IrExpr LowerReactive(BoundReactive reactive)
    {
        var trigger = reactive.Trigger is null ? null : Condition(reactive.Trigger);
        var until = reactive.Until is null ? null : Condition(reactive.Until);
        var whileValue = reactive.While is null ? null : Condition(reactive.While);
        IrExpr? rise = null;
        if (whileValue is not null)
        {
            var previous = Flag(reactive.PreviousWhileSlot);
            var edge = Temp(IrTypes.Bool);
            Set(edge, new IrBinary(IrBinaryOp.And, whileValue, Not(new IrLoad(previous)), IrTypes.Bool));
            Set(previous, whileValue);
            rise = new IrLoad(edge);
        }

        var active = Flag(reactive.ActiveSlot);
        var started = reactive.StartedSlot < 0 ? null : Flag(reactive.StartedSlot);
        var result = Temp(IrTypes.Bool);
        int activate = NewLabel(), run = NewLabel(), end = NewLabel();
        var cancel = until is null && whileValue is null ? (int?)null : NewLabel();
        Set(result, False);
        if (until is not null) JumpUnless(Not(until), cancel!.Value);
        if (whileValue is not null) JumpUnless(whileValue, cancel!.Value);

        JumpUnless(trigger ?? rise ?? Not(new IrLoad(started!)), run);
        Mark(activate);
        ResetState(reactive);
        var finishedLatch = reactive.CompletedSlot < 0 ? null : Flag(reactive.CompletedSlot);
        if (finishedLatch is not null) Set(finishedLatch, False);
        if (started is not null) Set(started, True);
        Set(active, True);
        Mark(run);
        JumpUnless(new IrLoad(active), end);
        WithSharedClock(() =>
        {
            Set(result, Expr(reactive.Operand, root: true));
            if (Completion(reactive.Operand, new IrLoad(result)) is { } completed)
            {
                var running = NewLabel();
                JumpUnless(completed, running);
                Set(active, False);
                if (reactive.CompletedSlot >= 0) Set(Flag(reactive.CompletedSlot), True);
                Mark(running);
            }
            return true;
        });
        if (cancel is int label)
        {
            _body.Add(new IrJump(end));
            Mark(label);
            if (started is not null) Set(started, True);
            Set(active, False);
        }
        Mark(end);
        return new IrLoad(result);
    }

    private static bool Completes(BoundThen sequence) => sequence.Phases[^1] is BoundPulse or BoundDelay or BoundRepeat;

    /// <summary>Whether the operand has just finished by itself, or null for an operand which never finishes.</summary>
    private IrExpr? Completion(BoundExpression operand, IrExpr value) => operand switch
    {
        BoundPulse => Not(value),
        BoundDelay delay => new IrBinary(IrBinaryOp.Ge, new IrLoad(Word(delay.ElapsedSlot)),
            new IrConst(IrTypes.UInt, delay.Interval), IrTypes.Bool),
        BoundThen sequence when Completes(sequence) => new IrLoad(_sequenceDone[sequence]),
        BoundRepeat { Count: 0 } => True,
        BoundRepeat repeated => new IrLoad(Flag(repeated.DoneSlot)),
        _ => null,
    };

    /// <summary>Clears the flags and counters written lexically inside the operand. Times are set on the first step.</summary>
    private void ResetState(BoundReactive reactive)
    {
        var owner = (ComponentTypeSymbol)((MethodSymbol)_callable).Owner;
        foreach (var slot in reactive.ResetSlots)
        {
            var type = _l.MapType(owner.StateTypes[slot], reactive.Syntax.Span);
            Set(_l.StatePlace(_self, slot, type), owner.StateStartsTrue.Contains(slot) ? True : Default(type));
        }
    }
}
