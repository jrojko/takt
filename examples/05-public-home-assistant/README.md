# 05 – PUBLIC, PUBLIC_API and Home Assistant

The program publishes variables for communication (EPSNET, web, TecoAPI) and describes entities for Home Assistant.

| Attribute | On what | Result |
|---|---|---|
| `[Public]` | a data member or a global of a built-in type | `{PUBLIC}` → Mosaic writes it to `.pub` |
| `[PublicApi]` | the same | `{PUBLIC_API}` → `TecoApi.pub` |
| `[HaLight(Name, Id)]` | an instance of a type with `bool state` (or `out bool state`) | a `light` entity, state and command = `…state` |
| `[HaSwitch]`, `[HaButton]`, `[HaBinarySensor]` | `bool` | `switch`, `button`, `binary_sensor` |
| `[HaSensor(Name, Id, Unit, DeviceClass, StateClass)]` | a numeric variable | `sensor` |

## Build

```powershell
takt build Public.taktproj
```

Output in `out\` (add it to the Mosaic project in this order, see `Public.files`):

1. `Public.public.st` – the **ST mirror** of the published variables (structures `TaktPub_…` with the directives `{PUBLIC}` /
   `{PUBLIC_API}` and `TaktRevision {PUBLIC_OUT} : UDINT`). It must be **first** in the project.
2. `Public.mos` – xPRO.

Next to them is `entities.json` – a catalog of entities for the HA integration (symbol names from `.pub`, no addresses) and `revision`
= the build number that the program writes to `TaktRevision`.

In Mosaic, turn on **Assembler (.pub file)** (MosaicL `-epub`, for `TecoApi.pub` `-pub`); otherwise no `.pub` is created.

## What you will see in `.pub`

`House.office.state`, `House.rooms[0].temperature`, `House.rooms[1].temperature`, `House.cycles`, `bootCount`,
`Home.away`, `TaktRevision` … – the names are Takt paths in the letter case of the source.

**Verified:** a program that differs only in the displayed names (`TaktCompiler/tests/verify/Public.takt`) on F2 (23/23 including reads and
writes by the client of the HA integration and `TaktRevision` = `revision`) and on K (23/23 including the `.pub` from the Mosaic GUI; the write
from HA on K is tested by a client of its own). This example passed the test `test_public.py` on the F2 simulator.
