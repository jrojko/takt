# Export catalog and outputs for the web and Home Assistant

**State: implemented and verified on F2, K and CP-1001 (D-092, D-094).** It describes the files made from the export model (D-088 to D-091):
the catalog `<name>.export.json`, the listing `<name>.export.txt`, the web templates and bindings in `www/` and `entities.json` version 2.
The catalog is the only source. The other files are its cuts for one client. The Web Designer takes the bindings from the catalog too. New projects use contracts; the historical fields of the catalog remain in use for the original export.

## What is created when

| Step | Who | Files |
|---|---|---|
| `takt build`, `takt mosaic-frontend` | the compiler | `<name>.layout.json`, `<name>.export.json` without addresses (`"resolved": false`), `<name>.export.txt`; it deletes the web files and `entities.json` v2 of the previous build |
| compilation by Mosaic | Mosaic | `Sysgen/<NAME>.map` (addresses), with MosaicL `Sysgen/<NAME>.lst` (build number) |
| `takt mosaic-verify` | the gate after compilation | verifies the layout and the catalog against the map, fills the addresses in the catalog (`"resolved": true`), writes `www/TK*.XML`, `www/TKBIND.JS` and `entities.json` v2; with `"export": { "webDirectory" }` it copies the web files there too, with `"haDirectory"` it writes `ENTITIES.JSN` (and `VAR.PUB`) for HA (D-095) |

Only the map knows the addresses, so before Mosaic the catalog carries only offsets. When the gate fails, the catalog stays without addresses and the files
`www/` and `entities.json` v2 disappear: a client has no addresses that would not match the program in the PLC.

## The gate and blocking the upload

`takt mosaic-verify <project.taktproj> [--map file.map] [--listing file.lst] [-o folder] [--name name]`. Without
`--map` it takes the map from the request of the TaktAutomation hook (`MOSAIC_HOOK_REQUEST`, folder and name of the project). Checks:

1. the layout rule (D-075) against the map – the same checks as `tests/Integration/layout_verify.py`, but in C#, so
   a build does not need Python: the mirror of `[Public]`, the roots and segments of the export, `full` blocks and their instance layout,
   properties, command mailboxes;
2. the catalog and `layout.json` come from the same run of Takt (`layoutHash` = SHA-256 of the file `layout.json`);
3. the map is not older than `layout.json` (Mosaic compiled this build);
4. the build number from the listing must equal the revision in the catalog. An explicitly given path `--listing` must exist. Without a listing (the Mosaic window does not write one, so always for K and L) the number is read from the sources that Mosaic compiled, `Sysgen/*.mas`; the newest file with a number decides and another revision is an error. If `<PROJECT>.prg` of the same compilation does not contain the number, the gate only prints a note, because the format is not documented. If there is no number to compare, the verification against the map continues and the gate prints that it did not check the revision (D-125);
5. the roots `TaktExport`, `TaktCommand` and `TaktRevision` (`UDINT`) have the expected extent in the map;
6. if the file `VAR.PUB` is published to the HA folder, the address, register and type of every used symbol including `TaktRevision` must match the map.

An error is TK5021 (format `file(1,1): error TK5021: …`, code 1). The gate is part of the existing chain:

- **TaktAutomation:** `takt mosaic-frontend` (the hook `taktFrontend` in the phase `beforeCompile`) gives in its result
  `"afterBuild": ["mosaic-verify", "<project>", "--require-catalog"]` when the project has a catalog. With constant offsets alone it uses `--require-layout`. In the phase
  `afterBuild` the host runs the same `takt` with the same folder and environment (protocol `exitCode`, `onFailure: fail`) before
  the `afterSuccessfulBuild` hooks of the configuration. A failure = phase `failed`, classification `integrationFailed/postBuildFailed`;
  deployment to the simulator refuses the build and the hooks of the configuration do not run. Nothing is added to the configuration.
- **Integration tests:** `Run-Integration.ps1` runs `mosaic-verify` after `layout_verify.py` (F2 compilation only, F2 with a test, K/L).

