# 02 – A light with a button that turns itself off

The type `Light` toggles a light with a short press and turns it off by itself after the time `autoOff`. It shows:

* the **`TON` timer from StdLib** as a member of a component: a call with inputs passed by name `timer(IN: …, PT: …)`,
  reading the output `timer.Q`; the input is written `IN:` (in capitals), because `in` is a Takt keyword,
* **time literals** `5min`, `10min` and an initial value overridden in the initializer of an instance (`autoOff = 5min`),
* the **namespace** `Demo` (globals and types inside), methods with a return value, a local variable.

| File | Contents |
|---|---|
| `Light.takt` | the program |
| `Light.taktproj` | the project with the library `StdLib_V23_20261021.mlb` |

## Prerequisite

An installed **Mosaic 2026.1**: `takt` finds `StdLib_V23_20261021.mlb` in `C:\Program Files (x86)\Teco\Mosaic*\LIB`.
Give another version of the library in `"libraries"`, or copy it to the project folder or to `LocalLib`.
The Mosaic project must include the same library.

## Build

```powershell
takt build Light.taktproj
```

Output: `out\Light.mos`, `out\Light.files`.

**Verified:** both `takt` and MosaicL (F2) compile the example. It has no run-time test of its own; the constructs it uses (TON as
a member of a component, port bindings, methods) are verified by the programs `TaktCompiler/tests/verify/Features` and by the light pilot (F2).
