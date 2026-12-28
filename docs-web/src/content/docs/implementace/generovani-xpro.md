---
title: xPRO generation
slug: generovani-xpro
description: The actual output of one method, calling conventions and the structure of the generated files.
sidebar: { order: 40 }
related: [architektura-prekladace, vazba-a-typova-kontrola, pamet-a-platformy, implementace-procesu, integrace-mosaicu]
sources: [TaktCompiler/src/Takt.Backend.XPro/XProBackend.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.cs, TaktCompiler/src/Takt.Backend.XPro/XProNames.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.Split.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.Reachability.cs, TaktCompiler/src/Takt.Compiler/IR/FunctionLowering.cs, TaktCompiler/src/Takt.Cli/Program.cs, TaktCompiler/tests/Takt.Tests/CodeGen/CodeGenTests.cs]
---

The following program toggles a global bit every time P0 is executed. Save it as `Sample.takt`.

```takt verify=full
global bool signal;

program
{
    [Cycle]
    void Takt()
    {
        signal = !signal;
    }
}
```

```sh
takt dump-ir Sample.takt --target F2
takt build Sample.takt --target F2 --name Sample -o out
```

### Two actual outputs

An excerpt from `dump-ir`. The global and the write are still expressed in the IR language, without registers and Mosaic instructions.

```text
global bool signal

struct <program>

method <program>.Takt() : void
  # 8: signal = !signal;
  signal = (not signal)
```

Excerpts from the resulting `out/Sample.mos` for F2:

```text
#reg bool G_signal
```

```text
P     61
M_program_Takt:
 LINK 0                         ; X = this
; signal = !signal;
 LD   G_signal
 NEG                            ; logical not (bool = all bits)
 WR   G_signal
M_program_Takt_end:
 ULNK
RET
E     61
```

```text
#reg P_program __root

P     0                            ; cyclic process
 LEA  __root
 CAL  M_program_Takt
E     0
```

`P 61` here wraps the body of a subroutine and is not a regular entry point of the application. The native entry point P0 prepares the address of the only root instance and calls the method; `NEG` corresponds to the representation of `bool` (true has all bits set). The example was compiled by the compiler, not run in a PLC as part of this handbook.

## What the compiler decides before generating xPRO

`FunctionLowering.cs` breaks more complex statements down into simple operations in the intermediate code (IR). If you are looking, for example, for the reason why a setter got a certain value, the order is decided already in this phase.

| Construct | Where and how the intermediate code is created |
| --- | --- |
| [Chained assignment](/prikazy-prirazeni/) | `LowerChainedAssignment` captures the targets from left to right and the value of the right-hand side only once. From right to left, it inserts direct writes or setter calls with the same value. |
| [Group call](/hromadne-volani-metod/) | `LowerArrayCall` captures the array and the value arguments before the loop. Into the body of `LowerArrayLoop`, it inserts a call for the element being processed. |
| [Aggregation](/agregace-a-hromadne-operace/) | `LowerArrayAggregate` chooses a logical or numeric reduction by the operation. The condition of an early exit belongs in the loop, not in the code following it. |
| [Synchronous event](/uzivatelske-udalosti/) | For every subscription, `LowerEmit` compares the address of the source with the address of the emitting instance. For a [subscription from an array](/hromadny-odber-udalosti/), it puts the index of the element before the arguments. If a handler of a `bool` event returns `true`, a jump to the end leaves out the remaining handlers. |

## What the emitter must preserve

- **Names:** `XProNames` adds prefixes by role (e.g. `G_` global, `M_` method) and resolves collisions after a comparison without letter case (`_c<n>`). Forbidden forms with `__` must not arise in ST names.
- **Calls:** a method gets `this` in A0, `LINK` moves it to the base X. For another call of its own method, the address is obtained again from X (`LEAX byte %X0`); A0 may no longer hold the original address. `ULNK` balances the frame. An interface uses the address of an instance and label numbers instead of a second inheritance object model; see [memory and platforms](/pamet-a-platformy/).
- **Order:** dependent `#defpou` and `#pou` are ordered with regard to the assembler. It does not resolve some forward references (e.g. `__indx`), let alone references between files in an arbitrary order.
- **Expressions:** the short-circuit evaluation of `&&`, `||` and the branching of `?:` must not call the skipped branch. When splitting expressions that are too deep, the order of the arguments, the receiver and the target address has to be preserved; the result is to be equivalent, not just shorter. `RemoveUnreachable` does not leave out data or change the layout.
- **Traceability:** comments with a line of Takt help to compare the source with xPRO. They are a diagnostic aid and do not by themselves provide stepping directly in Takt. In the case of a compilation error or an unsupported emission, a diagnostic takes precedence over an uncertain output.

### Output files and their order

`takt build` on its own writes the order of the sources for Mosaic to `<name>.files`. If all the optional files are created, the order is:

1. `<name>.public.st`: the ST mirror of published values.
2. `<name>.decl.mos`: declarations needed for the adapter.
3. `<name>.iec.st`: ST adapters of exported components.
4. The project ST files listed in `iecSources`.
5. `<name>.mos`: the main xPRO including the processes used.

Sources for Mosaic are saved in Windows-1250, the generated assembly uses CRLF. `*.layout.json`, `entities.json` and `*.web.json` are metadata, not sources to be added to the Mosaic list. The integrated build passes the main xPRO to the hook and handles the created ST files according to [Mosaic integration](/integrace-mosaicu/).

### Verifying a new way of emission

Compare `dump-ir`, the xPRO and the corresponding test in `tests/Takt.Tests/CodeGen/`. If the change needs an instruction or ABI not verified so far, first compare the output of the Mosaic ST compiler (experiment X0). Where there is no ST equivalent, use a short measurable experiment and verify it on the targets concerned. Then justify the change of the reference output in the context of the test, not just by the number of changed lines. Further examples are given in the chapter [optimization and verification](/optimalizace-a-overeni/).
