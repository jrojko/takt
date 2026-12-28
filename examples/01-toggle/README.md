# 01 – A toggle switch

The smallest complete program: the component `Toggle` with `in`/`out` ports, state of an instance, a rising edge, the root
`program` and a declarative binding of the ports to global variables. Start with this example; the whole procedure is described
in the handbook (chapter "First project and build").

| File | Contents |
|---|---|
| `Toggle.takt` | the program |
| `Toggle.taktproj` | the project: name, target F2, sources, output folder |

## Build

```powershell
takt check Toggle.taktproj
takt build Toggle.taktproj
```

Output in `out\`: `Toggle.mos` (xPRO) and `Toggle.files` (the order of files for the Mosaic project – only one here).

## What to watch at run time

Write `button` = 1 and back to 0 (debugging in Mosaic, or EPSNET). `lamp` toggles and `presses` increases by 1.
In the Mosaic debugger you will find the variables under the internal names `G_button`, `G_lamp`, `G_presses` (the map writes
them in capitals: `G_BUTTON` …), the members of the program as `__root~cycles`, `__root~toggle~count`
(see the handbook, chapter "Tools and deployment", section "Names in the generated code").

**Verified:** the same program (`TaktCompiler/tests/verify/Toggle.takt`) on the Foxtrot 2 simulator (8/8) and on the CP-1000 (8/8).
This example itself (only the comments differ) passed the test on the F2 simulator.
