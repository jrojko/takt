using System.Collections.Immutable;
using Takt.Compiler.Binding;
using Takt.Compiler.Symbols;
using Takt.Syntax.Text;

namespace Takt.Compiler.IR;

/// <summary>
/// O16: the steps of <c>hold</c> and <c>duration</c> are one routine each instead of a copy at every use. The state of a use is a
/// member of its own (<see cref="TimerStruct"/>), the receiver of the routine; the inputs stay on the operand stack (as in O15), so
/// the routine has no static parameters and may run in several processes.
/// </summary>
public sealed partial class IrLowering
{
    internal const string TimerStruct = "<timer>";
    private const string TimerActive = "active", TimerTail = "tail", TimerSample = "sample", TimerElapsed = "elapsed";

    /// <summary>A type with more instances keeps its timers inline: the call would lengthen every cycle that many times.</summary>
    private const int MaxTimerInstances = 16;

    /// <summary>Levels which must stay free below the deepest known chain: the routine and the reserve of the depth warnings.</summary>
    private const int TimerCallReserve = 3;

    /// <summary>Slot of a state in its type to the timer (its first slot) and the member of <see cref="TimerStruct"/>.</summary>
    private readonly Dictionary<(string Type, int Slot), (int Timer, string Member)> _timerSlots = [];

    /// <summary>Decides, before any layout is lowered, which uses call the routines.</summary>
    private void PlanTimers(IReadOnlyList<ComponentTypeSymbol> types)
    {
        if (!_c.Options.Optimizations.HasFlag(OptimizationPasses.SharedTimers) || _c.Program is not { } program
            || _c.Dependencies is not { } graph || graph.DepthResults.Any(d => d.KnownFrames + TimerCallReserve > d.Limit)) return;

        var instances = new Dictionary<ComponentTypeSymbol, long>(ReferenceEqualityComparer.Instance);
        CountInstances(program, 1);
        foreach (var global in _c.Globals) CountType(global.Type, 1);
        var timers = types.Where(t => !IecExported(t) && instances.GetValueOrDefault(t) is > 0 and <= MaxTimerInstances)
            .SelectMany(t => t.Timers.Select(timer => (Type: t, Timer: timer))).ToList();
        foreach (var kind in timers.GroupBy(t => t.Timer.IsHold))
        {
            if (kind.Count() < 2) continue;   // one use is shorter without the call
            foreach (var (type, timer) in kind)
            {
                void Add(int slot, string member) => _timerSlots.Add((type.FullName, slot), (timer.ActiveSlot, member));
                Add(timer.ActiveSlot, TimerActive);
                if (timer.IsHold) Add(timer.TailSlot, TimerTail);
                Add(timer.TimestampSlot, TimerSample);
                Add(timer.ElapsedSlot, TimerElapsed);
            }

            _functions.Add(kind.Key ? HoldRoutine() : DurationRoutine());
            Report.Add("O16", "timer-routines");
        }

        void CountInstances(ComponentTypeSymbol type, long count)
        {
            instances[type] = instances.GetValueOrDefault(type) + count;
            foreach (var field in type.Fields) CountType(field.Type, count);
        }

        void CountType(TypeSymbol type, long count)
        {
            if (type is ComponentTypeSymbol component) CountInstances(component, count);
            else if (type is ArrayTypeSymbol { Length: { } length, Element: ComponentTypeSymbol element }) CountInstances(element, count * length);
        }
    }

    private static IrStruct TimerLayout() => new(TimerStruct,
    [
        new IrField(TimerActive, IrTypes.Bool), new IrField(TimerTail, IrTypes.Bool),
        new IrField(TimerSample, IrTypes.UInt), new IrField(TimerElapsed, IrTypes.UInt),
    ], SourceSpan.None);

    /// <summary>Place of a hidden state: a member of the instance, or of the timer it belongs to.</summary>
    internal IrFieldPlace StatePlace(IrPlace instance, int slot, IrType type) =>
        _timerSlots.TryGetValue((((IrStructType)instance.Type).Name, slot), out var timer)
            ? new(TimerPlace(instance, timer.Timer), timer.Member, type)
            : new(instance, StateFieldName(slot), type);

    private static IrFieldPlace TimerPlace(IrPlace instance, int timer) => new(instance, $"<timer{timer}>", new IrStructType(TimerStruct));

    /// <summary>The step of a timer by its routine, or null when it is generated in place.</summary>
    internal IrExpr? CallTimer(IrPlace instance, int activeSlot, IrExpr input, long? interval)
    {
        if (!UsesTimerRoutine(instance, activeSlot)) return null;
        Report.Add("O16", "timer-calls");
        ImmutableArray<IrExpr> arguments = interval is { } limit ? [input, new IrConst(IrTypes.UInt, limit)] : [input];
        return new IrCall(interval is null ? DurationName : HoldName, TimerPlace(instance, activeSlot), arguments,
            interval is null ? IrTypes.Time : IrTypes.Bool);
    }

    internal bool UsesTimerRoutine(IrPlace instance, int activeSlot) =>
        _timerSlots.ContainsKey((((IrStructType)instance.Type).Name, activeSlot));

    private const string HoldName = TimerStruct + ".<hold>", DurationName = TimerStruct + ".<duration>";