A build from the GUI goes through the phase `afterBuild` only with the profile `guiBoundaryQualified` (M5), otherwise the gate does not run after a compilation from the GUI.
Bridge does not catch a program that the Mosaic GUI uploads directly to the PLC. There the revision gives the protection: a client with a catalog of another
revision does not send a command, and the PLC rejects a command with another revision (result 2, D-090).

## `<name>.export.json`

UTF-8 without BOM, LF, indentation 2, camelCase keys, a missing value is `null`. The output is deterministic: the same input gives
the same bytes. A reader must reject another `schema` or `schemaVersion` (`ExportCatalog.Parse` throws `InvalidDataException`).

| Key | Meaning |
|---|---|
| `schema`, `schemaVersion` | `"takt-export"`, `1` |
| `project`, `target` | name of the project, target (`F2`, `K`, `L`) |
| `revision` | `TaktRevision` of the build, 8 hex digits (D-039) |
| `layoutHash` | SHA-256 of the file `layout.json` from the same run |
| `resolved` | `true` when the gate has filled in the addresses |
| `strategy` | default strategy of the project |
| `homeAssistant` | `{ controllerId, name }` of the controller in HA |
| `plc` | the symbols `revision` (`TaktRevision`, `UDINT`), `export` (`TaktExport`), `commands` (`TaktCommand` or `null`): `{ symbol, type, size, address }` |
| `segments[]` | `{ name, period, offset, headerSize, dataLength, size, instances, address, dataAddress }`; `offset` from the beginning of `TaktExport` |
| `types[]` | `{ type, profile, strategy, strategySource ("project" \| "type"), instances, instanceSize, addressBytes }` |
| `devices[]` | **logical identity**: see below |
| `layout` | **physical placement**: `properties[]` and `blocks[]`, see below |
| `commands` | commands of this build or `null`: see below |

**Devices** (`devices[]`) – stable between builds until the source of the device changes: `path` (path of the instance,
`House.rooms[1]`), `type`, `profile`, `strategy`, `targets` (`web`, `ha`), `web` (`{ id, name }` or `null`), `ha`
(`{ id, name, platform, deviceClass }` or `null`) and `members[]`: `{ name, kind (status | control | command), member,
type, value (bool | integer | real), unit, min, max, read, write, parameters }`. `parameters[]` (`{ name, type, value,
min, max }`) belongs to `[Control]` (one parameter `value`) and `[Command]` (parameters of the method); `[Status]` has `null`.

**Placement** (`layout`) – changes with every change of the layout:

- `properties[]`: `{ device, property, segment, type, offset (from the beginning of the segment data), bit, size, storage (field | fieldcopy |
  getter | port), strategy, address }`;
- `blocks[]` (declarations with the strategy `full`): `{ declaration, devices, type, segment, offset, elementSize, count, size,
  addresses (offsets of pointers in one instance; a client must not interpret them), address }`.

**Commands** (`commands`) – the id is valid only for this revision: `mailboxSize`, `arguments` (number of `argN`), `results` (code →
number: `none` 0, `ok` 1, `revision` 2, `unknown` 3, `argument` 4, `range` 5, `value` 6), `mailboxes[]` (`{ client,
offset, members[]: { name, type, offset, address }, address }`, order `ha`, `web`) and `table[]` (`{ id, device, name,
kind, clients }`).

A client joins a property of a device with its placement by the path of the device (`path` / `device`) and the name of the property (`members[].name` / `layout.properties[].property`). The identity (`devices`) does not change between builds even when
offsets move and command ids change (the test `Logical_devices_do_not_change_when_command_ids_and_offsets_do`).

### The logical catalog of contracts

Projects with `[Expose]` add the object `contractCatalog` to `<name>.export.json`. The keys in `contracts` are stable identifiers of the external definitions. `instances` contains the identities of instances, their entities and the bindings by contract keys. A property has its source in Takt, the read period, the access and the resulting metadata of the value. A command carries the source of the method or write and ordered parameters. `groups` contains the identifiers of the members of a group in the order of declaration and the commands available on all its members.

The binding `placement` carries the segment, offset, size and address of the value after verification against the Mosaic map. `writeCommand` and `commandId` are command numbers of this build. The web bindings carry the whole `contractCatalog`. The cut for Home Assistant writes the supported entities under `devices`, with a stable key derived from the instance and the local key of the entity. The item `device_id` groups the entities of a marked component.

