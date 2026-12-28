---
title: Optimization and verification of the compiler
slug: optimalizace-a-overeni
description: Which optimizations actually take place and how to distinguish a proof in xPRO from a test on a PLC.
sidebar: { order: 65 }
related: [konstanty-a-staticke-podminky, platformy-plc, vyrazy-operatori]
implementation: [generovani-xpro, pamet-a-platformy, architektura-prekladace]
sources: [TaktCompiler/src/Takt.Compiler/IR/FunctionLowering.cs, TaktCompiler/src/Takt.Compiler/IR/FunctionLowering.Optimization.cs, TaktCompiler/src/Takt.Compiler/IR/IrLowering.Optimization.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.Reachability.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.Split.cs, TaktCompiler/tests/Takt.Tests/CodeGen/OptimizationTests.cs, TaktCompiler/src/Takt.Compiler/OptimizationReport.cs, TaktCompiler/tests/review/README.md]
---

If you need to find out why an operation is not in the resulting `.mos`, start with the language semantics, then the output of `takt dump-ir` and finally the xPRO. These views are not interchangeable: for example, unreachable methods can be present in IR but missing in the resulting xPRO.

## What the compiler does

| Step | Implementation and limit |
| --- | --- |
| Constant folding at compile time (O01) | The binder records a `ConstantValue`; lowering can transfer the already known result to IR. It is the computation of supported constant expressions, not general propagation of known values of variables. |
| Unreachable branch and code not emitted (O03) | The semantic check of an ordinary `if` also goes through a branch that IR then leaves out. A false test of a `for` must not discard its initialization. The backend removes unreachable functions, but does not change layouts, globals, published data and hidden state. |
| Neutral operators (O04) | For `int` and `uint`, for example, `+ 0`, `* 1` or a shift by zero; for `bool`, e.g. `x && true` or `!!x`. The remaining operand is still evaluated with all its effects. Do not generalize this to floating-point types or to expressions that would leave the operand out. |
| Leaving out redundant index checks | In the generated loops for `foreach`, group calls and aggregations over fixed arrays, the check of the loop limit is enough if it guarantees a valid index. The backend then does not emit `RCHK` for this access. This rule changes neither explicit run-time indexes in user code nor the indexing of slices. |
| Sharing of work slots (O10) | Methods of the same type share the members of the Y frame; within a method, temporary values with non-overlapping lifetimes and a suitable format can be stored repeatedly in the same slot. It is not a general recycling of all user locals. |
| Splitting of deep expressions (O14) | The backend estimates the demands on the operand stack, captures partial values in auxiliary slots and rewrites the continuation of the expression. The order of evaluation stays the same; narrow integer intermediate results must not be truncated prematurely. |

Reachability includes initialization, process entry points and their hooks as well as methods of an exported IEC type. Then direct calls and the labels used for the dynamic binding of interfaces are followed. Removing a method changes neither the code of `takt dump-ir` nor the view of the source in the dependency graph. The details belong to `XProEmitter.Reachability.cs` and `OptimizationTests.cs`.

## Optional optimizations

In the [project file](/nastroje-a-mosaic/#what-belongs-in-a-takt-project), you can turn on selected passes. Here, all the available optional passes are turned on:

```json
{
  "optimizations": ["O02", "O05", "O06", "O07", "O08", "O09", "O11", "O12", "O15"]
}
```

Without the key or with `"optimizations": []`, only the basic passes are active. The basic optimizations from the previous section stay active. The codes can be selected independently; they are not optimization levels. Takt has neither a keyword `inline` nor switches like `-O2` for them.

| Option | What can change in the generated code | Where the limit is |
| --- | --- | --- |
| `O02` | Known constant values of locals are propagated through the control flow graph and simplify branches. | Locals without an escaped address and vetted scalar operations. |
| `O05` | Instead of a call, the body of a short scalar function or direct method, of a small helper method with the same instance or of a simple setter is inserted. | The arguments are still evaluated once and in the same order. Calls through an interface are not inserted by this pass. |
| `O06` | Group calls and short `foreach` loops over fixed arrays can be unrolled. | Limited size of the array and body, preservation of `break` and `continue`. |
| `O07` | A proven target of an interface or a computed input makes a direct `CAL` possible. Identical getters can be shared. | A proof of an unchanging binding, or a complete set of possible targets. |
| `O08` | With a provably unchanging binding, reading or writing a scalar port can use the target address directly. Repeated bit accesses to an unchanging port of a structure can share a base computed once. | General dynamic or passed bindings are not rewritten; the storage of the reference is not removed. |
| `O09` | Direct parameterless methods can share a variant by a known initial configuration or by a direct or computed port binding. A truly constant computed input can be replaced by its value. | `readonly` alone does not prove a constant value. Neither the layout of an instance nor the identity of its state changes. More variants can make the code larger. |
| `O11` | A repeated pure expression over scalar locals can be evaluated once. | Invalidation after a change of the operands and a check of escaped addresses. |
| `O12` | Folding of integer constants with an xPRO instruction and simplification of jumps. | Structured instructions, preservation of the effect on the stack and of labels. |
| `O15` | The elements of an array of instances with the same bindings are set after the start by one common routine. | The order of bindings and initial values does not change; the routine is created only if a saving is estimated. |

When comparing program size and cycle time, build the same source with the same target, change only the list of optimizations and measure on the same PLC under the same conditions. The number of instructions alone does not determine the cycle time.

### What the passes did

The item `"optimizationReport": "out/optimization-report.json"` in the `.taktproj` file turns on writing of a report in a build both from the command line and from Mosaic. A relative path is computed from the project directory. The report is not written by `takt check`.

In a one-time build, `takt build project.taktproj --optimization-report report.json` takes precedence over the project path. A relative path from the command line is computed from the working directory. The build prints a summary and writes JSON with the number of applications of the individual rules of the enabled passes:

```text
Takt optimization report
  O05  Single-return calls inlined                   76
  O09  Calls of specialized variants                 61
  O12  Constants folded into immediate operands     217
  ...
```

The rules of an enabled pass are in the report even with a zero. A zero means that the pass did not use this rule in the program. The numbers are places in the code, not executions per cycle. The report does not change the generated code. For `O12`, the report also gives the number of instructions in the bodies of functions before and after the pass.

## Which question is answered by which test

1. **Parser and binder:** is the notation accepted, is it type-correct and which diagnostic does it return? Verify in `tests/Takt.Tests/Syntax` and `Semantics`.
2. **IR and the generated xPRO:** do the order of evaluation, the precision of intermediate results and the layout of the frames stay? Check `tests/Takt.Tests/CodeGen`, especially `OptimizationTests.cs`, `FrameSizeTests.cs` and `CompilerReviewTests.cs`. A green test of the text of instructions does not test the run of the PLC yet.
3. **Mosaic and the simulator:** try whether the generated files fit into the project and the values correspond to what is expected. Audit scenarios are in `TaktCompiler/tests/review` with their own README. Run them in an isolated project and according to the requirements of the particular scenario.
4. **A particular CPU:** verify operational timing, the behavior on restart and limit values on the target hardware. The record of the result is to give the CPU family, the firmware and the particular scenario. A result from F2 cannot be automatically transferred to K or L.

If there is a difference between these layers, do not blindly weaken the expectation of the test: first find out whether the cause is the source, the compiler, the Mosaic integration or the run on the target.
