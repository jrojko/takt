---
title: From process attributes to xPRO
slug: implementace-procesu
description: Entry points, initialization and native activation bits on Foxtrot.
sidebar: { order: 50 }
grammars: [programDecl, attributes, methodDecl]
diagnostics: [TK4028, TK5002, TK5007, TK2111, TK3014]
related: [procesni-atributy, diagnostika-taktu, pamet-a-platformy, generovani-xpro, integrace-mosaicu]
sources: [TaktCompiler/docs/language-constructs/L05-program-processes.md, TaktCompiler/src/Takt.Compiler/ProgramProcesses.cs, TaktCompiler/src/Takt.Compiler/Binding/SemanticAnalyzer.Processes.cs, TaktCompiler/src/Takt.Compiler/IR/IrLowering.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.cs, TaktCompiler/src/Takt.Interop.Mosaic/IecProcessOccupancy.cs, TaktCompiler/tests/Takt.Tests/CodeGen/ProcessTests.cs, TaktCompiler/tests/verify/NativeProcesses.taktproj]
---

A process attribute does not rewrite the body of a method. It registers the method as one of the native entry points of Foxtrot.

```takt verify=full
global int passes;
program Plan
{
    [Cycle] void Tick() { if (passes == 0) Tasks.Work.Enable(); }
    [Task] void Work() { passes = passes + 1; Tasks.Work.Disable(); }
}
```

Compilation for F2 prints `task Work: P10 (%S25.1)`. In the method `Tick`, it writes `bool -1` to the system bit, in the method `Work`, after increasing the counter, `bool 0`. P0 itself does not go through the work body; it is called only by the natively scheduled entry point. From the resulting `.mos`:

```text
P     0                            ; cyclic process
 LEA  __root
 CAL  M_Plan_Tick
E     0

P     10
 LEA  __root
 CAL  M_Plan_Work
E     10
```

Both methods have the common root `__root`. The generated `WR %S25.1` sets the scheduling, not a new instance, a queue or a parallel thread. A direct `Work()` would, in contrast, be an immediate synchronous call. The later execution of an active task is determined by the PLC.

## Who puts the plan together

1. The **parser** captures the form of the attribute in the AST, it does not deal with its meaning.
2. The **import** reads the known occupancy: the configuration pairs `TASK ... (Number := n)` and `PROGRAM ... WITH ...` in the project ST sources and in the `.mcf` of the Mosaic project. A task number without an assigned IEC program does not by itself occupy a process.
3. The **binder** checks that the method belongs to the root program, that it is a parameterless `void` method, the combinations and the availability of the entry point. An explicit `[Cycle]` takes precedence over the implicit unannotated `Takt()`. Tasks are assigned in the declared order from P10 to P40, leaving out known IEC slots. A collision of a fixed process other than P0 is an error. The synthetic symbol `Tasks` already carries the resolved process number.
4. **IR and the backend** hold a list of methods by process number and emit `LEA __root` and `CAL` for each in order. The compiler does not overwrite `.mcf` in order to register processes. In the call graph, operations with a task flag are different from synchronous call edges.

The address of the system bit for process `p` is given by byte `24 + (p - 1) / 8` and bit `(p - 1) % 8` with integer division. For example, P10 corresponds to `%S25.1`, P17 to `%S26.0`, P40 to `%S28.7`. Application code should work with the symbolic `Tasks.Work`: after a change of the occupancy, the same name does not have to stay at the original number.

## P58, P0 and P64 have different roles

| Entry point | What the layer of code deals with |
| --- | --- |
| P58 | The necessary initialization of static values, bindings, instances and, where applicable, IEC initializers. It has no user attribute. |
| P62, P63 | Application methods for a warm and a cold restart. They are neither alternative storage nor a replacement for P58. |
| P0 | Recording the time base of the cycle, if used; processing the input commands of a web overview, if any; `[CycleStart]`, the cyclic methods, `[CycleEnd]`, the explicit list `iecPrograms` and then packing the states for a web overview, if any. |
| P64 | A separate native end of the cycle. It is not a synonym for the envelope `[CycleEnd]` inside P0. |

`Cycle.Delta` reads the millisecond counter `%SL52` at the start of P0 and compares it with the sample from the previous cycle; in the first cycle, the difference is zero. `Cycle.Count` increases in the envelope of the cycle if the program uses it. This is not a time base inferred from how many times a particular method was called.

An explicit `iecPrograms` determines the order of the direct calls inside the generated P0. It is not a general check of the order relative to another, separately scheduled IEC P0.

## Diagnostics and verification

- A cycle method must not have parameters, so the compiler rejects `[Cycle] void Tick(int value)` (error [TK5002](/diagnostika-taktu/#tk5002)). Nor does it allow the same attribute to be repeated (error [TK5007](/diagnostika-taktu/#tk5007)). A native process cannot be assigned, for example, in the case of a collision with IEC or when the range of tasks is exhausted (error [TK4028](/diagnostika-taktu/#tk4028)).
- `tests/Takt.Tests/CodeGen/ProcessTests.cs` verifies the order of registration, the shared state, the free slots, the system bits and the error codes. `IecProcessOccupancyTests.cs` tests obtaining the occupancy from configuration sources.
- `TaktCompiler/tests/verify/NativeProcesses.taktproj` is a targeted integration program. The [description L05](https://github.com/jrojko/takt/blob/main/TaktCompiler/docs/language-constructs/L05-program-processes.md) gives 17 run-time checks on F2, 13 on K and 13 on a physical CP1001L (HW 2.8, SW B.4, December 3, 2026). The run of P6–P9 and the warm restart of K and L are not closed in this record. The example Plan above documents the emission, not a new run-time measurement.

An overview of the user notation and recommendations for use are in [process attributes](/procesni-atributy/).