An instance in the catalog does not have to be a declaration of the program. `[Expose("s101", Name = …, Area = …)]` before the initializer of an element
of a component array or of a nested component member (D-099) adds an instance with its own path (`House.lights[37]`,
`House.ground.porch`). The identity is the explicit id from the attribute, not the index, so neither reordering the rows of a table nor a change of the path
changes the key in HA. An instance with such an attribute is always `split`. `[Slow]`, `[Fast]` and `[Split]` are written for it in the same
attribute section. The checks cover duplicate ids in the whole project, a missing id, an instance without contract entities and
`[Expose]` both on the declaration of an array and on its element.

An entity carries `clients` (`["web", "ha"]`, or only `["web"]`). A contract attribute with `Clients = "web"` (D-100) limits
the entity to the web: the cut for Home Assistant leaves it out and the PLC dispatcher rejects its commands from the HA mailbox with the result
`unknown`. A contract without an HA domain always has `clients` only `web`.

A command has at most six arguments `LREAL`, each in one field. An enumeration is passed as a number verified against the allowed codes.
Time of day, date, date with time and an interval use whole milliseconds, for calendar values from the local epoch 1970-01-01.
Strings are read-only in the export. The source example of a library of your own is [ContractDemo](../../examples/contracts/ContractDemo.taktproj).

## `<name>.export.txt`

A diagnostic listing in English. It contains the segments (period, header, data, read length, number of devices and properties, size
in Base64, bytes per second when read once per period of the mark), the limits of the web (variables, 8,192 B per page) and of EPSNET
(246 B per frame). Then the types (strategy and where it comes from, instance size, pointer bytes, transfer, estimate of the other strategy),
the devices (transferred bytes, values, helper fields, pointers, materialized copies, the estimate `~other`) and the commands. One line goes to the
build log: `export: N device(s), … revision …`.

## Web files (`www/`)

XML templates (windows-1250, CRLF) for the web server of the PLC, names 8.3. The fields are named by the address:
`__R<byte>_<TYPE>_<format>`, format `u` for unsigned integers, `d` for `SINT`/`INT`/`DINT`, `f` for `REAL`/`LREAL`; a bit is
`__R<byte>.<bit>_BOOL_i`. `TIME` is named as `DINT`, `TIME_OF_DAY` as `UDINT` (ms), `DATE` and `DATE_AND_TIME` as `LREAL` (s).
Every template also carries the program fields: `TaktRevision`, `S2` (bit 2 = RUN), `S70..S73` (they change with every upload) and `S4` (cycle counter) (D-107).

| File | Contents |
|---|---|
| `TKD<n>.XML` | one segment: `<DATA NAME="__R<address>_UDINT_u" VALUE="0" ML="<length>" />` and the revision input |
| `TKDATA.XML` | all segments in one page when there are at least two and they fit in 8,192 B |
| `TKRUN.XML` | only the program fields; a direct command verifies the program here and sends its POST to the same page (D-107) |
| `TKCMD.XML` | only when the program has a command for the dispatcher: the fields of claims, commands and confirmations of all web mailboxes and the revision |
| `TKBIND.JS` | `window.TaktExport = { … }`: `contentHash`, `program` (the program fields), the schema `takt-web` 1, `revision`, `revisionField`, templates, segments with the field `DATA`, web devices with `members[]` (properties with placement and commands with ids and parameters), `commands.protocol` 2, `leaseMilliseconds`, `mailboxes[]` and `results`; the default form is compact (see below) |
| `TKREV.JS` | `window.TaktRevision = "<revision>";` and `window.TaktBindings = "<contentHash>";`; the page reads it without a cache and then takes `TKBIND.JS?v=<contentHash>` from the browser cache. The fingerprint also covers addresses, which the revision does not know (D-107) |
| `TKBIND.GZ` | `TKBIND.JS` in gzip (without a name and time in the header, deterministic). The web server of the PLC does not compress; the page unpacks it through `DecompressionStream`, without it or without the file it loads `TKBIND.JS` (D-102) |

