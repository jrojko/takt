---
title: Process attributes
slug: procesni-atributy
description: Foxtrot entry points, spreading work over cycles, initialization and controlling tasks through Tasks.
sidebar: { order: 60 }
grammars: [attributes, attribute, programDecl, lifecycleHandler]
diagnostics: [TK2111, TK3014, TK4028, TK5002, TK5007]
related: [cyklus-for, prvni-projekt, konfigurace-programu, cyklus-a-reaktivita, spoluprace-s-iec, platformy-plc, atributy-taktu]
implementation: [implementace-procesu]
sources: [TaktCompiler/Takt.ebnf, TaktCompiler/docs/language-constructs/L05-program-processes.md, TaktCompiler/src/Takt.Compiler/ProgramProcesses.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Processes.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.cs]
---

A process attribute says **when Foxtrot is to call a method of the root program**. For example, `[Cycle]` puts it in the main cycle P0, whereas `[ColdRestart]` connects it to the entry point for a cold restart. Some attributes do not assign a process of their own, but insert a handler into the initialization or into the envelope of P0.

~~~takt source=examples/handbook/Processes.takt
~~~

## When they run

| Notation | Where it runs | When the method is called |
| --- | --- | --- |
| `[Startup]` | Inside P58 | After static initialization and before the restart entry point. |
| `[WarmRestart]` | P62 | On a warm restart. |
| `[ColdRestart]` | P63 | On a cold restart. |
| `[CycleStart]` | Inside P0 | Before the cyclic methods of Takt. |
| `[Cycle]` | P0 | In every main cycle. |
| `[CycleEnd]` | Inside P0 | After the cyclic methods of Takt, before explicitly connected IEC programs. |
| `[Phase1]` | P1 | In phase 1 of four cycles. |
| `[Phase2]` | P2 | In phase 2 of four cycles. |
| `[Phase3]` | P3 | In phase 3 of four cycles. |
| `[Phase4]` | P4 | In phase 4 of four cycles. |
| `[Every400ms]` | P5 | Native timed process with a period of 400 ms. |
| `[Every3200ms]` | P6 | Native timed process with a period of 3,200 ms. |
| `[Every25600ms]` | P7 | Native timed process with a period of 25,600 ms. |
| `[Every204800ms]` | P8 | Native timed process with a period of 204,800 ms. |
| `[Every1638400ms]` | P9 | Native timed process with a period of 1,638,400 ms. |
| `[Task]` | One of P10–P40 | In the cycles for which the task is enabled. |
| `[EndCycle]` | P64 | In a separate native entry point at the end of the cycle. |

## Syntax

![Attributes in square brackets](/generated/syntax/attributes.svg "Attributes in square brackets")

