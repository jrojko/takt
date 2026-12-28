# Conventions of the generated xPRO

A description of the compiler output for those who read or change it. The reasons are in the [decisions](design-decisions.md), the measured properties of the assembler in the [overview of the platform](../../docs/developers/platform.md). The header of every generated `.mos` refers to this file, so it must not be renamed.

Every instruction and every layout comes from a pattern made by the ST compiler or from an experiment at run time. A form without such a basis is not issued and ends with TK9001.

## Generated files

| File | Contents | When it is created |
| --- | --- | --- |
| `<name>.mos` | data, types, methods and processes | always |
| `<name>.public.st` | the mirror of published variables and the export | with `[Public]`, an export or a web overview |
| `<name>.decl.mos` | declarations the adapter refers to | with `[IecExport]` |
| `<name>.iec.st` | function blocks for ST | with `[IecExport]` |
| `<name>.files` | the order of adding to the project | always |
| `<name>.layout.json`, `.export.json` | data for the gate | with an export or constant offsets |

The order from `.files` is required, because the assembler knows no forward references between files. All files for Mosaic are in Windows-1250 with CRLF and a final line end.

## Structure of `.mos`

```text
#reg …                 globals and parameter blocks
#defpou T_Toggle …     layouts of instances in the order of dependencies
#pou T_Toggle          methods of the type
P 61
M_Toggle_Takt:
 LINK … / body / ULNK / RET
E 61
#pou P_Main            I_Main (bindings and initial values) and methods of the program
#reg P_Main __root     the instance of the program
P 0  … E 0             the cycle
P 58 … E 58            initialization after every restart
P 64 … E 64            the end of the cycle, only when there is something to do
```

Other native processes have their own pair `P n` … `E n` and call methods over the same `__root`. The original Takt line is in a comment before a statement. `#srcline` is not generated.

## Names

| Prefix | Meaning | Prefix | Meaning |
| --- | --- | --- | --- |
| `T_`, `P_` | type, program | `A_`, `B_` | parameter block of a method, of an interface method |
| `G_` | global | `R_`, `S_` | reference to an interface, array of references |
| `F_`, `M_` | function, method | `O_` | run-time offset of a member |
| `V_` | entry of a method through an interface | `Z_` | zero instance of a structure |
| `I_` | initialization | `TaktPub_` | structure of the mirror in ST |

Collisions regardless of letter case are resolved by the suffix `_c<n>` ([D-008](design-decisions.md#d-008-internal-names-in-xpro)). Names that ST will see must not contain `__`. In the map names are in upper case, for example `__ROOT~TOGGLE~COUNT`.

## Calls

| Element | Rule |
| --- | --- |
| `this` | the caller puts it in A0, `LINK` moves it to base X; `LEAX byte %X0` returns it again |
| parameters | the caller writes them absolutely to the static block of the method |
| result | a scalar in A0, a string through the hidden parameter `__result` |
| locals | in the Y frame, which must be named `<POU>__temp__`; methods of a type share its members |
| frame size | `LINK` takes only the beginning up to the last used member; an access outside a local of the method would write behind the frame |
| interface | the reference carries `this` and label numbers; it is called with `CAI`, the entry `V_…` does `POP 1` and goes on to the method |
| reentrancy | a method on a cycle of the call graph and every interface implementation copies its parameters first |

Reasons: [D-004](design-decisions.md#d-004-calling-convention-of-methods), [D-006](design-decisions.md#d-006-a-reference-to-an-interface--an-object-and-label-numbers), [D-042](design-decisions.md#d-042-this-from-base-x), [D-063](design-decisions.md#d-063-omitted-default-values-are-not-written-at-a-call).

## Data and addresses

| Element | Form |
| --- | --- |
| reference to `bool` | bit address, `LDIB`/`WRIB` |
| other reference | byte address, `LDI`/`LDIW`/`LDIL` |
| array element | address + `RCHK` + index × size, for `bool` bit address + index |
| member of an element with a run-time index | address of the member in element 0 + index × size of the element |
| member through a reference | address from the reference + `O_<type>`, or a verified constant |
| structure | copy `LEA`, `SRC`, `LEA`, `MOV %X0`; clearing by a copy from `Z_T` |
| local array | filled from a byte table in the full length |
| constant array | `#data` in the code, read through `LEA` |
| published member of an instance | pointer to a cell of the mirror, bound in `P 58` |
| Takt types → xPRO | `byte` `usint`, `sbyte` `sint`, `short` `int`, `ushort` `uint`, `int` `dint`, `uint` `udint`, `float` `real`, `double` `lreal` |

## Expressions

- Integer types are 32-bit on the stack and extended by the sign of the type. Arithmetic of narrow types is signed ([D-030](design-decisions.md#d-030-scalar-types-on-the-stack-and-arrays)).
- `true` is all ones (`LD bool -1`), logical negation is `NEG`.
- The stack has 8 levels; `double`, `date` and `dt` take two. A deeper expression is split into `__d<n>` ([D-056](design-decisions.md#d-056-splitting-deep-expressions-into-the-y-frame)). TK9002 is a safeguard.
- A nested call is lifted before the statement in the IR. A value or address that must hold from the time before it has a temporary variable of its own ([D-027](design-decisions.md#d-027-order-of-evaluation-of-calls-in-expressions)).
- `&&`, `||` and `?:` jump only where evaluating the other part would be visible.
- Comparison of real numbers depends on the target and the setting ([D-062](design-decisions.md#d-062-comparison-of-real-numbers-with-nan)).
- Strings are composed between `DST` and `PDST` ([D-050](design-decisions.md#d-050-strings-stringn)).

## Initialization

`P 58` runs after both a warm and a cold restart in this order: `TaktRevision`, run-time offsets, values of globals, default values of parameter blocks and then the initialization of the instance: bindings of published cells, bindings of ports, initial values of the type and its descendants, data from the declaration of the instance. A zero value is not written; non-retentive memory is zero after a restart ([D-110](design-decisions.md#d-110-zero-memory-after-the-start-and-a-smaller-export)).

## Intermediate code

The IR does not depend on xPRO: statements with labels and jumps, places (`IrPlace`) and expressions (`IrExpr`). `takt dump-ir` prints it. When a new node is added, its traversal in `XProEmitter.Walk.cs` and its depth in `Depth` and `AddressDepth` must be added too.