**The form of `TKBIND.JS`.** `"export": { "webBindings": "compact" }` (default) writes only what the page reads: without indentation, without
`null` values and empty `options`/`features`, without entities only for other clients (D-100) and instances that stay empty because of it,
without the HA fields (`haDomain`, `stateClass`, `clients`), without `source` of properties and commands, without `device`, `property`, `storage`
and `strategy` in the placement; of the contract definitions only the used contracts remain, with `attribute`, `name` and `write` of commands.
A client reads a missing field as `null` or empty. `"full"` (or `takt mosaic-verify --web-bindings full`) writes the whole
indented cut for debugging. The option does not enter the compilation and the revision does not depend on it. With TaktDumL: 1,005 kB → 239 kB (D-101).

**The way to the PLC (block 6).** The optional item of `.taktproj` `"export": { "webDirectory": "SendRoot/WWW" }` (a path relative to the project)
gives the folder to which `mosaic-verify` copies the generated files after a successful check (`TK*.XML`, `TKBIND.JS`, `TKBIND.GZ`, `TKREV.JS`). Other files
in the folder (a page written by hand) stay. A new build and a failed gate remove the generated files there too. Mosaic
with `autofiletransfer=1` sends newer files from `SendRoot` when the program is uploaded to the PLC (`SendRoot/WWW` → `//WWW`).
With the item `"web"` the gate also packs the pages of the web there (`TKLIVE.*`, `TKSTYLE.CSS`, images, `INDEX.HTM`; D-111).
The item does not enter the compilation and the revision does not depend on it. Example: the [pilot](../../examples/CP1001Projects/ExportPilot/README.md).
In the same way `"haDirectory": "SendRoot/TAKT"` gets `entities.json` version 2 as `ENTITIES.JSN` and, with entities of version 1,
the `.pub` of the build as `VAR.PUB` (names 8.3); Mosaic sends them to `//TAKT`, where the HA integration reads them (D-095).

The page first reads the revision (`revisionField`). When it differs from `TKBIND.JS`, **or when the field is missing in the response**,
it decodes nothing and sends no command. A build with another layout has the revision at another address, that is, under another field name
(D-094). A claim is a separate POST of the field `claim`. After it is granted, one POST of the whole command follows (X20).

## The path of a command

`commands.table[]` carries for each command either `direct` (symbols of the targets, after `mosaic-verify` also the register, address and bit), or `dispatchReason`
with the reason why the command needs the dispatcher. The dispatcher knows only commands with a reason and they have the lowest numbers; a direct command has no code in it (D-107).
When no command needs the dispatcher, the program has no mailboxes either and `commands` is missing in the web bindings. The listing `*.export.txt` shows the same in a table and the counts by reasons. `mosaic-verify` looks for
the targets in the map and for globals declared through `AT` in the `.pub` of the same build. Another type, a gap between values and a target that is neither in the map nor
in `.pub` (missing `{PUBLIC}`, an outdated `.pub`) stop the build. `{PUBLIC}` at the output or `[Checked]` at the command helps.

**A direct command in the web bindings** (a property or a command of an entity): `direct[]` in the order of memory, `field` is the name of the field and with it either `value`
or `parameter`. It has neither `writeCommand` nor `commandId`. The client checks the values in advance by the type in the field name, because the server silently skips an invalid field
and writes the others. Then it loads `TKRUN.XML`, verifies RUN, the revision and the identity from the time the bindings were loaded, and sends all fields in one POST.
It does not repeat an uncertain POST.

## `entities.json` versions 2 and 3

A cut of the catalog for the HA integration (`TaktHA`, block 6). It is created only with HA profile devices. Otherwise
`entities.json` version 1 stays unchanged (D-034, symbols from `.pub`). Keys in snake_case:

- `schema_version` 3 when at least one command has `direct`, otherwise 2; `revision`, `controller_id`, `name`;
- `plc.revision` (`symbol`, `register`, `address`, `type`);
- `segments[]` (`name`, `period`, `address`, `size`, `mark_address`, `data_address`, `data_length`);
- `reads[]` (`register`, `address`, `length`, `segments`): EPSNET read blocks. No block is longer than `max_read` (246 B),
  no property crosses the border of a block and contiguous segments are read together. `max_frames_per_datagram` = 5 (one UDP
  datagram carries up to 5 reads);
