# Native processes of a program

Details to the [item L05 – `program`](basics.md#l05).

Takt allows the native processes of a Tecomat Foxtrot PLC to be used directly from the methods of a program. An application does not have to limit itself to a single method executed in every cycle. The parts of the logic can be divided by their purpose: regular control, initialization after a restart, less frequent computations, conditionally activated tasks or final synchronization.

An attribute assigns a method to a process. The name of the method stays free and can describe its real purpose. The native scheduler of the PLC does the execution, not a scheduler implemented in Takt. The programmer does not have to make helper timers for the fixed timed processes, or know the numbers of dynamically assigned processes and the addresses of their activation bits.

## Root program and shared state

A project can declare at most one root `program`. Its methods and native processes share a single set of static members. Each process therefore works with the same component instances and the same variables; it does not make its own copy of the program.

```takt
program
{
    int cycleCount;
    int restartCount;

    void Takt()
    {
        cycleCount = cycleCount + 1;
    }

    [ColdRestart]
    void Initialize()
    {
        cycleCount = 0;
        restartCount = restartCount + 1;
    }
}
```

The methods `Takt()` and `Initialize()` are assigned to different native processes but work with the same static state. The variable `restartCount` here only illustrates shared state; the example does not assume that the value is kept over a cold restart.

In a real application the static members can represent a whole tree of components, for example a house, its floors, controllers, a weather station and communication interfaces. The root program then determines when their methods are to be executed, while the application logic itself stays inside the components.

The declaration of a `program` is optional. A project without a root has no entry points of native processes of its own and can export components as IEC function blocks. Takt can thus also be used in a project whose execution is still controlled by existing IEC programs.

## Entry points

A process attribute belongs on a parameterless `void` method of the root program. The method can also be called directly. For each fixed process the methods are executed in the order of declaration. One method can have several different fixed attributes, the same attribute must not repeat. `[Task]` is not combined with other process attributes.

| Attribute | Process | Execution |
| --- | --- | --- |
| `[Cycle]` | P0 | Every cycle |
| `[Phase1]` to `[Phase4]` | P1–P4 | The corresponding cycle of four |
| `[Every400ms]` | P5 | Every 400 ms |
| `[Every3200ms]` | P6 | Every 3.2 s |
| `[Every25600ms]` | P7 | Every 25.6 s |
| `[Every204800ms]` | P8 | Every 204.8 s |
| `[Every1638400ms]` | P9 | Every 1638.4 s |
| `[Task]` | P10–P40 | A task activated by a system bit |
| `[WarmRestart]` | P62 | Warm restart |
| `[ColdRestart]` | P63 | Cold restart |
| `[EndCycle]` | P64 | End of the cycle |

The compiler checks that the process is available on the chosen target. Timed processes have a fixed period given by the native scheduling of the PLC. The interrupt processes P41–P48 are not available in Takt.

A process attribute does not change the ordinary semantics of calling a method. For example a direct call of `Initialize()` executes its body at once in the context of the calling process; it does not cause a PLC restart. The attribute only registers the method also for automatic execution in the corresponding process.

### Main cycle and the implicit method `Takt()`

The simplest application needs no process attributes:

```takt
program
{
    House house;

    void Takt()
    {
        house.Takt();
    }
}
```

Without an explicit `[Cycle]` method, the parameterless method `void Takt()` without a process attribute is assigned to P0. It represents one beat (takt) of the application – one step of control executed in every PLC cycle.

If the main cycle needs to be divided into several parts, explicit attributes can be used:

```takt
program
{
    House house;
    HomeAssistant ha;

    [Cycle]
    void ReadCommands()
    {
        ha.ReadCommands();
    }

    [Cycle]
    void ControlHouse()
    {
        house.Takt();
    }
}
```

Both methods are executed in P0 in the order of declaration. The names of the methods express their responsibility, not the way they are scheduled.

If there is an explicit `[Cycle]`, an unannotated method `Takt()` is not added to P0 implicitly. If the method `Takt()` is marked with a process attribute, this assignment applies. Inside a `type`, `Takt()` is also called explicitly like any other method.

A project can have a program made only of non-cyclic entries; the main cyclic method is not required.

### Initialization and restart

The attributes `[ColdRestart]` and `[WarmRestart]` allow the initialization logic to be separated from regular control. Initialization then does not have to be part of the main method or use the first-cycle flag.

One method can serve both kinds of restart:

```takt
program
{
    House house;

    [ColdRestart]
    [WarmRestart]
    void Initialize()
    {
        house.Restart();
    }

    void Takt()
    {
        house.Takt();
    }
}
```

If an application needs different operations at a cold and a warm restart, it can declare a separate method for each process. The two attributes mark different restart entries, not two consecutive steps of one restart.

The initialization of static state uses the existing process P58. Application restart methods belong to P62 and P63; their job is to initialize the application logic over the static state. The initialization before P63 is also verified on a real CP1001L. The extent of verification of the warm restart is given at the end of the chapter.
Note: P58 is an internal system process that the Takt compiler uses to initialize static state. It is not available to user code and has no corresponding process attribute.

### Phase processes – spreading the load

The processes P1–P4 allow less urgent computations to be divided among four consecutive PLC cycles. Each of them is executed in the corresponding cycle of four.

```takt
program
{
    House house;

    void Takt()
    {
        house.Takt();
    }

    [Phase1]
    void UpdateGroundFloor()
    {
        house.UpdateGroundFloor();
    }

    [Phase2]
    void UpdateFirstFloor()
    {
        house.UpdateFirstFloor();
    }

    [Phase3]
    void UpdateSecondFloor()
    {
        house.UpdateSecondFloor();
    }

    [Phase4]
    void UpdateStatistics()
    {
        house.UpdateStatistics();
    }
}
```

The example shows how to spread auxiliary computations over several cycles instead of doing them all at once in P0. Suitable are, for example, computations of statistics, aggregation of values or updates of derived data needed less often. Time-critical control stays in the main cycle.

Phase processes are not timers: the actual time between two executions of the same phase depends on the length of the PLC cycles. Their purpose is to spread the computing load, not to reach a fixed time period.

### Timed processes – less frequent operations

For activities that make no sense in every cycle the fixed timed processes P5–P9 can be used.

```takt
program
{
    House house;
    Davis weather;

    void Takt()
    {
        house.Takt();
        weather.Takt();
    }

    [Every400ms]
    void UpdateMeasurements()
    {
        house.UpdateMeasurements();
    }

    [Every3200ms]
    void UpdateStatistics()
    {
        house.UpdateStatistics();
    }
}
```

In this way, for example, the ordinary handling of communication can be separated from slower processing of the data obtained. The communication state machine can stay in P0 while statistics and other derived quantities are updated less often.

The names of the attributes deliberately match the concrete native periods. It is not a general time scheduler that accepts any time. If another period or more precise timing is required, the application must use a corresponding timing mechanism.

### Beginning and end of the cycle

The existing handlers `[CycleStart]` and `[CycleEnd]` belong before and after the cyclic methods in P0. The attribute `[EndCycle]`, by contrast, belongs to the separate native process P64.

| Attribute | Role |
| --- | --- |
| `[CycleStart]` | Preparation before the cyclic methods of Takt |
| `[Cycle]` / implicit `Takt()` | The cyclic logic itself |
| `[CycleEnd]` | Completion of the cyclic part of Takt in P0 |
| `[EndCycle]` | Separate final handler in P64 |

The difference matters mainly when the application also uses phase, timed or dynamically activated processes. The end of the cyclic methods of Takt does not have to mean the end of the whole PLC cycle yet.

For example, external requests can be taken over in `[CycleStart]`, the main application logic can run in `Takt()` and the resulting application state can be published in `[EndCycle]`:

```takt
program
{
    House house;
    HomeAssistant ha;

    [CycleStart]
    void ReadCommands()
    {
        ha.ReadCommands();
    }

    void Takt()
    {
        house.Takt();
    }

    [EndCycle]
    void PublishState()
    {
        ha.PublishChanges();
    }
}
```

This pattern is suitable, for example, for integration with a superior system. It does not require all components to handle the publishing of their state in the main cycle separately. The communication operations themselves however must respect the time budget of the PLC; P64 is not an environment for parallel or blocking work.

A simplified scheme of the life cycle (without details of the internal scheduling of the PLC and separate IEC entries):

```text
Initialization of static state (P58)
Restart entry (P62 or P63 by the kind of restart)

Repeated PLC cycle:
    P0
        [CycleStart]
        [Cycle] / implicit Takt()
        [CycleEnd]
        (possible IEC calls – see Coexistence with IEC)

    Other natively scheduled processes by their activation:
        P1–P4   phase
        P5–P9   timed
        P10–P40 dynamically activated

    P64 – [EndCycle]
```

The scheme shows the structure of an application, not a complete specification of the order of all Mosaic entries. In particular, Takt does not have to determine the order relative to a separate IEC P0 entry.

## Tasks

Fixed processes have a given way of scheduling. Tasks marked with the attribute `[Task]`, by contrast, can be enabled and disabled dynamically from application code.

The compiler assigns free numbers to `[Task]` in the order of declarations and leaves out processes occupied by known IEC code. The process is visible in the compiler output. Every name of a task must be unambiguous.

The programmer works with the symbolic name of the task derived from the name of the method. The number of the native process is an implementation detail and can change, for example after a change of the order of declarations or of the processes occupied by IEC code.

### The global symbol `Tasks`

`Tasks` is a reserved global name available inside a `type` too. Every method marked `[Task]` has the following members under its name:

| Operation | Meaning |
| --- | --- |
| `Tasks.Refresh.Enable()` | Enables the execution of the task |
| `Tasks.Refresh.Disable()` | Disables the execution of the task |
| `Tasks.Refresh.Enabled` | Returns the current value of the activation bit |

`Enable()` and `Disable()` change the activation bit directly. `Enabled` is a read-only logical value. A task cannot be passed as a value or a reference. `Tasks` is not an ordinary object whose instance would have to be made; it serves as a common symbolic access to the control of native processes.

It is important to distinguish a direct call of the method from the activation of the task:

```takt
Refresh();                 // Immediate synchronous call of the method
Tasks.Refresh.Enable();    // Enables the native process
```

An activation affects the plan of the next cycle. The task stays enabled until it is deactivated. A deactivation lets a running entry finish. It is not an interrupt, a start of a new thread or a placing of a single call in a queue. Enabling a task that is already enabled just leaves its activation bit set.

`Enabled` therefore does not say whether the method is being executed or was completed. It expresses the value of the bit that determines that it is enabled. A restart clears the bits by the behaviour of the PLC; enabling them again, if needed, is the responsibility of the application.

### One-time task

A separate mechanism of one-time tasks is not needed. A task can deactivate itself after doing its work:

```takt
program
{
    int refreshCount;

    [Cycle]
    void Control()
    {
        if (refreshCount == 0 && !Tasks.Refresh.Enabled)
            Tasks.Refresh.Enable();
    }

    [Task]
    void Refresh()
    {
        refreshCount = refreshCount + 1;
        Tasks.Refresh.Disable();
    }
}
```

The method `Control()` enables a task that is executed in the next cycle, changes the common state and deactivates itself. It will not be scheduled in further cycles until the application enables it again. In this example the counter prevents repeated enabling after the completion.

A similar pattern can be used for recomputing derived data or for one-time processing of a configuration change. If several requests that arose before the execution of the task need to be recorded, the application must keep track of them separately: the activation bit itself is neither a counter nor a queue of requests.

### A task active for several cycles

Tasks are also suitable for state machines that are to work only when their activity is needed. For example the handling of diagnostics can be enabled on request and disabled after completion:

```takt
program
{
    Diagnostics diagnostics;

    void Takt()
    {
        if (diagnostics.Requested)
            Tasks.Diagnose.Enable();
    }

    [Task]
    void Diagnose()
    {
        diagnostics.Takt();

        if (diagnostics.Finished)
            Tasks.Diagnose.Disable();
    }
}
```

In this illustrative example the component `Diagnostics` manages its own life cycle of the request `Requested` and the flag `Finished`. In particular it must remove the request after processing, otherwise the main cycle would enable the task again.

The task executes one step of the state machine in every cycle in which the native scheduler includes it. After deactivation it is no longer called. This can be useful, for example, for service diagnostics, gradual initialization of devices or another activity needed temporarily. It is not a substitute for dividing a blocking operation that is too long into short steps.

### Activation from a component

`Tasks` is available in the whole project. A component therefore does not have to pass a request up to the root program only so that it enables the corresponding task.

```takt
type House
{
    void RequestDiagnostics()
    {
        Tasks.Diagnose.Enable();
    }
}

program
{
    House house;
    Diagnostics diagnostics;

    [Task]
    void Diagnose()
    {
        diagnostics.Takt();

        if (diagnostics.Finished)
            Tasks.Diagnose.Disable();
    }
}
```

A method of a component can enable a task without knowing the number of the process and its system bit. At the same time however a static dependency on a concrete application arises: a task `Diagnose` must exist in it. A separately compiled library must have all used task names resolved at compile time.

For reusable library components it is therefore suitable to consider the opposite model too, in which the component only provides an application state or a request and the decision to activate the task stays in the root program. It is an architectural choice of the application, not a limit of the availability of the symbol `Tasks` inside a `type`.

### Native implementation of activation bits

For process number `p` the system byte is `24 + (p - 1) / 8` and the bit `(p - 1) % 8`, where the division is integer.

| Process | Activation bit |
| --- | --- |
| P10 | `%S25.1` |
| P17 | `%S26.0` |
| P40 | `%S28.7` |

This mapping is important for the implementation of the compiler and for diagnostics. Ordinary Takt code uses only symbolic control through `Tasks`. The compiler changes the corresponding bit directly, without the need to implement a scheduler of its own.

## Example of organizing an application

The following example combines several mechanisms in one program. The names of the components and their methods are illustrative and represent an application interface, not a part of the standard library of Takt.

```takt
program
{
    House house;
    Davis weather;
    HomeAssistant ha;
    Diagnostics diagnostics;

    [ColdRestart]
    [WarmRestart]
    void Initialize()
    {
        house.Restart();
    }

    [CycleStart]
    void ReadCommands()
    {
        ha.ReadCommands();
    }

    void Takt()
    {
        house.Takt();
        weather.Takt();
    }

    [Phase1]
    void UpdateGroundFloor()
    {
        house.UpdateGroundFloor();
    }

    [Phase2]
    void UpdateFirstFloor()
    {
        house.UpdateFirstFloor();
    }

    [Every400ms]
    void UpdateMeasurements()
    {
        house.UpdateMeasurements();
    }

    [Task]
    void Diagnose()
    {
        diagnostics.Takt();

        if (diagnostics.Finished)
            Tasks.Diagnose.Disable();
    }

    [EndCycle]
    void PublishState()
    {
        ha.PublishChanges();
    }
}
```

The main advantage is the separation of scheduling from the implementation of components. Initialization, regular control, the spreading of auxiliary computations, less frequent data processing and the publishing of results are visible in one place. The separate diagnostics can be enabled at any time through `Tasks.Diagnose.Enable()`.

All methods work with a single set of instances. There is not, for example, one instance of the house for the main cycle and another for a timed process. Process attributes add ways of execution, not another object model.

## Coexistence with IEC

Native processes are a shared resource of the target PLC. In a hybrid project existing IEC programs may already use some of them. When it assigns processes, the Takt compiler therefore takes the known IEC configuration into account.

The occupation comes from the pair of declarations `TASK ... (Number := n)` and `PROGRAM ... WITH ...` in the project ST sources and in the found `.mcf` file of the Mosaic project. A number not assigned to any IEC program stays free. During a compilation from Mosaic the configuration of the open project is searched. In a separate compilation the setting `mosaicProject` can give the path.

The compiler rejects a collision of a fixed process other than P0. For dynamically activated tasks it chooses free numbers and leaves out processes occupied by known IEC code.

In P0 it calls the existing list `iecPrograms` after the cyclic methods of Takt. This list does not determine the order relative to a possible separate P0 entry from the Mosaic configuration. The order of explicitly called IEC programs must therefore be distinguished from the order of separately configured Mosaic entries.

### Compilation to xPRO

The build uses the xPRO blocks `P n` … `E n` without a change of `.mcf`. The compiler thus registers native entries directly at the level of the target code, similarly to the original implementation of the main cycle.

```text
Methods of the root program
            |
     Process attributes
            |
      Takt compiler
            |
   Native xPRO blocks P n … E n
            |
     Foxtrot scheduler
```

The file `.mcf` serves to find the occupied processes, it is not a target of the generation. It is not necessary to make a separate instance of an IEC program for each entry or to introduce a scheduling layer inside P0. The PLC executes the single processes and all Takt entries use the common static state of the root program.

## Verification

The following table gives the run-time checks of the targeted scenario that were really made, not just the behaviour expected by the specification.

| Target | Run of the targeted scenario |
| --- | --- |
| F2 | 17 checks. P1–P5 and P64, cold and warm restart with initialization, Takt and ST in P0, activation of two tasks, repeated activation and clearing of activation bits after a restart. |
| K | 13 checks. P1–P5 and P64, cold restart with initialization, Takt and ST in P0 and activation of two tasks including the independence of neighbouring bits. |
| Real CP1001L, HW 2.8, SW B.4 | 13 checks on 3 December 2026. The same scenario as on K including initialization before P63 and the order Takt → ST → P64. The PLC ended in RUN without the error flags ERH and ERS. |

Targeted compilation tests cover P6–P9 and the emission of P62 for K. A run of these timed processes and a warm restart on K and L wait for verification. A compilation test confirms the generation of code, not the actual timing of a process on a concrete PLC.

The verified sequence Takt → ST → P64 on CP1001L applies to the given scenario; by itself it does not guarantee the order relative to every separately configured IEC P0 entry.

- [Verification program](../../tests/verify/NativeProcesses.takt)
- [Simulator scenario](../../tests/Integration/test_nativeprocesses.py)

## Summary

Process attributes allow the whole life cycle of an application to be described directly in the root program, without introducing a new kind of program or a scheduler of its own. For an ordinary application the method `Takt()` is enough. Restart, phase, timed and final methods and separately activated tasks can be added as needed.

The application logic stays in ordinary methods and components of Takt. Foxtrot does the scheduling and the compiler only makes the corresponding native entries. Thanks to the global symbol `Tasks`, user processes can be controlled readably and without manual addressing of system registers.
