---
title: Target platforms and PLC limits
slug: platformy-plc
description: The profiles F2, K and L, call depth, memory and limitations of the target environment.
sidebar: { order: 220 }
grammars: [attributes]
diagnostics: [TK1012, TK4010, TK4017, TK4018, TK4028, TK5012, TK9001, TK9002]
related: [omezeni-jazyka, kompatibilita, metody-a-volani, procesni-atributy, cyklus-a-reaktivita, spoluprace-s-iec, vyrazy-operatori]
implementation: [implementace-procesu]
sources: [TaktCompiler/src/Takt.Compiler/Compilation.cs, TaktCompiler/docs/language-constructs/L05-program-processes.md]
---

The target of a project determines the profile of the generated program for Foxtrot. The profiles F2, K and L differ, among other things, in the limits of call depth and in some properties of the run-time environment. The target is set in the item `target` of the `.taktproj` file, not by a declaration in Takt.

```json
{
  "name": "Controller",
  "target": "F2",
  "sources": ["Controller.takt"],
  "output": "out"
}
```

Successful compilation for both F2 and K confirms passing the checks of both profiles, not the same stack reserve or run-time properties of the program.

## Call budget

| Project target | Symbol | Limit of the cyclic chain | Limit of static initialization |
| --- | --- | --- | --- |
| `F2` | `FOXTROT_2` | 17 | 24 |
| `K` | `FOXTROT_K` | 16 | 16 |
| `L` | `FOXTROT_L` | 24 | 24 |

The root method called from a process counts as the first level. A compiled call of an IEC POU takes up at least one level; Takt generally does not know its inner depth; when the reserve is small, the compiler points out that the actual depth can be greater than the estimate (warning [TK4017](/diagnostika-taktu/#tk4017)). If already the known depth exceeds the limit, the compiler rejects the build (error [TK4010](/diagnostika-taktu/#tk4010)). In a library, the entry from ST also takes up a part of the depth. The budgets are values of the compiler check, not a guarantee of the total size of an arbitrary chain of frames.

:::caution[The compiler does not watch the memory of nested calls]
On K and L, a program within the limits of the depth can still end with the PLC error `E-93-80 Stack pointer overrange` if the nested methods have many local variables or long strings. Store large data in members of a component.
:::

## A build is not run-time verification

`check` type-checks the source and some limits of the target. `build` also generates xPRO, so it can reject further constructs:

| Limitation of the target | When it is reported |
| --- | --- |
| An array of instances with a port of a reference array type of inferred length | `check` (error [TK9001](/diagnostika-taktu/#tk9001)) |
| One method implementing matching methods of several interfaces | `check` (error [TK9001](/diagnostika-taktu/#tk9001)) |
| A nested component or a local array in a type with `[IecExport]` | `check` (error [TK9001](/diagnostika-taktu/#tk9001)) |
| `retain` with an initial value or publishing | `build` (error [TK9001](/diagnostika-taktu/#tk9001)) |
| A member through a reference to a type that has no instance in the program | `build` (error [TK9001](/diagnostika-taktu/#tk9001)) |
| A collision of a published name with an IEC name | `build` (error [TK9001](/diagnostika-taktu/#tk9001)) |
| An initialization chain that is too deep | `build` (error [TK4010](/diagnostika-taktu/#tk4010)) |
| An incorrect description of a web overview | `build` (error [TK5012](/diagnostika-taktu/#tk5012)) |

Two dynamic indexes in separate dimensions of a scalar array can pass; it is not the same as two successive indexings through an array of instances.

For a deep expression, the emitter can store parts in auxiliary places. If the expression still requires more than eight levels of the evaluation stack, the build fails (error [TK9002](/diagnostika-taktu/#tk9002)). The limit of expression evaluation is independent of the depth of method calls. Too many large temporary strings can exhaust the memory of the frames even in a program that passes the depth limit, especially on K. `*.layout.json` and the Mosaic map help to verify the layout; time and stack usage are verified by measuring on the intended target.

### Real comparisons and NaN

Constant real comparisons always use IEEE 754. In the mode `"realComparisons": "platform"`, operations use the target instructions like ST, and NaN can behave differently. The K and L simulators have deviations of their own (`==`, `<=`, `>=` with NaN can give `true`, `!=` `false`). The result of a simulator does not have to correspond to a physical PLC of the same profile.

On a CP-1001, a computation that leaves the range of a real type does not behave according to IEEE 754: NaN can come out instead of infinity, and the conversion of NaN or infinity between `float` and `double` gives a wrong value. Check a result that matters right after the computation with [`IsFinite`](/skalarni-typy/#type-limits-minvalue-maxvalue-and-other-properties).

### Cycle time and system time

Time detectors are updated when evaluated. A blocking loop can extend the cycle beyond the watchdog limit. In computing with `time`, run-time overflow is not saturated automatically. `Cycle.Now` is not RTC time.

### Availability of processes

The generator supports the native processes P0–P40 and P62–P64 according to the [assignment of process attributes](/procesni-atributy/).
### Compiling and uploading in Mosaic

The xPRO output is compiled and uploaded by Mosaic. Successful creation of the `.mos` file does not confirm that the PLC switched to RUN mode. Generated source comments are not stepping in the Takt source.

A project without a root program is a library. Export to ST does not take over the ST scheduler or its budget beyond the known entry. Every build has exactly one target; conditionally compiled variants require separate builds.