    private static IrFieldPlace TimerMember(string name, IrType type) => new(new IrThisPlace(new IrStructType(TimerStruct)), name, type);

    private static readonly IrConst TimerTrue = new(IrTypes.Bool, true), TimerFalse = new(IrTypes.Bool, false), TimerZero = new(IrTypes.UInt, 0L);

    /// <summary>R16, the steps of FunctionLowering.LowerHold. The counter does not change during a cycle (D-082), so it is read in place.</summary>
    private static IrFunction HoldRoutine()
    {
        IrFieldPlace high = TimerMember(TimerActive, IrTypes.Bool), tail = TimerMember(TimerTail, IrTypes.Bool),
            sample = TimerMember(TimerSample, IrTypes.UInt), elapsed = TimerMember(TimerElapsed, IrTypes.UInt);
        IrLocalPlace input = new("input", IrTypes.Bool), interval = new("interval", IrTypes.UInt), delta = new("delta", IrTypes.UInt);
        var now = new IrLoad(new IrExternPlace(FunctionLowering.Counter1Ms, IrTypes.UInt));
        const int low = 0, running = 1, below = 2, stopped = 3;
        return TimerRoutine(HoldName, IrTypes.Bool, 2, [input, interval, delta],
        [
            new IrJumpIfFalse(new IrLoad(input), low),
            new IrAssign(high, TimerTrue),
            new IrAssign(tail, TimerFalse),
            new IrReturn(TimerTrue),
            new IrLabel(low),
            new IrJumpIfFalse(new IrLoad(high), running),
            new IrAssign(high, TimerFalse),
            new IrAssign(tail, TimerTrue),
            new IrAssign(sample, now),
            new IrAssign(elapsed, TimerZero),
            new IrReturn(TimerTrue),
            new IrLabel(running),
            new IrJumpIfFalse(new IrLoad(tail), stopped),
            new IrAssign(delta, new IrBinary(IrBinaryOp.Sub, now, new IrLoad(sample), IrTypes.UInt)),
            new IrAssign(sample, now),
            // the time still needed is compared, so the accumulated time cannot wrap
            new IrJumpIfFalse(PhaseEnds(delta, new IrLoad(interval), elapsed), below),
            new IrAssign(tail, TimerFalse),
            new IrLabel(stopped),
            new IrReturn(TimerFalse),
            new IrLabel(below),
            new IrAssign(elapsed, new IrBinary(IrBinaryOp.Add, new IrLoad(elapsed), new IrLoad(delta), IrTypes.UInt)),
            new IrReturn(TimerTrue),
        ]);
    }

    /// <summary>The steps of FunctionLowering.LowerTiming for <c>duration</c>: time since the condition became true, at most the largest time.</summary>
    private static IrFunction DurationRoutine()
    {
        IrFieldPlace active = TimerMember(TimerActive, IrTypes.Bool), sample = TimerMember(TimerSample, IrTypes.UInt),
            elapsed = TimerMember(TimerElapsed, IrTypes.UInt);
        IrLocalPlace input = new("input", IrTypes.Bool), delta = new("delta", IrTypes.UInt);
        var now = new IrLoad(new IrExternPlace(FunctionLowering.Counter1Ms, IrTypes.UInt));
        var limit = new IrConst(IrTypes.UInt, (long)int.MaxValue);
        var zero = new IrConst(IrTypes.Time, 0L);
        const int reset = 0, first = 1, below = 2, result = 3;
        return TimerRoutine(DurationName, IrTypes.Time, 1, [input, delta],
        [
            new IrJumpIfFalse(new IrLoad(input), reset),
            new IrJumpIfFalse(new IrLoad(active), first),
            new IrAssign(delta, new IrBinary(IrBinaryOp.Sub, now, new IrLoad(sample), IrTypes.UInt)),
            new IrAssign(sample, now),
            new IrJumpIfFalse(PhaseEnds(delta, limit, elapsed), below),
            new IrAssign(elapsed, limit),
            new IrJump(result),
            new IrLabel(below),
            new IrAssign(elapsed, new IrBinary(IrBinaryOp.Add, new IrLoad(elapsed), new IrLoad(delta), IrTypes.UInt)),
            new IrLabel(result),
            new IrReturn(new IrConvert(new IrLoad(elapsed), IrTypes.Time)),
            new IrLabel(first),
            new IrAssign(sample, now),
            new IrAssign(elapsed, TimerZero),
            new IrAssign(active, TimerTrue),
            new IrReturn(zero),
            new IrLabel(reset),
            new IrAssign(active, TimerFalse),
            new IrReturn(zero),
        ]);
    }

    private static IrBinary PhaseEnds(IrLocalPlace delta, IrExpr limit, IrFieldPlace elapsed) => new(IrBinaryOp.Ge, new IrLoad(delta),
        new IrBinary(IrBinaryOp.Sub, limit, new IrLoad(elapsed), IrTypes.UInt), IrTypes.Bool);

    private static IrFunction TimerRoutine(string name, IrType type, int arguments, ImmutableArray<IrLocalPlace> locals, ImmutableArray<IrStmt> body) =>
        new(name, IrFunctionKind.Method, TimerStruct, type, [], [.. locals.Select(l => new IrVariable(l.Name, l.Type))], body, SourceSpan.None)
        {
            StackArguments = arguments,
        };
}