- `devices[]` (`id`, `name`, `platform`, `device_class`, `path`, `profile`):
  - `properties{}`: `type`, `value`, `segment`, `address`, `bit`, `size`, `read`, `write`, `unit`, `min`, `max`, `command`,
    `parameters`;
  - `commands{}`: `command`, `parameters`;
- `input_blocks[]` (D-105, only when the program has `[Input]`): `id`, `name`, `register`, `address`, `size`, `mark_address` and `values[]`
  (`name`, `type`, `value`, `unit`, `min`, `max`, `step`, `options`, `address`) in the order of memory. The counter `mark_address` lies right
  after the values. A client reads RUN, `TaktRevision`, `S70..S73` and the counter, then sends all values and the counter + 1 in one write.
  `S70..S73` must match the state at the download of the catalog, because Mosaic assigns the addresses and the revision does not cover them;
- `direct` at a property with `command` or at a command (D-106, only when it can be written directly): `register` (`R` or `Y`), `address`, for `BOOL`
  `bit`, and `values[]` in the order of memory: `type` and either `constant` or `parameter` (name of the argument). The values lie right after each other and form
  one write. Before the write the client reads RUN, `TaktRevision` and `S70..S73` and checks the type and range itself. A command without `direct` belongs to the
  mailbox. In version 3 a direct command has `command: null`, because the dispatcher does not know it (D-107). TaktHA
  reads versions 1, 2 and 3. A client that does not know the version rejects the catalog; without entities of version 1 it finds in `VAR.PUB` a text with the required version instead of symbols;
- the HA `mailbox` (`register`, `address`, `size`, `arguments`, `members{}` with `address` and `type`, `protocol` 2) or `null`, `results`;
- `entities[]`: entities of version 1 (`[HaLight]` on `state`, `[HaSensor]` …) unchanged, so that the new integration can
  still serve them.

### Command protocol 2

The mailbox has in the order of memory `ack, result, boot, ticket, owner, since, ackTicket, ackToken, claim, epoch, grant, token, rev, cmd, arg1 … argN, seq`.
`ack, result, cmd, seq` are UINT, the arguments LREAL, the others UDINT. The size is 52 + 8 × N bytes (1 to 6 fields).
The program, the catalog and the clients must be updated together.

1. Verify the revision of the PLC before a write. HA uses its own mailbox without a claim. The web chooses a free mailbox from `commands.mailboxes`.
   `"commands": { "webMailboxes": 2 }` in the root of the project sets their number, the allowed range is 1 to 6.
2. The web writes a random nonzero token to `claim` and waits until the PLC returns it in `owner`. On a collision it may try another mailbox.
   A claim is valid until the first command is processed, at most 3000 ms from the grant. The PLC watches the time.
3. With `seq = ack` and an empty input write in one transfer `epoch = boot`, `grant = ticket`, `token` (HA makes its own),
   `rev`, `cmd`, the arguments and finally the new `seq` (after 65535 comes 1). The PLC serves HA first, then the web in the order of mailboxes.
4. A result belongs to the client only when `boot, ackTicket, ackToken, ack` match the sent `epoch, grant, token, seq`.
   The PLC discards a foreign or late input with an invalid identity without changing the confirmation. After sending, an uncertain command is not repeated.
   The token distinguishes concurrent clients. It is not an authentication credential. The run identifier derived from the PLC clock can repeat if the time repeats.

After a confirmed command the client compares the segment values even with the same mark, because the mark grows only at the end of the period (D-094).

[Decision D-092](design-decisions.md#d-092-the-catalog-and-the-gate-after-a-mosaic-build),
[catalog](../src/Takt.Compiler/Exports/ExportCatalog.cs), [listing](../src/Takt.Compiler/Exports/ExportReport.cs),
[web](../src/Takt.Compiler/Exports/WebExport.cs), [HA](../src/Takt.Compiler/Exports/HaExport.cs),
[gate](../src/Takt.Interop.Mosaic/ExportVerification.cs), [tests](../tests/Takt.Tests/CodeGen/ExportCatalogTests.cs),
[run-time test](../tests/Integration/test_exportcatalog.py).
