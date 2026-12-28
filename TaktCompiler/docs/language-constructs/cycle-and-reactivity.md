# PLC cycle and reactive constructs

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Construct | State | Implemented | Remaining |
|---|---|---|---|---|
| [R01](#r01) | `prev` – previous value | Implemented |  | — |
| [R02](#r02) | `rising`, `falling` – edge detection | Implemented |  | — |
| [R03](#r03) | `changed` – detection of a change of value | Implemented |  | — |
| [R04](#r04) | `duration` – how long a condition lasts | Implemented |  | — |
| [R05](#r05) | `after` – event after an interval elapses | Implemented |  | The form `after(interval)` bound to the entry to a state belongs to S11. |
| [R06](#r06) | `every` – periodic event | Implemented |  | — |
| [R07](#r07) | `once` – one-time execution | Implemented |  | — |
| [R08](#r08) | `firstCycle`, `startup`, `shutdown` | Implemented |  | Deferred out of scope: `shutdown`. |
| [R09](#r09) | Phases at the beginning and end of the cycle | Implemented |  | — |
| [R10](#r10) | `firstCycle()` – flag of the first cycle | Implemented |  | — |
| [R11](#r11) | `on startup`, `[Startup]` – initialization handler | Implemented |  | — |
| [R12](#r12) | `pulse` – time-limited pulse | Implemented |  | — |
| [R13](#r13) | `blink` – periodic level signal | Implemented |  | — |
| [R14](#r14) | `repeat(expression, count)` – limiting the number of pulses | Implemented |  | A dynamic count. |
| [R15](#r15) | `delay` – time delay | Implemented |  | — |
| [R16](#r16) | `hold` – extending an active signal | Implemented |  | — |
| [R17](#r17) | `triggered` – activation and reset of a subexpression | Implemented |  | — |
| [R18](#r18) | `until` – early end | Implemented |  | — |
| [R19](#r19) | `while` – conditional activity of a reactive expression | Implemented |  | — |
| [R20](#r20) | `then` – succession of finite reactive expressions | Implemented |  | At most 255 phases. |
| [R21](#r21) | `active` and `completed` – observing the life cycle | Implemented |  | A member of a type and passing of a signal are not introduced. |
| [R22](#r22) | `Cycle` – time base of a cycle | Implemented |  | A real PLC and interrupt processes not verified. |
| [R23](#r23) | `elapsed` – time since a given moment | Implemented |  | An actual overflow of the counter not verified. |

- In a project with a root `program` the ordinary PLC cycle calls the methods marked `[Cycle]` or the default `void Takt()`. Other entries are described in [native processes](L05-program-processes.md). Nested instances are called explicitly, for example `light.Takt();`.
- The generated initialization sets initial values and bindings and, as needed, initializes IEC blocks and programs. The library mode without a `program` allows exported components to be called from ST, and the source makes no cyclic entry of its own.
- The order in the generated cycle is: handling of commands of web overviews, the `[CycleStart]` method, the root `Takt()`, the `[CycleEnd]` method, configured ST programs and preparation of states for the web. The root `Takt()` is required, the other steps depend on the declarations and the configuration of the project.
- `prev` and `changed` accept scalar values including enumerations and time types, and strings with a fixed capacity. Each operand is evaluated once in the occurrence reached. A stored string is a copy of the value. To compare exactly one read with the previous sample, store the current value in a local and use, for example, `sample > prev(sample)`.
- Detectors, timers and `once` own hidden non-retentive state in the instance of a type or in the program. After a restart it is zero: Mosaic clears non-retentive memory, so the initialization writes only nonzero values. For types accessible from IEC code it clears the hidden state too (D-110). The compiler allows them in methods without the export `[IecExport]` and reports TK2041 for other contexts. The behaviour at a warm and cold restart depends on Mosaic running the initialization.

Time operators, `Cycle.Now` and `elapsed` measure with the system register `%SL52` (`System_S.COUNTER_1MS`). In the F2 and K simulators its value does not change during a cycle (a real PLC and interrupt processes not verified, [D-082](../design-decisions.md#d-082-the-time-base-of-a-cycle-cycle-and-elapsed)). The source has a step of 1 ms and the subtraction uses 32-bit unsigned arithmetic, which keeps the difference over one overflow of the counter. Less than a whole round of the counter, about 49.7 days, must elapse between samples. [SysLib manual, system registers (in Czech)](https://www.tecomat.cz/uploads/files/DOCS/cze/TXV00348_01_Mosaic_SysLib_cz.pdf)

Sources: [IR and generated initialization](../../src/Takt.Compiler/IR/IrLowering.cs), [handling of web overviews](../../src/Takt.Compiler/IR/IrLowering.WebView.cs), [xPRO backend](../../src/Takt.Backend.XPro/XProEmitter.cs) and [tests of the library mode](../../tests/Takt.Tests/CodeGen/LibraryTests.cs).

## Constructs R

<a id="implicitni-stav"></a>

### Common model of implicit state

Every syntactic occurrence of a stateful construct owns hidden cells for each instance. It updates them when it is really evaluated. A skipped branch, a short-circuited logical expression or a method that is not called does not change the state. A repeated evaluation of the same place, for example in a loop, uses the same state. Time between two samples can elapse during a skipped evaluation too. Changes of the condition in the meantime are not stored anywhere.

Expression calls are contextual. A visible user name can hide a built-in call, the statement `on` chooses the detector directly. Detectors have positional arguments. Stateful operations require a method with its own instance, outside compile-time evaluation and outside a projection of an aggregation. Components with `[IecExport]` do not accept these operations.

[Binding of names, context and arguments](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1300) · [Assignment of state](../../src/Takt.Compiler/IR/IrLowering.cs#L264) · [Test of the state of single instances and of short-circuit](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L105)

<a id="r01"></a>

### R01 – `prev` – previous value

**Supported behaviour.** `prev(expression)` returns the sample just obtained in the first evaluation, and the previously stored sample in later ones. The result has the type of the operand.

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** comparison of the current and past value without manually declared helper variables.

```csharp
if (position > prev(position))
    direction = Direction.Up;
```

**Implementation.** A hidden cell and a flag of the first sample correspond to the operand. The IR loads the operand to a temporary variable, selects the old or current value and stores the new sample. For a string a copy of the contents arises. The expression `position > prev(position)` contains two reads of `position`. If a single current sample is required, store `position` in a local first.

[Binding of detectors](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1766) · [IR of sampling](../../src/Takt.Compiler/IR/FunctionLowering.cs#L1122) · [Test of exact types and strings](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L148)

<a id="r02"></a>

### R02 – `rising`, `falling` – edge detection

**Supported behaviour.** `rising(expression)` returns `true` on the transition `false` → `true`, `falling(expression)` on the transition `true` → `false`. The first sample only stores the value and returns `false`. The operand of type `bool` is evaluated once each time the expression is reached. A skipped evaluation, including short-circuited `&&` and `||`, does not change the state.

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** buttons, sensors, alarms and transitions of logical conditions without explicit `R_TRIG` / `F_TRIG` instances.

```csharp
if (rising(button) && enabled)
    Toggle();

on falling(windowOpen)
    WindowClosed();
```

**Implementation.** Before it stores the current sample, the IR compares the chosen transition with the previous bit and conditions the result by the initialization flag. `on falling(windowOpen) …` wraps the same detector in a conditional statement.

[Binding of detectors](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1766) · [IR of the transition](../../src/Takt.Compiler/IR/FunctionLowering.cs#L1122) · [Test of state places and short-circuit](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L105) · [Test of the statement `on`](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1057)

<a id="r03"></a>

### R03 – `changed` – detection of a change of value

**Supported behaviour.** `changed(expression)` returns `false` for the first sample. Then it uses for the comparison with the previous sample the same rule as `!=` of the given type. It compares real values without tolerance and with the same treatment of NaN as `!=` on the target.

**Difficulty:** 2 · **Usefulness:** 5

**Reason:** publishing changes to Home Assistant, diagnostics and reactions to a change of state without a helper variable for each signal.

```csharp
on changed(temperature)
    PublishTemperature();
```

**Implementation.** The IR evaluates the operand once, compares the new sample with the hidden stored value and then stores the new sample. It supports scalars and strings. Arrays, structures and components cause a type error.

[Binding of detectors](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1766) · [IR of sampling](../../src/Takt.Compiler/IR/FunctionLowering.cs#L1122) · [Sampling test](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L148) · [Test of rejecting an array](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs#L63)

<a id="r04"></a>

### R04 – `duration` – how long a condition lasts

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** a general time primitive allows a long press, a persisting fault or a time condition to be expressed without a manual timer.

```csharp
if (duration(button) >= 800ms)
    IndicateLongPress();
```

**Supported behaviour.** `duration(condition)` accepts one argument of type `bool` and returns `time`. The first true sample starts at zero. A false sample returns zero and prepares a new start. With uninterrupted activity the result saturates at `2147483647ms`.

**Implementation.** The IR stores a flag of activity, the last value of the counter `%SL52` and the interval elapsed so far. A comparison of the increment with the remaining time before the addition prevents an overflow of the sum.

[Binding of time operations](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1710) · [IR of the timer](../../src/Takt.Compiler/IR/FunctionLowering.cs#L1055) · [Test of IR and xPRO including saturation](../../tests/Takt.Tests/CodeGen/TimingTests.cs#L10)

<a id="r05"></a>

### R05 – `after` – event after an interval elapses

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** a one-time reaction after a time elapses, for example a long press, automatic switching off, delayed control.

```csharp
on after(button, 800ms)
    LongPress();

on after(windowOpen && raining, 10s)
    CloseBlinds();
```

**Supported behaviour.** `after(condition, interval)` returns a `bool`, `on after(condition, interval) statement` executes the body when the result is true. The first `true` sample starts the measurement. When the interval is reached, the detector returns `true` once and is armed again only after an observed `false`. The interval must be a positive constant of type `time`.

**Implementation.** The IR shares the counter `%SL52` with `duration`. The elapsed time stops at the limit, and this value also serves as the flag of a pulse already delivered.

[Binding of time operations](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1710) · [Binding of the statement form](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L112) · [IR of the timer](../../src/Takt.Compiler/IR/FunctionLowering.cs#L1055) · [Test of IR and xPRO including rearming](../../tests/Takt.Tests/CodeGen/TimingTests.cs#L10)

<a id="r06"></a>

### R06 – `every` – periodic event

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** periodic reading of sensors, communication and refreshing of data without manual restarting of timers.

```csharp
on every(5s)
    Refresh();
```

**Supported behaviour.** `every(interval)` returns a `bool`. The statement `on every(interval) statement` executes the body at a pulse. The interval must be a positive constant of type `time`. The measurement starts when the expression is first reached and the first pulse comes after a whole period at the earliest. Each evaluation returns at most one pulse, also after several periods were missed.

**Implementation.** The IR subtracts samples of `%SL52` and after a pulse stores the remainder of the division of the exceeded time by the period. It thus keeps the phase of future pulses.

[Binding of time operations](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1710) · [IR of the timer](../../src/Takt.Compiler/IR/FunctionLowering.cs#L1055) · [Test of IR and xPRO including missed periods](../../tests/Takt.Tests/CodeGen/TimingTests.cs#L10)

<a id="r07"></a>

### R07 – `once` – one-time execution

**Supported behaviour.** The block `once { Initialize(); }` is executed when the given place is first reached. The flag is set before the body is entered and is separate for each occurrence and each instance.

**Difficulty:** 1–2 · **Usefulness:** 4

**Reason:** initialization at the first use of a concrete object without a manual flag.

```csharp
void Takt()
{
    once { Initialize(); }

    Control();
}
```

**Implementation.** The semantic analysis requires a block `{ … }` inside a method with its own instance. The IR tests a hidden non-retentive bit and sets it before the body runs. The initialization of the instance clears the bit.

[Grammar](../../Takt.g4#L214) · [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L124) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L210) · [Test of state places](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L105) · [Test of rejecting a free function](../../tests/Takt.Tests/Semantics/SemanticErrorTests.cs#L61)

<a id="r08"></a>

### R08 – Life cycle of the program

**Implemented scope.** `firstCycle()` is an expression of type `bool` for methods and free functions in a project with a root `program`. It returns `true` in every evaluation during the first generated cycle after initialization and `false` outside it. A method marked `[Startup]` or the block `on startup` runs at the end of the initialization.

The root program has a flag of the [first cycle](#r10) and one [initialization handler](#r11). `on shutdown` is deferred out of the scope of the item.

For example `on startup { ready = true; }` sets a state in `P 58`, while `firstCycle()` describes the first pass of `P 0`. [Binding of the flag](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1336) · [xPRO generator](../../src/Takt.Backend.XPro/XProEmitter.cs#L2062) · [Test of the order](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L906)

**Difficulty:** 2–4 · **Usefulness:** 4

**Reason:** to distinguish the first actual cycle of the program from the first use of a component and to allow initialization or a supported end.

**Follow-up proposal.** Verify the order of the user initialization relative to physical I/O and connect `shutdown` to a PLC callback if the given target provides it. Execution cannot be guaranteed at a power failure or crash. R09 describes the boundaries of an ordinary cycle.

<a id="r09"></a>

### R09 – Phases at the beginning and end of the cycle

The root program accepts one block each of `on cycleStart { … }` and `on cycleEnd { … }`, or the corresponding parameterless `void` methods with the attributes `[CycleStart]` and `[CycleEnd]`. The compiler calls the handlers before and after the cyclic methods in P0. The handling of web commands runs first. Configured ST programs and the preparation of states for the web follow after the final phase of P0. A block and a method with the same phase in one program report TK5007. `[EndCycle]` runs in the separate P64.

```csharp
[CycleStart]
void Begin() { ImportCommands(); }

[CycleEnd]
void Finish() { PublishState(); }
```

**Difficulty:** 3 · **Usefulness:** 5

**Reason:** consistent input snapshots, processing of commands from the web/HA, synchronization of published data and deferred events. It also provides a place for generated housekeeping of the compiler.

```csharp
on cycleStart
{
    ImportCommands();
}

void Takt()
{
    lighting.Takt();
    heating.Takt();
}

on cycleEnd
{
    PublishState();
}
```

**Implementation.** The declaration `on` is bound as an internal method with the corresponding attribute. The generated process `P 0` calls the single phases with the instruction `CAL`, so a return from the method `Takt()` continues with the final phase. The phases correspond to the boundaries of the generated Takt cycle. The configuration of Mosaic determines the relation to physical I/O.

[Internal method for the handler of a phase](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs#L487) · [Check of phases](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs#L202) · [xPRO cycle](../../src/Takt.Backend.XPro/XProEmitter.cs#L2084) · [Test of the order of handlers](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1023) · [Test together with a web overview](../../tests/Takt.Tests/CodeGen/WebViewTests.cs#L92)

<a id="r10"></a>

### R10 – `firstCycle()` – flag of the first cycle

**Difficulty** 2 · **Usefulness** 4

The parameterless expression `firstCycle()` returns a `bool`. It can be used in a run-time value context of methods and free functions of a project with a root program. It is true in all evaluations during the first pass of the process `P 0` after initialization, including handlers of the cycle boundaries. In the startup handler and in further cycles it is false.

```csharp
program Controller
{
    int samples;
    void Takt() {
        if (firstCycle()) samples = 0;
        samples = samples + 1;
    }
}
```

**Implementation.** The use of the expression adds two global flags to the IR. The initialization sets the pending flag. At the beginning of the cycle xPRO copies its value to the active flag and clears the pending one. At the end of the cycle it clears the active flag too.

[Binding of the expression](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L1336) · [IR flags](../../src/Takt.Compiler/IR/IrLowering.cs#L167) · [xPRO cycle](../../src/Takt.Backend.XPro/XProEmitter.cs#L2084) · [Test of sharing the flag](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1264) · [Test of context limits](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1306)

<a id="r11"></a>

### R11 – `on startup`, `[Startup]` – initialization handler

**Difficulty** 2 · **Usefulness** 4

The root program can declare one block `on startup { … }` or one separate parameterless `void` method with the attribute `[Startup]`. The entry method `Takt()` does not accept the attribute. The handler runs at the end of `P 58`, after the values and bindings of globals and instances are set and after the configured ST programs are initialized. Whether it repeats depends on Mosaic running `P 58` at a restart.

```csharp
program Controller
{
    int startupCount;
    on startup { startupCount = startupCount + 1; }
    void Takt() {}
}
```

**Implementation.** `on startup` makes an internal method with the attribute `[Startup]`. Both forms go through the same check of the declaration and of the entry call depth. xPRO generates `P 58` and the call of the handler also in a program that would otherwise need no initialization code.

[Grammar of handlers](../../Takt.g4#L88) · [Internal method](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs#L487) · [Check of the declaration](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Attributes.cs#L202) · [xPRO initialization](../../src/Takt.Backend.XPro/XProEmitter.cs#L2133) · [Test of the order and of making P 58](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L906) · [Test of the call depth](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1096)

## Composition of reactive expressions R12–R21

The [common rules of activation, reset, cancellation and completion](reactivity-rules.md) are binding. They take precedence over the principles below. The program Reactive passed in the F2 and K simulators, it did not run on a real PLC. A description of the supported notation is also in the [reference manual](../../../docs-web/src/content/docs/reference/cyklus-a-reaktivita.md).

The goal is to derive more complex timelines and limited sequences from the composition of small operators, not to introduce coroutines, hand-written state machines or a new scheduler (rejected S11–S14). The constructs R12–R21 do not change the existing R01–R11. Principles of the whole group: Each node owns static state for a syntactic occurrence and an instance. A reactive expression is stepped only at the place where it is really evaluated, not automatically outside a call of the method.

**Value vs. life cycle:** The value is usually a `bool`; the internal state also distinguishes an inactive, active, naturally completed and cancelled expression. `false` in the gap of a blink or during a wait does not mean completion. In the first version allow composition of finite and infinite reactive expressions with an unambiguously defined state; no dynamically allocated tasks or transfer of execution between methods. General expressions with side effects must not be stepped several times without explicit rules.

**Proposed common principles:** `triggered` activates and recursively resets the whole controlled subexpression, not the triggering detector or the ending condition. The trigger and control conditions are sampled every time the expression is reached, in the inactive state too, so that the arming of detectors is not lost. A natural completion is latched until a restart, a cancellation is not a completion. `until` takes precedence over activation and stepping; the output is `false` after a cancellation. A restart on a new event during activity is preferred; details below. In a skipped evaluation events are not processed and the state does not change; real time can elapse until the next sample. All intervals have in the first version a positive constant type `time` (exception: an optional zero delay, if defined). Use the existing source of time `%SL52`; the precision is limited by sampling. For a time series do not generate several actions in one cycle retroactively; keep every allowed pulse observable even with a long cycle, or extend the sequence. The periodic `every` keeps its existing separate semantics including the skipping of missed periods. Verify the details of the boundary between a time phase and a sample, of the counter overflow and of a restart by tests.

**Syntactic direction:** One-word `triggered`, without `by`. The succession `then` is between reactive expressions; the control modifiers `triggered`, `until`, `while` act on the whole expression to the left. The proposed order of precedence: calls and parentheses, `then`, then the life-cycle modifiers in the order `triggered`, `until`/`while`, then assignment; for use as an operand of an ordinary expression recommend parentheses. Verify the exact grammar and conflicts with the `while` statement before the implementation. An example with explicit scope:

```csharp
warning = repeat(blink(300ms), 3)
          triggered after(light.IsOn, 30min)
          until rising(button);
```

In the design do not confuse an event (such as `every`, `changed`, `after` – single occurrences can come in neighbouring cycles too) and a level signal (`blink`, `pulse` – active for several cycles). The internal classification of nodes must keep this information. Inputs without a known classification are level signals; an explicit `rising` provides an event. The statement `on` must keep unambiguous sampling: `on repeat(every(...), N)` once per event, for a level output use edge detection for an action at the beginning.

<a id="r12"></a>

### R12 – `pulse` – time-limited pulse

**Implemented scope.** `pulse(T)`: active immediately, naturally completed after `T`.

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** Time-limited switching on without a manual timer.

```csharp
warning = pulse(2s) triggered rising(button);
```

**Supported behaviour.** After activation the value is `true` immediately. In the first evaluation after the interval elapses it is `false` and the expression is naturally completed. Without `triggered` and `while` it activates when first reached, once per instance; in conditionally executed code TK2097 warns of this. The interval is a positive constant of type `time` (TK2049). [R17](#r17)–[R19](#r19) control the activation and end.

**Implementation.** The state consists of a started flag, the last sample of `%SL52` and the elapsed time. The reached limit also records the completion.

[Grammar](../../Takt.g4) · [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests of timelines and diagnostics](../../tests/Takt.Tests/CodeGen/ReactiveTests.cs) · [run-time sample](../../tests/verify/Reactive.takt) and [scenario](../../tests/Integration/test_reactive.py), not yet run

<a id="r13"></a>

### R13 – `blink` – periodic level signal

**Implemented scope.** `blink(on, off)` with at most one change of phase per evaluation.

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

```csharp
lamp = blink(2s);
lamp = blink(2s, 500ms) while moving;
```

**Supported behaviour.** The first argument is the length of the active phase, the second the length of the gap; without the second one the gap is equally long. After activation it starts with `true`, alternates the phases and never completes by itself. One evaluation changes at most one phase, and the next phase is measured from the evaluation that observed the change. A phase is therefore not shorter than nominal, but the period can grow by the length of a cycle per phase and separate expressions drift apart with time. Unlike `every` it returns a level, not an event.

**Implementation.** The state consists of started and gap flags, the last sample of `%SL52` and the elapsed time of the phase.

[Grammar](../../Takt.g4) · [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests of timelines and diagnostics](../../tests/Takt.Tests/CodeGen/ReactiveTests.cs) · [run-time sample](../../tests/verify/Reactive.takt) and [scenario](../../tests/Integration/test_reactive.py), not yet run

<a id="r14"></a>

### R14 – `repeat(expression, count)` – limiting the number of pulses

**Implemented scope.** `repeat(source, N)` over an event and a level and `on repeat` over an event.

**Difficulty:** 2–3 · **Usefulness:** 5 · **Priority:** P1

**Reason:** To separate the number of repetitions from timing; it is not a loop within one PLC cycle.

```csharp
lamp = repeat(blink(2s), 3) triggered rising(warningRequest);
on repeat(every(10s), 3)
    SendMessage();

on repeat(changed(temperature), 5)
    PublishTemperature();
```

**Supported behaviour.** `repeat` itself does not measure time. The count is an integer constant `0..2147483647` (TK2095). Zero completes the expression at once and the source is not evaluated. An event source lets the first N events through, in neighbouring evaluations too, and completes in the evaluation of the N-th, whose value is still `true`. For a level source a `true` in the first sample counts too; the last pulse runs to its end and the expression completes when the source returns `false` after it. After completion the source is not evaluated. The direct source must not be `pulse`, `delay`, `repeat` or a finite `then` (TK2094). **Attention:** only the direct source is checked. A compound expression with a finite node, for example `repeat(pulse(1s) && x, 3)` or `repeat((delay(1s) then pulse(1s)) || x, 3)`, compiles, but after this node ends no further pulse comes from it; if it does not count `N` pulses by then, it does not complete. `on repeat` requires an event source (TK2096). Without `triggered` and `while` the activation when first reached applies.

**Implementation.** The state consists of a counter, a completion flag and for a level source the previous level; the state of the source belongs to it too.

[Grammar](../../Takt.g4) · [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests of timelines and diagnostics](../../tests/Takt.Tests/CodeGen/ReactiveTests.cs) · [run-time sample](../../tests/verify/Reactive.takt) and [scenario](../../tests/Integration/test_reactive.py), not yet run

<a id="r15"></a>

### R15 – `delay` – time delay

**Implemented scope.** `delay(T)`: active with the value `false`, completed after `T`.

**Difficulty:** 2 · **Usefulness:** 4 · **Priority:** P2

```csharp
warning = (delay(1s) then pulse(2s)) triggered rising(request);
```

**Supported behaviour.** `delay(T)` always has the value `false`. After activation it is active and in the first evaluation after `T` elapses it completes naturally. `false` alone does not mean completion. The interval is a positive constant of type `time` (TK2049); a zero delay is not supported. Without a modifier it activates when first reached. It is intended mainly for [R20](#r20); use `after` to delay a condition.

**Implementation.** The state consists of a started flag, the last sample of `%SL52` and the elapsed time, the same as for `pulse`.

[Grammar](../../Takt.g4) · [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests of timelines and diagnostics](../../tests/Takt.Tests/CodeGen/ReactiveTests.cs) · [run-time sample](../../tests/verify/Reactive.takt) and [scenario](../../tests/Integration/test_reactive.py), not yet run

<a id="r16"></a>

### R16 – `hold` – extending an active signal

**Implemented scope.** `hold(input, T)` with an off-delay from the observed fall.

**Difficulty:** 2 · **Usefulness:** 4 · **Priority:** P2

```csharp
fan = hold(ventilationRequest, 30s);
```

**Supported behaviour.** With `true` at the input the value is `true`. The off-delay starts with the evaluation that first sees `false` after `true`, and ends in the first evaluation after the interval elapses; until then the value stays `true`. A new `true` cancels the off-delay. The input can also be a one-sample event. `hold` never completes by itself and is active with the value `false` too. Detectors and timers in the input belong inside the node and are cleared with it. A cancellation through [R18](#r18) sets the value to `false`.

**Implementation.** The state consists of a flag of the last input, an off-delay flag, the last sample of `%SL52` and the elapsed time. The state of the input belongs to it too.

[Grammar](../../Takt.g4) · [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests of timelines and diagnostics](../../tests/Takt.Tests/CodeGen/ReactiveTests.cs) · [run-time sample](../../tests/verify/Reactive.takt) and [scenario](../../tests/Integration/test_reactive.py), not yet run

<a id="r17"></a>

### R17 – `triggered` – activation and reset of a subexpression

**Implemented scope.** `triggered event` with a restart and a lexical reset of the operand.

**Difficulty:** 3 · **Usefulness:** 5 · **Priority:** P1

```csharp
warning = repeat(blink(300ms), 3)
          triggered after(light.IsOn, 30min)
          until rising(button);
```

**Supported behaviour.** Each evaluation in which the condition is `true` activates the controlled expression: it clears the state written inside the operand and immediately makes the first step. A new event during activity restarts it, also at the same time as a completion. The condition must statically be an event (TK2089): `rising`, `falling`, `changed`, `after`, `every`, `repeat` over an event, `event || event` or `event && condition`. Before the first activation and after completion the value is `false`. Conditions of modifiers and state inside called methods are not cleared. The operand is directly `pulse`, `blink`, `repeat` or a detector or timer (TK2090), and modifiers cannot be nested (TK2091).

**Implementation.** The binder records the slots written inside the operand and the IR clears them at activation. The wrapper stores an activity flag and, without `triggered` and `while`, also a flag of the first start.

[Grammar](../../Takt.g4) · [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests of timelines and diagnostics](../../tests/Takt.Tests/CodeGen/ReactiveTests.cs) · [run-time sample](../../tests/verify/Reactive.takt) and [scenario](../../tests/Integration/test_reactive.py), not yet run

<a id="r18"></a>

### R18 – `until` – early end

**Implemented scope.** `until condition` with precedence over activation and completion.

**Difficulty:** 2–3 · **Usefulness:** 5 · **Priority:** P1

```csharp
motorRequest = pulse(20s)
               triggered rising(start)
               until stopRequested || limitReached;
```

**Supported behaviour.** A true condition takes precedence over everything else: it cancels the activity, returns `false` and consumes a simultaneous activation. After the condition ends, an expression with `triggered` starts only at the next event and with `while` only at a new transition `false` → `true`. Without them it stays cancelled until a restart. A cancellation is not a natural completion. The cancellation of a logical signal does not replace a hardware interlock and safety logic.

**Implementation.** A cancellation clears the activity flag. The internal state of the operand is cleared at the next activation.

[Grammar](../../Takt.g4) · [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests of timelines and diagnostics](../../tests/Takt.Tests/CodeGen/ReactiveTests.cs) · [run-time sample](../../tests/verify/Reactive.takt) and [scenario](../../tests/Integration/test_reactive.py), not yet run

<a id="r19"></a>

### R19 – `while` – conditional activity of a reactive expression

**Implemented scope.** `while condition` with activation at the first `true` and cancellation at `false`.

**Difficulty:** 2–3 · **Usefulness:** 4 · **Priority:** P2

```csharp
lamp = blink(500ms) while garage.IsMoving;
```

**Supported behaviour.** The first `true` sample and every later transition `false` → `true` activate the controlled expression from the beginning. `false` cancels it; it is not a pause that keeps the phase. A completed finite expression does not start again while the condition stays true. `while` can be combined with `until`, not with `triggered` (TK2092). The order of writing is `until`, then `while` (TK2093). The loop statement `while` ([S04](control-flow.md)) keeps its meaning.

**Implementation.** The wrapper stores the previous value of the condition and an activity flag.

[Grammar](../../Takt.g4) · [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests of timelines and diagnostics](../../tests/Takt.Tests/CodeGen/ReactiveTests.cs) · [run-time sample](../../tests/verify/Reactive.takt) and [scenario](../../tests/Integration/test_reactive.py), not yet run

<a id="r20"></a>

### R20 – `then` – succession of finite reactive expressions

**Implemented scope.** `a then b`: the next phase from the following evaluation.

**Difficulty:** 3–4 · **Usefulness:** 5 · **Priority:** P2

```csharp
buzzer = (repeat(blink(200ms), 3) then delay(500ms) then pulse(2s))
         triggered rising(alarm);
```

**Supported behaviour.** After activation only the first phase runs. The next one activates after the natural completion of the previous one, in the following evaluation, and its time is measured from it. The value is the value of the running phase. The whole expression completes with the last phase if that is finite. All phases except the last must be finite (TK2099): `pulse`, `delay`, `repeat` or a finite `then`. The last can also be `blink`, `hold`, a detector or a timer. A cancellation cancels the whole sequence and a restart begins with the first phase. Modifiers cannot be used inside phases (TK2091). A nested `then` behaves as one flat sequence of at most 255 phases. The seam lasts at least one cycle. `then` is not an event, even when it ends with a detector; `repeat` over it therefore counts two events in neighbouring evaluations as one. Drives with different outputs also need their own direction logic and an independent interlock.

**Implementation.** The state consists of one byte with the number of the phase and the states of all phases. The code of each phase is inserted directly in the method and only the running phase is evaluated. No frames are kept between evaluations.

[Grammar](../../Takt.g4) · [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests of timelines and diagnostics](../../tests/Takt.Tests/CodeGen/ReactiveTests.cs) · [run-time sample](../../tests/verify/Reactive.takt) and [scenario](../../tests/Integration/test_reactive.py), not yet run

<a id="r21"></a>

### R21 – `active` and `completed` – observing the life cycle

**Implemented scope.** A local `signal` with `.Active` and `.Completed`.

**Difficulty:** 3 · **Usefulness:** 4 · **Priority:** P2

**Reason:** To react to the end of an activity without confusing it with its temporary inactive phase.

```csharp
signal warning = repeat(blink(200ms), 3) triggered rising(alarm);
lamp = warning;
busy = warning.Active;
if (rising(warning.Completed)) Confirm();
```

**Supported behaviour.** A local `signal` steps the reactive expression once, at the place of the declaration. Its name is a `bool` value, and `.Active` and `.Completed` are read-only snapshots of the same step. The gap of `blink` and the wait of `delay` are active. `Completed` holds from the natural completion to a new activation; a cancellation does not set it, and neither `until` nor a fall of `while` clears it after completion. The rules of use and TK2100 are described in the [language reference](../../../docs-web/src/content/docs/reference/cyklus-a-reaktivita.md). The functions `active()` and `completed()`, a member of type `signal` and its passing are not introduced.

**Implementation.** The snapshot consists of three local `bool` variables. For a signal a controlled finite expression also stores one bit of completion; other reactive expressions do not have it.

[Grammar](../../Takt.g4) · [Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Reactive.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests of timelines and diagnostics](../../tests/Takt.Tests/CodeGen/ReactiveTests.cs) · [run-time sample](../../tests/verify/Reactive.takt) and [scenario](../../tests/Integration/test_reactive.py), not yet run

<a id="r22"></a>

### R22 – `Cycle` – time base of a cycle

**Implemented scope.** `Cycle.Now`, `Cycle.Delta`, `Cycle.Count`, `Cycle.First`.

**Difficulty:** 2 · **Usefulness:** 5 · **Priority:** P1

**Reason:** The cycle time is available in every method without passing a parameter `now`.

```csharp
if (Cycle.First) { started = Cycle.Now; }
position += speed * float(int(Cycle.Delta)) / 1000.0;
if (Cycle.Count % 100 == 0) { Report(); }
```

**Supported behaviour.** `Cycle.Now` (`time`) is the system time at the beginning of the current cycle, the same in the whole cycle. It overflows as a counter, so moments are not compared with the operators `<` and `>` but measured with the function [`elapsed`](#r23). `Cycle.Delta` (`time`) is the time between the beginnings of the current and the previous cycle, zero in the first cycle. `Cycle.Count` (`uint`) is 1 in the first cycle and overflows after 2^32 cycles. `Cycle.First` (`bool`) is the same as [`firstCycle()`](#r10). The initialization after each start clears both `Delta` and `Count`, so in `[Startup]` they are zero. `Delta`, `Count` and `First` require a project with a root `program` (TK2110), `Now` may be used in a library too. The values are read-only and are not compile-time constants. An own declaration named `Cycle` takes precedence.

**Implementation.** `Now` is a direct read of `%SL52` without a variable. The variables for `Delta` and `Count` arise only when they are read and are computed at the beginning of `P 0`.

[Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Cycle.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests](../../tests/Takt.Tests/CodeGen/CycleClockTests.cs) · [run-time sample](../../tests/verify/CycleTime.takt) and [scenario](../../tests/Integration/test_cycletime.py), 43/43 in the F2 and K simulators

<a id="r23"></a>

### R23 – `elapsed` – time since a given moment

**Implemented scope.** `elapsed(start)` without state, stopping at `2147483647ms`.

**Difficulty:** 1 · **Usefulness:** 5 · **Priority:** P1

**Reason:** To measure from a moment that the program stored itself, without handling an overflow.

```csharp
time requested;

void Takt()
{
    if (rising(send)) { requested = Cycle.Now; }
    timedOut = waiting && elapsed(requested) >= 4s;
}
```

**Supported behaviour.** `elapsed(start)` returns the `time` from a value read earlier from `Cycle.Now`. It has no hidden state, `start` is an ordinary variable. A distance shorter than 2^31 ms (about 24.8 days) comes out exactly even over an overflow of the counter. From 2^31 to 2^32-1 ms it stays at `2147483647ms`, the same holds for a `start` "in the future". A longer distance cannot be distinguished from a short one without state: after 2^32 ms it starts from zero again. If the time is to stay stopped for any length, [`duration`](#r04) belongs here. A retentive `start` has no relation to the new course of the counter after a restart.

**Implementation.** The unsigned difference `%SL52 - start` limited by the instruction `MIN` to `2147483647`.

[Binding](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Cycle.cs) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.Reactive.cs) · [Tests](../../tests/Takt.Tests/CodeGen/CycleClockTests.cs) · [run-time sample](../../tests/verify/CycleTime.takt) and [scenario](../../tests/Integration/test_cycletime.py), 43/43 in the F2 and K simulators
