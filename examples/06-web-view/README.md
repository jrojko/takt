# 06 – A web view

Hand-written web pages of the Foxtrot read states packed by 32 bits into a `UDINT` and send commands as one number.
The page description `web/ground-floor.webview.json` says which symbols of the program the page shows and controls; `takt build`
assigns the bits and command codes, generates the code that packs the states and dispatches the commands, and writes
`web_ground_floor.web.json` for the page.

| Group (`kind`) | In the example | What is created |
|---|---|---|
| `lights` | 3 lights, `commandBase` 4096 | the field `web_ground_floor.lights` (bit n = the n-th light), commands 4113/4114, 4129/4130, 4145/4146 |
| `bits` | 6 window contacts, an alarm | the fields `web_ground_floor.windows`, `web_ground_floor.alarm` |
| `commands` | 2 blinds, `commandBase` 0, member `cmd` | codes 16–31 and 32–47 → `cmd` = code − first code; state fields `z101`, `z102` |
| `field` | the number of cycles | the field `web_ground_floor.cycles` |

## Build

```powershell
takt build Web.taktproj
```

Output: `Web.public.st` (the PUBLIC mirror with the fields of the view, `web_cmd` and `TaktRevision`), `Web.mos`,
`web_ground_floor.web.json` (fields, bits, command codes, `ui` unchanged, `revision`).

## How it runs in the PLC

In every cycle, the command from `web_cmd` is carried out **before** `GroundFloor.Takt()` and the channel is cleared; the states are
packed **after** `GroundFloor.Takt()` (and after the ST programs of a mixed project). The page writes one number to `web_cmd` (address
from `.pub`) and reads the fields of the view. It compares `revision` with `TaktRevision` to know that the metadata belong to the running program.

**Verified:** the mechanism (`TaktCompiler/tests/verify/WebView`, 40 bits in two fields, lights, blinds) on F2 23/23.
Also 23/23 on K (the Mosaic simulator). MosaicL (F2) compiled this example. A command has no sequence number: two writes in quick succession can overwrite each other.
