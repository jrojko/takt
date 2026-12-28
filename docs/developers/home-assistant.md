# Home Assistant integration: internals

Protocol, catalogs and tests. The [handbook](../../docs-web/src/content/docs/nastroje/home-assistant.md) describes the use.

Home Assistant reads the state of devices from the PLC over EPSNET (UDP). It learns which values to show and which commands it may send from a catalog created when the program is compiled. At a new connection the integration downloads the catalog directly from the PLC. File paths are not entered in the form.

## Older connections with local files

Only for existing entries with `catalog_path` and `pub_path` are the catalog and the `.pub` map updated by hand at the original paths. [examples/entities.json](../../TaktHA/examples/entities.json) with the map [var.pub](../../TaktHA/examples/var.pub) shows the form of the catalog. The pair `controller_id` and `entities[].id` gives the identity of these entities.

`packaging\Make-Packages.ps1 -Only homeassistant` builds the package of the integration ([distribution](distribution.md)).

## Takt export (`entities.json` version 2)

For exposed entities with an HA domain and for instances with a profile (`[Device("light")]` or `[Device("cover")]` on the type and a matching `[HaLight]` or `[HaCover]` on the instance), the check `takt mosaic-verify`
after a Mosaic build creates `entities.json` version 2 ([format](../../TaktCompiler/docs/export-catalog.md#entitiesjson-versions-2-and-3),
[pilot](../../examples/CP1001Projects/ExportPilot/README.md)). Device addresses are directly in it. `.pub` is
needed only when the file also carries version 1 entities (`entities[]`, for example `[HaSensor]`, `[HaSwitch]`).

- **Downloading the catalog:** the integration uses the EPSNET file service (`6c 28`, 220 B at a time, up to 5 reads in a datagram).
- **New program:** in every request the integration compares `TaktRevision` and the identity of the program `S70..S73`. After a change it
  downloads the catalog again and reloads the entry by itself; it removes entities missing in the catalog from the registry. Neither an HA restart
  nor copying files is needed. When the catalog in the PLC belongs to another build (a program uploaded without `haDirectory`),
  HA repeats the setup until the right one arrives.
- **Reading:** in each request the integration reads the RUN state, `TaktRevision` and the `reads` blocks (246 B each at most).
  Up to five reads fit in one UDP datagram. When the revision matches, the integration decodes all readable properties.
  It applies the segment mark only when it updates the stored values: in normal reading it compares only values in segments
  with a new mark. An entity writes its state to HA only when its own value changed.
- **Entities:** `light` (the property `on`, with the property `brightness` dimming; the range `min`..`max` of the property to HA brightness 1–255) and `cover`
  (`position` and `tilt`, the maximum of the property = open = 100 %; `open`, `close`, `stop`, `set_position`). If
  `set_position` has two parameters, a change of position alone sends the current tilt and a change of tilt alone the current position, so
  a moving blind stops. The other value is passed directly in PLC units. If the integration does not know it,
  it rejects the command. The limits of the property are used for both reading and setting percentages; a missing minimum is 0 and a missing maximum 100.
  `unique_id` = `controller_id:id` as in version 1.
- **Catalog versions:** the integration reads `entities.json` versions 1, 2 and 3. Version 3 ([D-107](../../TaktCompiler/docs/design-decisions.md#d-107-common-commands-from-the-web-by-a-direct-write))
  has no number for direct commands, because the PLC does not accept them from the mailbox. An older integration rejects it and the entities are unavailable, so
  update the integration first and the program after it.
- **Direct commands** ([D-106](../../TaktCompiler/docs/design-decisions.md#d-106-common-commands-from-home-assistant-by-a-direct-write)):
  the integration writes a command with the key `direct` in the catalog straight to the variable. In one read it verifies RUN, `TaktRevision` and `S70..S73`,
  sends one write of a bit or bytes, waits for the next PLC cycle and reads the state again. The integration checks the range and type of the value.
  The accepted write is the confirmation; an uncertain write is not repeated.
- **Other commands** use the dedicated mailbox `ha` with `protocol = 2`. All commands of a catalog without the key `direct` belong here too. When the revision matches and the mailbox is empty, the client
  reads `boot`, `ticket` and `ack`. In one EPSNET write from `epoch` to `seq` it sends the identity of the run, the number of the
  request, a random nonzero token, the revision, the ID and at most six non-text arguments. After `ack = 65535`
  comes `seq = 1`. The confirmation must match in all four fields `boot`, `ackTicket`, `ackToken` and `ack`.
  The code `result` confirms that the command was accepted. On an error or an uncertain result the client does not repeat the command.
- **Values from HA to the PLC** ([D-105](../../TaktCompiler/docs/design-decisions.md#d-105-values-from-home-assistant-in-one-write)):
  the action `takt.write_block` writes all `[Input]` fields of an instance in one request, without the mailbox. `block` is the id from `[Expose]`,
  `values` contains all fields (an enumeration as its code). When a value is missing, extra or out of range, nothing is written and the action ends
  with an error. Before the write RUN, `TaktRevision` and `S70..S73` are verified; after a new program upload the integration downloads the catalog first.
  `config_entry_id` is needed only when several PLCs have a block of the same name.
- **Reading after a command:** right after the confirmation the state is read again and the segments are compared regardless of the mark
  (`ExportState.update(…, force=True)`). The PLC raises the mark only at the end of the period, so a read after a command carries the new
  value with the old mark ([D-094](../../TaktCompiler/docs/design-decisions.md#d-094-rules-for-export-clients)).
  Your own export client must do the same.
- **PLC restart:** entities are unavailable while the PLC is stopped. The revision stays after both a warm and a cold restart, so the integration
  goes on without loading again; the properties have the initial values of the program.
- **Revision:** before each command and in each read the `TaktRevision` from the PLC is compared with the `revision` of the file. On a mismatch
  the integration writes nothing and is blocked (entities unavailable) until it is loaded again with a matching `entities.json`.
- Version 1 entities in `entities[]` work without a change (reading and commands through `.pub`, check of the program identity).

The logic without HA (`export.py`, `epsnet.py`) is also used by the integration test of the pilot on F2
(`TaktCompiler/tests/Integration/test_exportpilot.py`) and the check on the CP-1001 (`pilot_cp1001_check.py`).

## Catalog and communication (version 1)

- The catalog is UTF-8 JSON. `schema_version` gives the format (1). In the sample prepared by hand, `revision` is the version number of the catalog. If `.pub` contains `TaktRevision`, the integration expects eight hexadecimal digits in `revision` and compares them with the build number in the PLC. The names of symbols must match `.pub`. Addresses are not copied to the catalog.
- The catalog can use public aliases of the project outputs directly.
  The integration reads the registers `R`, `X` and `Y` by the export of the build that is deployed.
  A command for a light can write a single bit in `R` or `Y`.
- Ordinary lights use the same writable `BOOL` for the state and the command.
  Older catalogs with a dedicated mailbox of type `USINT` are still supported.
  Only `light`, `switch` and `button` entities with a command
  variable in the catalog can write. `switch` writes on/off to its bit,
  `button` only sets a request bit that the PLC clears when done.
- One coordinator reads all entities. It joins near addresses into blocks
  of 64 B at most and uses the same local UDP port for reading and writing.
- Before a command RUN and the identity of the program are verified. After a command the
  actual state is read again. UDP responses are checked and an uncertain write is not repeated.
- A change of the identity of the running program blocks the integration until it is loaded again.
  Verify during deployment that the `.pub` file matches the uploaded build at the start.
- A program generated by Takt publishes the build number `TaktRevision`. If
  `.pub` contains it, the `revision` of the catalog must be the same number as 8 hex digits.
  The integration reads it with the other values and before each command, and on a
  mismatch it blocks the entities until they are loaded again. Without `TaktRevision` the
  check is not used.
- Text sensor: `sensor` over a `STRING[N]` symbol from `.pub` (for example from Takt,
  `[HaSensor]` on `string[N]`) without `unit`, `device_class` and `state_class`.
  The value is the text up to the terminating zero in CP1250. A string longer than 64 B is read
  with several requests, so its parts can come from different PLC cycles.
- Sensors read the values stored in the PLC. When the weather station fails, the last values
  can stay. The date of the start of a storm is shown as empty when
  WebMaker considers the value invalid.

## Check without Home Assistant

Run from the directory `TaktHA`:

```powershell
python -m unittest discover -s tests -v
```

A version 1 catalog can be checked against the `.pub` map without a PLC. For your own project replace both paths with outputs of the same build:

```powershell
python tools/read_plc.py --validate-only --catalog examples/entities.json --pub examples/var.pub
```

`tests/test_export.py` verifies version 2 (parsing, blocks, changes, commands, revisions, an EPSNET batch on the loopback) over
[examples/entities-v2-pilot.json](../../TaktHA/examples/entities-v2-pilot.json), the output of the pilot for F2.
Without the package `homeassistant` the tests of HA entities (`test_ha*.py`, among them `test_ha_export.py` for the exported `light`/`cover`)
are skipped. Run them in the environment `.venv` (ignored by git):

```powershell
python -m venv .venv
.\.venv\Scripts\python -m pip install homeassistant
.\.venv\Scripts\python -m unittest discover -s tests
```

### Optional test on a simulator or a test PLC

`tests/test_ha_export_live.py` sends real commands to a light and a blind of the pilot project. Without the explicit consent `FOXTROT_LIVE_TESTS=1`, an address and a folder with the files the test is skipped. The example uses the F2 simulator and does not allow a restart:

```powershell
try {
    $env:FOXTROT_LIVE_TESTS = '1'
    $env:FOXTROT_LIVE_PLC = '127.0.0.1:41700'
    $env:FOXTROT_LIVE_DIR = '<folder with entities.json v2 and .pub of the same build>'
    $env:FOXTROT_LIVE_RESTART = '0'
    .\.venv\Scripts\python -m unittest tests.test_ha_export_live -v
} finally {
    Remove-Item Env:FOXTROT_LIVE_TESTS, Env:FOXTROT_LIVE_PLC, Env:FOXTROT_LIVE_DIR, Env:FOXTROT_LIVE_RESTART -ErrorAction SilentlyContinue
}
```

The option `FOXTROT_LIVE_RESTART=1` also stops the target program and restarts it warm. It belongs only on a dedicated test target where stopping is allowed.