A process attribute belongs on a parameterless `void` method in the root `program` (error [TK5002](/diagnostika-taktu/#tk5002)). A process attribute must not have arguments (error [TK5007](/diagnostika-taktu/#tk5007)). It uses the [general syntax of attributes](/atributy-taktu/). A direct call of a marked method neither creates a process nor waits for its time: the body of the method is executed at once in the context of the calling process.

### Entry point of the main cycle: `[Cycle]`, `Takt()`

If no method in the program has `[Cycle]`, P0 can be formed by an unannotated parameterless method `void Takt()` of the root. As soon as an explicit `[Cycle]` exists, the implicit entry point is not added. Several methods of the same fixed process are called inside this process in the order of declaration.

A program with other process entry points can leave out P0 if it needs none of its handlers. The handlers `[CycleStart]` or `[CycleEnd]` alone, however, are enough to create P0 even without a cyclic method. `Takt()` in an ordinary component is not an implicit process entry point.

## Phase processes: `[Phase1]` to `[Phase4]`

Phase attributes spread auxiliary work over **four consecutive PLC cycles**. Each of the processes P1 to P4 runs once in four cycles, but in a different one of them. They are not four sections inside one pass of P0. If P0 is defined, it runs in each of them.

~~~takt verify=full
program
{
    int scans;
    int groundRuns;
    int firstRuns;
    int secondRuns;
    int summaryRuns;

    void Takt() { scans++; }

    [Phase1] void UpdateGround()  { groundRuns++; }
    [Phase2] void UpdateFirst()   { firstRuns++; }
    [Phase3] void UpdateSecond()  { secondRuns++; }
    [Phase4] void UpdateSummary() { summaryRuns++; }
}
~~~

The following breakdown starts with the cycle in which P1 runs; it is neither numbering from the restart nor the order inside one cycle.

| Cycle in the repeating group of four | Main cycle | Runs in addition |
| --- | --- | --- |
| 1 | `Takt()` | P1: `UpdateGround()` |
| 2 | `Takt()` | P2: `UpdateFirst()` |
| 3 | `Takt()` | P3: `UpdateSecond()` |
| 4 | `Takt()` | P4: `UpdateSummary()` |
| Then 1 again | `Takt()` | P1: `UpdateGround()` |

After one group of four, `scans` increases by four and every phase counter by one. If some phase is not used, the others do not run more often because of that. Several methods with the same phase attribute run **in the same phase**, not in different cycles.

:::caution[A phase is not a timer]
Four cycles pass between two runs of the same phase, but their length can vary. A phase is suitable for spreading auxiliary computations, not for measuring a fixed period. For a time period, use the native `[Every…ms]` from the table, or [time expressions](/casove-sekvence/) where time is to be evaluated in ordinary logic.
:::

### Timed processes: `[Every…ms]`

The numbers in the names of the attributes denote the fixed periods of the native processes P5 to P9. For example, `[Every400ms] void UpdateStatistics() { … }` assigns the method to P5. It is neither a call once in a certain number of cycles nor an attribute with an arbitrary value in an argument.

## Separate tasks: `[Task]` and `Tasks`

`[Task]` registers a method as a native task whose enabling can be changed at run time. The compiler selects a process and prepares the entry point **once at compile time**. At run time, `Tasks` no longer creates any processes, it only reads and changes their activation bits. It is a global symbol of the compiler, not an object that would be declared or created.

~~~takt verify=full
program
{
    bool refreshRequested;
    int refreshCount;
    int diagnosticCount;

    void Takt()
    {
        if (refreshRequested && !Tasks.Refresh.Enabled)
        {
            refreshRequested = false;
            Tasks.Refresh.Enable();
        }
    }

    [Task]
    void Refresh()
    {
        refreshCount++;
        Tasks.Refresh.Disable();
    }

    [Task]
    void Diagnose()
    {
        diagnosticCount++;
    }
}
~~~

### Assigning a process number at compile time

The compiler goes through the methods with `[Task]` in the order of declaration and assigns to each the lowest number still free in the range **P10–P40**. It skips processes that are not available on the target or are occupied by known IEC code. The assignment can be seen in the output of the compiler (`task Refresh: P10 (%S25.1)` for the first free P10). The number of free places cannot be increased at run time.

| Occupancy before compiling the example | `Refresh` | `Diagnose` |
| --- | --- | --- |
| P10 and P11 are free | P10 | P11 |
| P10 is occupied by IEC, P11 and P12 are free | P11 | P12 |

One task name means one method of the root and one assigned process. `[Task]` cannot be combined with another attribute that assigns a native process to the same method (error [TK5007](/diagnostika-taktu/#tk5007)). Exhausting the range prevents compilation (error [TK4028](/diagnostika-taktu/#tk4028)). The number can shift after a change of the order of methods or of the occupancy; the name `Tasks.Refresh` stays the same. The computation of the addresses of the bits is given in the [implementation of processes](/implementace-procesu/).

### Enabling, disabling and the state of a task

| Notation | Effect |
| --- | --- |
| `Tasks.Refresh.Enable()` | Sets the enable flag for scheduling the next cycle. It does not call the method itself. |
| `Tasks.Refresh.Disable()` | Cancels the enabling. It does not interrupt a call in progress. |
| `Tasks.Refresh.Enabled` | Returns the current value of the flag as a `bool`. It does not say whether the task is running right now or has already ended. |

In the example, the request `refreshRequested` enables the task `Refresh`; after processing, `Refresh` disables itself, so it does not run again without a further request. If `Diagnose` were enabled, it would stay active even after its return, because it has no `Disable()` of its own. Its flag is independent of `Refresh`. After a restart, the activation bits are cleared; enabling the tasks again, if needed, is up to the program.

:::caution[Enabling is neither a queue nor an immediate call]
A repeated `Tasks.Refresh.Enable()` still sets the same bit. Two requests stored only in this bit do not mean two future runs. For every individual request, an application counter or queue of your own is needed. In contrast, the direct notation `Refresh();` executes the method at once and does not wait for the native process.
:::

`Tasks` is also used inside a component; the task name referred to must, however, exist in the root program of the given application. A task is neither a value nor a reference that could be passed as a parameter. An unknown task, an incorrect call or a use outside a run-time operation is not allowed (error [TK2111](/diagnostika-taktu/#tk2111)). The property `Enabled` is read-only (error [TK3014](/diagnostika-taktu/#tk3014)).

## Initialization and the envelope of P0: `[Startup]`, `[CycleStart]`, `[CycleEnd]`

The start and the ordinary cycle are not one series of methods that repeats as a whole. The upper part of the diagram shows the start with initialization and one restart entry point; the lower part distinguishes what happens **inside the generated P0** and what the PLC schedules separately.

[![Order at start and in the main cycle: P58 with static initialization and Startup, P62 or P63, then the repeated cycle with the envelope of P0, separate processes and P64.](/diagrams/process-lifecycle.svg)](/diagrams/process-lifecycle.svg)

### What runs once at initialization

P58 is an internal entry point of the compiler, not a user attribute. It sets the static state, bindings and instances; then, in the same P58, it calls `[Startup]` or `on startup`. The restart handler in P62 or P63 takes care of the following step according to the kind of restart. The same method can have both restart attributes if its behavior for both entry points is to be the same.

### What repeats in P0 and what is outside it

`[CycleStart]` runs before the cyclic methods of Takt and `[CycleEnd]` after them. Each of these handlers, as well as `[Startup]`, is represented by at most one parameterless `void` method of the root (other than `Takt`), or by the corresponding block `on cycleStart`, `on cycleEnd` or `on startup`. Several handlers of the same phase are not allowed (error [TK5007](/diagnostika-taktu/#tk5007)).

~~~takt verify=full
program
{
    int prepared;
    int processed;
    int published;

    [Startup]    void Prepare() { prepared = 10; }
    [CycleStart] void Read()    { prepared++; }
                 void Takt()    { processed = prepared * 2; }
    [CycleEnd]   void Finish()  { published = processed; }
}
~~~

After initialization, `prepared` has the value 10. In the first P0, `Read()` increases it to 11, `Takt()` computes 22 and `Finish()` stores 22 in `published`. In the next P0, only `Read()`, `Takt()` and `Finish()` are called again, not `Prepare()`.

`[CycleEnd]` ends the **cyclic part of Takt in P0**, not the whole PLC cycle. `[EndCycle]`, on the other hand, is the separate native entry point P64. The explicit list `iecPrograms` runs inside the generated P0 only after `[CycleEnd]`. The order relative to another, separately configured IEC entry point of P0 does not follow from this list.

The processes share the same instance of the root program. If one process is interrupted by another, the other can see a change in progress, for example only a part of a filled working buffer. A separate process alone guarantees neither separate data nor an atomic update.

## Coexistence with IEC and the Mosaic configuration

The compiler does not overwrite the Mosaic configuration. Takt must not use occupied fixed IEC processes other than P0 again; for `[Task]`, on the other hand, it moves on to the next free number. A collision, an unavailable process or an exhausted pool of tasks prevents the assignment (error [TK4028](/diagnostika-taktu/#tk4028)).

Related: [Implementation of processes](/implementace-procesu/), [Root program and configuration](/konfigurace-programu/) and [Running methods in practice](/spousteni-a-atributy-v-praxi/).
