# Pilot of the common export for the web and Home Assistant

The reference project of block 6 of the plan. It shows the
[export of components](../../../TaktCompiler/docs/export-catalog.md) on one Takt project for the CP-1001: a static web page on the
Foxtrot and the Home Assistant integration ([TaktHA](../../../TaktHA/README.md)) read the same data in the PLC. The graphical
Web Designer is not used.

| File | Contents |
|---|---|
| [ExportPilot.takt](ExportPilot.takt) | the types `Light`, `DimLight`, `Blind` and the program `Pilot` (a source of the Mosaic project, `#usefile` in the `.mak`) |
| [ExportPilot.taktproj](ExportPilot.taktproj) | target L (CP-1001), strategy `full`, segments `fast` 100 ms and `slow` 1000 ms, `webDirectory` |
| [ExportPilotF2.taktproj](ExportPilotF2.taktproj) | the same source for the Foxtrot 2 simulator (integration test) |
| [takt.automation.json](takt.automation.json) | the TaktBridge hook `takt mosaic-frontend ExportPilot.taktproj` |
| [TKCMD.JS](SendRoot/WWW/TKCMD.JS) | the command client shared by both pages; it belongs in the same folder as the HTML |
| [SendRoot/WWW/PILOT.HTM](SendRoot/WWW/PILOT.HTM), [PILOT.JS](SendRoot/WWW/PILOT.JS) | a hand-written technical page (HTML, SVG, JavaScript without a framework and without a build step) |
| [SendRoot/WWW/BLINDS.HTM](SendRoot/WWW/BLINDS.HTM), [BLINDS.JS](SendRoot/WWW/BLINDS.JS) | a hand-written page of blinds and lights in a floor plan |
| `ExportPilot.PLC`, `.mak`, `.mcf`, `IOConfigurator/` | a Mosaic project taken over from [Project1Takt](../Project1Takt/README.md) (HW configuration of a test CP-1001, connection 192.0.2.22) |

## Devices

| Instance | Type (profile, strategy) | Web | HA | Segment |
|---|---|---|---|---|
| `hall` | `Light` (light, `split` from the type) | yes | – | fast |
| `bathroom` | `Light` | – | yes | fast |
| `kitchen` | `Light` | yes | yes | fast |
| `basement` | `Light` | – | – | – |
| `bedroom` | `DimLight` (light + `brightness` 1–100 %, `full` from the project) | yes | – | fast |
| `study` | `DimLight` | – | yes | fast |
| `living` | `DimLight` | yes | yes | fast |
| `garden` | `DimLight` | yes | yes | **slow** |
| `pantry` | `DimLight` | – | – | – |
| `blindLiving` | `Blind` (cover, `full`) | yes | yes | fast |
| `blindBedroom` | `Blind` | yes | – | fast |
| `blindStudy` | `Blind` | – | yes | fast |
| `blindBasement` | `Blind` | – | – | – |

A blind has `[Status("position")]` and `[Control("tilt")]` in percent (100 % = open) and the commands `open`, `close`, `stop`
and `set_position(position, tilt)`. The setter of the property `tilt` changes only the target of the slats, so a slat command does not stop
a moving blind (HA and both pages use it for the slats). Movement is only simulated (1 % of position in 50 ms, slats 1 % in 10 ms), nothing is wired.
Next to the export there are the version-1 entities `[HaSensor] cycles` and `[HaSwitch] mode` (symbols from `.pub`); `mode` controls the lights
`basement` and `pantry`, which are not exported.

The diagnostic listing `out/ExportPilot.export.txt`: 10 devices, 81 B of the read range in one EPSNET frame, 23 commands.

## Build and upload (CP-1001)

The standard Takt way through TaktBridge, without scripts:

1. Build the compiler (`TaktCompiler\build_debug.bat`); the hook runs `src\Takt.Cli\bin\Debug\net10.0\takt.exe`.
2. Copy `StdLib_V23_20261021.mlb` from the `LIB` folder of the Mosaic installation to `LocalLib\` of the project.
3. Have TaktBridge installed and the project folder (or a parent folder, for example `C:\Projects`) allowed for hooks (D-093):

   ```powershell
   & "C:\Takt\TaktAutomation\out\publish\TaktAutomation.exe" allow-root "C:\Takt\examples\CP1001Projects\ExportPilot"
   ```

4. In Mosaic, open the group `examples\CP1001Projects.mpr`, project **ExportPilot**, and use **Build all**. Bridge
   runs `takt mosaic-frontend` (xPRO sources, a catalog without addresses). After the build it runs the gate
   `takt mosaic-verify` in the phase `afterBuild`. The gate checks the layout against the map, fills in the addresses and writes to `out\` the files
   `ExportPilot.export.json`, `entities.json` (version 2) and `www\TK*.XML`, `www\TKBIND.JS`. It also copies the web files
   to `SendRoot\WWW` (the entry `"export": { "webDirectory": "SendRoot/WWW" }` in the `.taktproj`). When the gate fails, the generated files
   disappear from `www\` and from `SendRoot\WWW`, and the upload is refused.
5. **Ctrl+F9** with a cold restart. Mosaic sends the program and the newer files from `SendRoot` to the PLC
   (`autofiletransfer=1` in `ExportPilot.PLC`). Both the hand-written page `PILOT.*` and the generated `TK*` end up in `//WWW` of the PLC.

Two conditions of the Mosaic project that the upload ran into:

- Before the `.takt`, `ExportPilot.mak` loads the file `out\ExportPilot.public.st` (public variables of the version-1 entities). Without it,
  the frontend stops the build with the message TK0100.
