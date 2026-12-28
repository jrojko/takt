# Events and communication between components

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Construct | State | Implemented | Remaining |
|---|---|---|---|---|
| [E01](#e01) | `on` – unified syntax of event handling | Implemented |  | Deferred: `on` inside a `type` and the event sources [E07](#e07) and [E08](#e08). |
| [E02](#e02) | `event`, `emit` – synchronous user events | Implemented |  | The bindings have the scope of E04. |
| [E03](#e03) | Events with parameters | Implemented |  | A possible extension with `ref` and `out`. |
| [E04](#e04) | Static bindings and explicit order of handlers | Implemented |  | Rejected: an explicit list `=>`. Deferred: emitters with `[IecExport]` and `on` inside a `type`. |
| [E05](#e05) | Consumable events – `event bool` | Implemented |  | — |
| [E06](#e06) | Events in interfaces | Implemented |  | — |
| [E07](#e07) | `post` – deferred events | Deferred |  | `post` – deferred events. |
| [E08](#e08) | Filter / transformation chains | Deferred |  | Filter / transformation chains. |
| [E09](#e09) | Analysis and visualization of the event graph | Implemented |  | — |

Components communicate through ports, explicit calls of methods, references and interfaces with methods. The semantic analysis makes a call graph to detect recursion and to check the depth on the target platform.

Sources: [analysis of the call graph](../../src/Takt.Compiler/Analysis/CallGraph.cs) and [interfaces in the language reference](../../../docs-web/src/content/docs/reference/rozhrani.md).

## Confirmed choices of block 3

Smaller choices for E04, E06 and E01. The essential choices (bindings through references, the notation `=>`, `[IecExport]`, `on` inside a `type`) are recorded in [D-059](../design-decisions.md#d-059-static-event-bindings-through-references-and-interfaces).

| # | Question | Decision |
|---|---|---|
| 1 | Diagnostics | Only errors of the implementation of an interface have the new codes TK2101 and TK2102. A wrong path of a handler, also with an index outside the bound array `ref T[]`, is reported by TK2050 |
| 2 | Contents of an interface | An interface may contain only events. The same name for a method and an event is rejected |
| 3 | Names of parameters | They may differ in the implementation. Named arguments of `emit` follow the names in the component |
| 4 | One event for two interfaces | Allowed, unlike a method, for which the xPRO target does not allow it |
| 5 | Attributes on events of an interface | TK5002, the same as for other events |
| 6 | Dependency graph | An event of an interface is in it only as a declaration; handlers belong to concrete instances |

## Proposals E

Some examples in this part keep the original proposed syntax. The supported notation and scope are in the implementation overview above.

<a id="e01"></a>

### E01 – `on` – unified syntax of event handling

**Implemented scope.** `on rising`, `on falling`, `on changed`, `on after`, `on every` and `on repeat` over an event in methods. The root program has life-cycle blocks and `on path.Event` with a static binding ([E04](#e04), [E06](#e06)).

**Supported notation.** `on rising(button) Toggle();` evaluates the detector when the statement is reached and executes the body when the value is `true`. The same rule holds for `falling`, `changed`, `after`, `every` and `repeat` over an event source ([R14](cycle-and-reactivity.md#r14)). The blocks `on startup { … }`, `on cycleStart { … }` and `on cycleEnd { … }` belong among the members of the root program and use the same phases as the corresponding attributes. Each phase accepts a single block or marked method.

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** to unify reactions to time, changes of values and events of other components. To make the separation of continuous control from reactions to concrete facts clearer.

```csharp
void Takt()
{
    on rising(button) Toggle();
    on after(button, 800ms) emit LongPress();
    on every(5s) Refresh();
}

// Declaration in the root program
on alarm.Activated
    SwitchOff();
```

**Scope at closing.** A handler of a component event is written only among the members of the root program. `on` inside a `type` is deferred. The event sources from [E07](#e07) and [E08](#e08) are deferred too.

**Implementation.** In the body of a method the timed or sampling trigger is bound directly to the corresponding built-in detector. The IR uses a conditional jump as for `if`. At the level of members, `on` is bound either to a phase of the life cycle ([R09](cycle-and-reactivity.md#r09), [R11](cycle-and-reactivity.md#r11)) or to a concrete instance of the emitter ([E04](#e04)). The hidden state of detectors has the scope described in the [model of implicit state](cycle-and-reactivity.md#implicitni-stav). The header accepts only a call of a trigger, without the modifiers `triggered`, `until` and `while`; a modified event can be written as the condition of an `if` ([R17](cycle-and-reactivity.md#r17)–[R19](cycle-and-reactivity.md#r19)).

[Grammar](../../Takt.g4#L227) · [Binding of the trigger](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Statements.cs#L112) · [IR of a conditional statement](../../src/Takt.Compiler/IR/FunctionLowering.cs#L189) · [Test of detectors and limits](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L1057)

<a id="e02"></a>

### E02 – `event`, `emit` – synchronous user events

**Difficulty:** 3 · **Usefulness:** 5

**Reason:** components can announce changes or significant moments without knowing their subscribers. The parent object ensures their cooperation by composition instead of inheritance or bidirectional dependencies.

```csharp
type Light
{
    bool relay;
    event SwitchedOff;

    void SwitchOff()
    {
        if (!relay) return;
        relay = false;
        emit SwitchedOff();
    }
}
```

**Supported behaviour.** `event Changed;`, `event void Changed;` and `event Changed();` declare a parameterless event with the same meaning. An event can be declared in a component or in a program. The statement `emit Changed();` may raise only an event of the current instance. Connected handlers run synchronously before the emitting method continues. The static connection of handlers follows [E04](#e04).

**Implementation.** The binding makes a symbol with a signature. The IR evaluates the arguments and then inserts conditional calls of handlers. Without subscribers it leaves out the whole selection and the calls of handlers, and keeps the evaluation of arguments.

[Grammar of the declaration](../../Takt.g4#L93) · [Binding of events](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Events.cs#L11) · [IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L380) · [Test of an event without a subscriber](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L998)

<a id="e03"></a>

### E03 – Events with parameters

**Difficulty:** 2–3 · **Usefulness:** 5

**Reason:** to pass context without shared helper variables and without having to read the state of the emitting object again.

```csharp
event TemperatureChanged(real oldValue, real newValue);

emit TemperatureChanged(previous, temperature);

on sensor.TemperatureChanged(real oldValue, real newValue)
    Record(oldValue, newValue);
```

**Supported behaviour.** The declaration and the handler have only typed by-value parameters without default values. Their number and types must match, the names in the handler can be different. In `emit` named arguments `name: expression` can be used by the names in the declaration of the event. After the first named argument the following ones must be named too. The types of parameters have the same limits as by-value parameters of ordinary methods.

**Implementation.** The IR captures the values once in the order they are written and passes them to each handler in the order of the parameters. The values thus survive a change of the source variable in one of the handlers.

[Binding of the signature and arguments](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Events.cs#L11) · [Binding of names](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Expressions.cs#L2111) · [Capture of values in the IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L511) · [Test of equal values for two handlers](../../tests/Takt.Tests/CodeGen/CodeGenTests.cs#L950)

<a id="e04"></a>

### E04 – Static bindings and explicit order of handlers

**Implemented scope.** `on path.Event` in the root program; the path goes through owned members, `ref` members and array elements with constant indexes. The order is given by the order in which the `on` blocks are written.

**Supported notation.** `on alarm.Activated { SwitchOff(); }`, `on rack.alarm.Activated SwitchOff();`, `on racks[2].alarms[0].Activated SwitchOff();` or `on panel.alarm.Activated SwitchOff();`, where `alarm` is a `ref` member, adds a handler among the members of the root program. The path starts with a data member of the root program and goes through owned members, `ref` members (also a `ref` to an interface and arrays of references) and array elements with constant indexes. The ordinary rules for arrays of components apply, that is one dimension indexed from zero. The path may end with a whole array; that is the [group subscription A17](group-operations-and-aggregation.md#a17). The emitter must be a component without `[IecExport]`.

**Static binding.** Every `ref` member is bound exactly once in the static initializer of its instance with constant indexes (TK3001, TK3002) and cannot be rebound at run time (TK3014 and errors of copying components). The compiler therefore replaces every path at compile time with a path to an owned instance. It goes through the whole chain of references and evaluates a binding declared inside a component relative to its parent instance, also in the single elements of an array of instances. An index beyond the length of the bound array of references (`ref T[]`) is reported by TK2050. Local `ref` variables and parameters cannot be a source, and it is not possible to subscribe to all implementations of an interface.

**Order.** The compiler inserts static calls of handlers in the shared method of the emitter, guarded by a comparison of the address of the current instance with the address of the target instance. Handlers of the same instance are called in the order they are written, however the path is written (directly, through different references or different constant indexes). For `event bool` the first result `true` ends the further calls. The call analysis considers all possible targets of the given `emit` and can reject also a cycle that the selection of instances at run time would break.

**Costs.** A binding through a reference or an interface adds no code, data or stack compared with an owned path: for the sample [Events](../../tests/verify/Events.takt) the generated `.mos` for F2 and K, apart from comments and names of handlers, is identical with the variant with owned paths (compared on 30 November 2026). `emit` itself still costs six instructions for each handler of an `event void` without parameters.

**Rejected and deferred.** The explicit list `a.Ev => b.M(), c.N();` is rejected: the `on` blocks already determine the order and a list would need further rules for parameters, `event bool` and the combination with `on`. Emitters with `[IecExport]` are deferred (instances made in ST have no path in Takt and the call depth from ST is not known), and so are `on` handlers inside a `type`.

[Binding of handlers](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Events.cs) · [Comparison of addresses and calls in the IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L458) · [Tests of static paths](../../tests/Takt.Tests/CodeGen/StaticEventSourceTests.cs) · [Run-time test](../../tests/Integration/test_events.py)

**Difficulty:** 3–4 · **Usefulness:** 5

**Reason:** to allow any connection of component instances and at the same time guarantee that the order of reactions is clear from the source code. Essential mainly for consumable events.

<a id="e05"></a>

### E05 – Consumable events – `event bool`

**Difficulty:** 2 after E02–E04 · **Usefulness:** 5

**Reason:** a handler can take over an event and stop its further propagation. This allows priority processing of a button, overriding the default behaviour of a component or refusing a request without virtual methods.

```csharp
event bool ButtonPressed;

void Takt()
{
    on rising(button)
    {
        if (!emit ButtonPressed())
            Toggle();
    }
}
```

```csharp
on button.Pressed { return alarm.HandleButton(); }
on button.Pressed { return warning.HandleButton(); }
on button.Pressed { return light.HandleButton(); }
```

A handler declared with `on` takes the return type of the event. A handler of `event bool` returns a `bool`. `emit` can be used as an expression or as a separate statement that discards the result. In both cases the arguments are evaluated once in the order they are written, even if the event has no subscriber. The handlers get the same captured values.

| Type of the event | Return of the handler | Propagation | Result without handlers or after all `false` |
|---|---|---|---|
| `event void` | `void` | All in the given order | No result |
| `event bool` | `bool` | The first `true` ends the propagation | `false` |

`true` generally means "handled / consumed", not automatically "allowed". By the contract of the concrete event the emitter can do a default action if nobody consumed the event. Handlers that returned `false` may already have had side effects; there is no rollback.

The static analysis counts all potential handlers in the check of recursion and call depth. [Binding of events](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Events.cs) · [Conversion to IR](../../src/Takt.Compiler/IR/FunctionLowering.cs#L458) · [Targeted tests](../../tests/Takt.Tests/CodeGen/ConsumableEventTests.cs)

**Limits:** do not use consumable events for announcements that all relevant components must receive (such as fire or an emergency state). Critical blocking of outputs must also be ensured by continuous evaluation of safety conditions and by corresponding independent protective elements. The type distinction `void`/`bool` alone is not a safety guarantee.

<a id="e06"></a>

### E06 – Events in interfaces

**Implemented scope.** `event` and `event bool` with parameters in an interface, a check of the implementation and handling through a `ref` to an interface with an instance known at compile time.

**Difficulty:** 3–4 · **Usefulness:** 4

**Reason:** to bind components to an abstract contract independent of the concrete type of device.

```csharp
interface IMotionDetector
{
    event MotionDetected;
    event MotionEnded;
    bool IsActive();
}

program House
{
    PirSensor pir;
    Room room = { detector = &pir };      // ref IMotionDetector detector;

    on room.detector.MotionDetected LightsOn();
}
```

**Supported behaviour.** An interface declares an `event` or `event bool` with by-value parameters without default values, together with methods or alone. The names of methods and events must not repeat in an interface. The implementing `type` must declare each event itself (TK2101) with the same type of the result and the same types of parameters (TK2102); the names of parameters can be different, and named arguments of `emit` follow the names in the declaration of the component. One event may fulfil the contract of two interfaces. Still only the component may `emit` in its method; through a reference to an interface an event can be neither raised nor read.

An `on` handler through a `ref` to an interface is connected to the concrete bound instance by the [static binding E04](#e04). Two references of the same interface type can point to instances of different types, and each handler belongs to its own. The types of the parameters of the handler follow the event.

**Implementation.** An event has no slot in the run-time reference to an interface: the reference still contains the address of the object and the numbers of the labels of methods (for an interface with events only, just the address). No dynamic dispatch or list of subscribers arises at run time. The dependency graph gives the event at the interface as a declaration and the handlers at concrete instances.

[Check of the implementation](../../src/Takt.Compiler/Binding/SemanticAnalyzer.Declarations.cs) · [Tests](../../tests/Takt.Tests/CodeGen/StaticEventSourceTests.cs) · [Sample](../../tests/verify/Events.takt)

<a id="e07"></a>

### E07 – `post` – deferred events

**Difficulty:** 4 · **Usefulness:** 4

**Reason:** to separate the immediate reaction from processing of changes at the end of the cycle, for example publishing the resulting state to an external system.

```csharp
emit StateChanged(state);       // immediate reaction
post StatePublished(state);    // deferred notification
```

**Implementation:** first choose the exact delivery policy. The recommended first variant for state notifications is a static pending flag and the last value snapshot for each event/instance; several `post` in one cycle merge to the last value. At the end of the cycle (R09) they are processed in a defined order. To deliver all single events a separate queue with a fixed limit and defined behaviour on overflow is needed. A `post` to the dispatch phase in progress is deferred to the next cycle, so that no unlimited recursion or loop arises. In the first version only `event void`; the synchronous result of a consumable event cannot be returned from a deferred handler.

<a id="e08"></a>

### E08 – Filter / transformation chains

**Difficulty:** 2–3 after E04 · **Usefulness:** 3

**Reason:** to compose a result from several independent transformation components, for example calibration and correction of a measurement.

```csharp
// Experimental syntax; not an ordinary notification
pipeline real CorrectTemperature(real value);

sensor.CorrectTemperature => calibration.Apply(),
                             compensation.Apply(),
                             limits.Clamp();
```

**Implementation:** a type-checked chain `T → T`, where the return of one handler is the argument of the next. Without handlers the original value is returned. Generate successive calls with a temporary value. The notation `event real CorrectTemperature(real value)` was originally discussed too; it is recommended to separate a pipeline from an event explicitly, because the return type alone does not determine how to aggregate results. Defer until a practical need is proven.

<a id="e09"></a>

### E09 – Analysis and visualization of the event graph

**Difficulty:** 3 · **Usefulness:** 5

**Supported behaviour.** The compiler connects every `emit` with the concrete event of an instance. Edges lead from the event to the actual handlers and together with the call edges determine synchronous cycles. For the entries of the program the compiler computes the longest known path in target frames. The cycle given below is rejected if both methods `Update()` synchronously raise the corresponding `Changed`.

[Building the graph](../../src/Takt.Compiler/Analysis/DependencyBuilder.cs) · [Cycles and depth](../../src/Takt.Compiler/Analysis/DependencyAnalysis.cs) · [Regression tests](../../tests/Takt.Tests/Semantics/DependencyGraphTests.cs)

**Reason:** to prevent endless synchronous propagation, to give an overview of dependencies, of the order of handlers and of the impact of changes of bindings.

```csharp
on a.Changed b.Update();
on b.Changed a.Update();
```

**Use.** The command **Takt: Show Dependency Graph** opens the graph in VS Code. The Check and Build tasks update the analysis and the related diagnostics. Opaque calls to ST have their incompleteness marked explicitly in the graph. [JSON contract and state of the stages](E09-vscode-dependency-graph.md#15-implementation)

## Integrated example – a light and a room

The following sample combines proposed time literals, constants, static events and a group call of methods. The `on` handler inside `type Room` is [deferred](#e04); today it is written in the root program. It keeps the requirement that the main light switches immediately on a press, and that a long press turns off the other lights only if this press turned the main light off and it stays off.

```csharp
type Light
{
    ref bool button;
    ref bool relay;

    const time LongPressTime = 800ms;

    event StateChanged(bool state);
    event LongPressOff;

    bool switchedOffByButton;

    bool IsOn => relay;

    void SetState(bool state)
    {
        if (relay == state) return;
        relay = state;
        emit StateChanged(state);
    }

    void SwitchOff() { SetState(false); }
    void Toggle() { SetState(!relay); }

    void Takt()
    {
        on rising(button)
        {
            switchedOffByButton = relay;
            Toggle();
        }

        on after(button, LongPressTime)
        {
            if (switchedOffByButton && !relay)
                emit LongPressOff();
        }

        on falling(button)
            switchedOffByButton = false;
    }
}

type Room
{
    Light mainLight;
    Light[3] otherLights;

    on mainLight.LongPressOff
    {
        foreach (light in otherLights)
            light.SwitchOff();
    }

    void Takt()
    {
        mainLight.Takt();
        foreach (light in otherLights)
            light.Takt();
    }
}
```

It is an isolated example of language constructs, not a final implementation of lights. It does not handle external writes to the relay, debouncing, simultaneous commands from the web or alarm, or a collision with another action in the same cycle; to capture exactly whether the main light stayed off without interruption, intermediate switching on would have to be tracked too. When the first sample already sees the button pressed, no fictitious edge is generated, by the proposal R02.

An example of a consumable event for overriding the behaviour of a button:

```csharp
event bool ButtonPressed;

void HandlePhysicalButton()
{
    if (!emit ButtonPressed())
        Toggle();
}
```

At the level of the room a priority handler can be connected that returns `true` only when it took over the action; otherwise the light does its own default behaviour.