- `.pux`/`.exp`/`.pub` are sent to the root of the PLC under a shortened name for sending (`shortedsend`). It must have
  at most 8 characters (pilot: `EXPPILOT`). With a longer name, Ctrl+F9 ends with an error about `//ExportPilot.exp`.

Without Bridge, the web files can be uploaded with a Mosaic tool (each file separately):

```powershell
& "C:\Program Files (x86)\Teco\Mosaic 2026.1\Application\plc.exe" local 192.0.2.22 upload-file --src SendRoot\WWW\TKBIND.JS --dest //WWW/TKBIND.JS
```

## Web page

Open `http://<PLC>/PILOT.HTM` and sign in as a web user of the PLC. If any user is set up, the server gives out no file of `//WWW`
without signing in (not even the page) and redirects to `/SYSWWW/LOGIN.HTM`. If the session expires while the page is open,
the page offers a link to sign in. Web users are defined in the WebMaker of Mosaic.

- It loads `TKBIND.JS` (`window.TaktExport`). Then it reads the segments with the templates `TKD<n>.XML` (each segment by its own period,
  at most once in 250 ms) or `TKDATA.XML` when all of them are due. The element `DATA` is Base64 of the segment bytes
  (8 B header, the first word is the change mark).
- Requests go one at a time. The next read starts only when the previous one has ended.
- With the same mark, the segment is not decoded. Otherwise the values of the properties are compared and only elements whose value
  really changed are updated (the counter "changed elements" in the footer).
- For one command, the page reserves a free mailbox on `TKCMD.XML`, for at most three seconds.
  It sends a single POST with the whole command and checks the identity of the acknowledgement.
  The result of the command (`accepted`, `rejected: …`) is shown under the device separately from the state, because
  it only means that the command was accepted.
- Revision: every reply carries `TaktRevision` from the PLC. If it differs from `TKBIND.JS`, the page shows a warning, decodes nothing
  and sends no commands.

### Blinds and lights (`BLINDS.HTM`)

`http://<PLC>/BLINDS.HTM` shows the web devices in a simple floor plan (placement in the object `PLAN` in `BLINDS.JS`
by the ids from `TKBIND.JS`). A click on a blind opens a panel with a view of the window, the buttons ▲ ▼ (they stop a moving
blind) and Stop, and sliders for position and slats. A click on a light offers on, off and, for dimmable lights,
brightness. The protocol is the same as on `PILOT.HTM`. The export does not report movement; the page derives it from changes of position or slats
between reads. `BLINDS.HTM?demo` is a preview without a PLC with simulated data (`TKBIND.JS` next to the page is enough).

## Home Assistant

The project has `"haDirectory": "SendRoot/TAKT"`: `takt mosaic-verify` writes `ENTITIES.JSN` there and the `.pub` of the build
as `VAR.PUB` (the pilot has version-1 entities too), and Mosaic sends them to `//TAKT` of the PLC on Ctrl+F9. In HA it is enough to add an entry
of the integration **Takt** with the address of the PLC (192.0.2.22). After a new program is uploaded, the integration downloads the catalog by itself.
Details are in the [TaktHA README](../../../TaktHA/README.md).
The integration creates `light` (bathroom, kitchen, study, living, garden), `cover` (blind_living, blind_study),
the `sensor` pilot_cycles and the `switch` pilot_mode.

## Verification

- **F2 (simulator):** `Run-Integration.ps1 -Project examples\CP1001Projects\ExportPilot\ExportPilotF2.taktproj -Test tests\Integration\test_exportpilot.py`.
  The test reads and sends commands with the code of the HA integration (`TaktHA/custom_components/takt/export.py`). It emulates the page over
  EPSNET (the `DATA` bytes and the POST fields by `TKBIND.JS`), because F2 has no web sign-in.
- **The page against F2:** `python tests\Integration\web_mock.py 127.0.0.1:41700 8765 examples\CP1001Projects\ExportPilot\SendRoot\WWW integration-work\ExportPilotF2\www`
  and in the browser `http://127.0.0.1:8765/PILOT.HTM`. It is only a test stand-in for the PLC web server over the simulator.
- **CP-1001:** `python tests\Integration\pilot_cp1001.py` (MosaicAuto: Build all and Ctrl+F9 only to 192.0.2.22). Then
  a check of the web and of EPSNET with the script `tests\Integration\pilot_cp1001_check.py`.

- **Life cycle (block 7):**
  - F2: `Run-Integration.ps1 -Project examples\CP1001Projects\ExportPilot\ExportPilotF2.taktproj -Test tests\Integration\test_exportpilot_lifecycle.py`.
    The test checks a warm restart with open clients and the web and HA running together (`TAKT_SOAK_SECONDS`, default 120 s). Then it uploads
    the same build again and two variants (B1 with the same layout, B2 with another one), which it builds by itself.
  - K: the same test with `-Target K`, `TAKT_LIFECYCLE_PARTS=restart,soak` and `TAKT_SOAK_SERIAL=1`. The series 1 simulator
    loses datagrams of concurrent sockets.
  - CP-1001: `tests\Integration\pilot_cp1001_lifecycle.py` with the commands `save`, `restart`, `soak`, `clock`, `same`, `stale`
    (the procedure is in the documentation string of the script).
- **HA entities against a PLC:** `TaktHA/tests/test_ha_export_live.py` ([TaktHA README](../../../TaktHA/README.md)).

The results are in the handover notes of blocks 6 and 7 of the plan. The CP-1001 and K results were obtained with the earlier Czech names of
the devices; with the English names, the F2 tests were run again.
