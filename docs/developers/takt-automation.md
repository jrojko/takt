# TaktAutomation: internals

Behaviour that Bridge, the VS Code extension and the tests rely on. The [handbook](../../docs-web/src/content/docs/nastroje/takt-automation.md) describes the use.

CLI and MCP for K-series projects, the host of build hooks and the installer of Bridge. It is published as a single framework-dependent EXE with ReadyToRun. **.NET 10 Runtime (x64) must be installed on the computer.**

[Architecture](architecture.md#decisions-of-the-tools-around-mosaic) describes the reasons and the division of responsibility, [open points](open-points.md#tools) the parts that are not verified.

| Directory | Contents |
| --- | --- |
| `src/TaktAutomation` | the application (`Program.cs` parser and dispatch, `ClientOperations.cs` operations over IPC shared by the CLI and MCP, `ClientCommands.cs` commands (parsing options), `Mcp/` MCP server, `Hooks/` action host, `Config/` configuration, settings and allowed hook folders, `Bridge/` installer, `Commands.cs` allow-root/deny-root/roots/doctor) |
| `src/Mosaic.Client` | the library (net10.0-windows): discovery and selection of an instance, a typed JSON-RPC client (StreamJsonRpc, `NewLineDelimitedMessageHandler`), protocol models, `BuildClassifier`, `DiagnosticsParser`, `ManifestWriter`, `BuildReport` (the form of the result) |
| `tests/TaktAutomation.Tests` | xUnit tests (configuration, variables, allowed hook folders including a junction, the MSBuild format, end-to-end `beforeCompile` and `afterBuild` with `m1tool.exe`; every classification rule, diagnostics, manifest, framing over a fake pipe, selection of an instance, exit codes; M3: `mcp.allowedRoots`, the MCP server in process – the list of tools, rejection of mutations before IPC, a build against a fake Bridge with the same result as the CLI) |

`Mosaic.Client` is the only implementation of the classification: the CLI, MCP and the host in the `afterBuild` phase use it. The CLI and MCP call
the same operations (`ClientOperations`), so the result of an MCP tool has the same form as `result` in the `--json` output of the CLI.

## Build

You need: .NET SDK 10.0.401 (`dotnet`). NuGet packages: `Microsoft.Extensions.FileSystemGlobbing`, `ModelContextProtocol` 2.4.0
(the official C# MCP SDK; the server is created with `McpServer.Create` without the Generic Host), `StreamJsonRpc` 2.26.150 (Mosaic.Client),
xUnit for the tests.

It is published only to `out\publish`, always the current version. No other folders are created for milestones or experiments.
**Mind this:** the `hostPath` of the installed Bridge points to this folder, so Mosaic starts using a new release at once.
Publish only a tested state here.

Run the publishing script from the root of the repository. It saves both `TaktAutomation.exe` and the built `TaktBridge.dll` to `out\publish` and prints the version of the EXE. If Bridge is not built yet, run `TaktBridge\build.cmd` first.

```powershell
.\TaktAutomation\publish.bat
```

The same can be started from PowerShell with `.\TaktAutomation\Publish.ps1`. To update the DLL in the Mosaic installation use `bridge install` separately.

The hook tests need `m1tool.exe` (Visual Studio Community 18 or 2022 with the C++ tools for x86 and the Windows SDK). The [common check](../../verify.ps1) builds and tries it automatically. To run the tests separately from the root of the repository:

```powershell
.\testing\m1tool\build.cmd
if ($LASTEXITCODE -ne 0) { throw 'm1tool build failed' }
dotnet test .\TaktAutomation\tests\TaktAutomation.Tests -c Release
```

## Installing Bridge

`TaktAutomation.exe` is not installed anywhere: `bridge install` writes its current path to `TaktBridge.json` as `hostPath`.
The installer takes `TaktBridge.dll` from its own directory (or from `--dll`).

```powershell
C:\Takt\TaktAutomation\out\publish\TaktAutomation.exe bridge install --mosaic "C:\Program Files (x86)\Teco\Mosaic 2026.1\Application"
```

- it verifies the SHA-256 of `Mosaic.exe` (an unknown hash only with `--accept-unknown-mosaic`; it is written to `acceptedMosaicSha256`);
- it refuses the installation when Mosaic **from this installation** is running or when the directory has a foreign `TaktBridge.dll` (by the version resource);
- it renames its own previous DLL to `.bak`, copies the DLL and writes `TaktBridge.json`;
- **it does not write to the registry**. It asks for elevation (UAC) only for copying, when writing to the directory fails
  (the path for Program Files is implemented but was not tested, because the tests do not install into Program Files).

`bridge uninstall --mosaic <directory>` removes its own DLL, `.bak` and `.json` (Mosaic must not be running). `bridge status [--mosaic]`
prints the version, the validity of the configuration, `hostPath` and the hash of Mosaic.

## Project configuration and allowed folders

`takt.automation.json` can be in two places, in one of them or in both:

| Location | Applies to | Base of relative paths |
|---|---|---|
| next to the `.mpr` group file | all projects of the group; a hook can be limited with the field `projects` | the directory of the group, that is `IXproProjectManager.GetGroupDir` (for `K_group.mpr` the directory `K_group\`) |
| in the project directory (next to `.plc`) | this project only; the field `projects` is an error | the directory of the project |

The base applies to `run`, `cwd` (the default one too), `reload` and to `file` and `reload` in the result of a tool; a file to reload outside
it is ignored. The variable `${groupDir}` means the group directory in both configurations. A project with its own configuration
does not depend on the group it belongs to. If the project lies directly in the folder of the `.mpr` file, it is one and the same file and it applies
as the configuration of the group.

If both exist, the hooks of the group run first and the hooks of the project after them. Both must lie in an allowed folder (otherwise nothing runs),
the limit of the phase is the longer of the two and one build may have only one `taktFrontend` hook. Files of project hooks in the working
directory and in the log have `project@<id>` in their name.

```json
{ "schemaVersion": 1,
  "hooks": { "beforeCompile": [
    { "id": "gen", "run": "tools\\gen.exe", "args": ["--out", "${projectDir}\\generated\\main.st"],
      "timeoutMs": 10000, "reload": ["K_C1_MIX/generated/*.st"] } ] } }
```

Hooks run without a question only when the configuration lies in an **allowed folder** (D-093; the earlier approval `trust` no longer exists).
The list is in `%LOCALAPPDATA%\TaktAutomation\settings.json` in the field `hooks.allowedRoots` (absolute paths of directories).
The configuration, its base directory (of the group or the project) and the project directory must lie under one of the
allowed folders. The final paths of the file system are compared: a junction, symbolic links, `subst` and short 8.3 names
are resolved, letter case does not matter. The list is separate from `mcp.allowedRoots`.

**The default is an empty list, that is no hooks.** A configuration outside the allowed folders stops the build (gate reason
`rootNotAllowed`, classification `rejected`) with a message that says where the configuration is and how to allow the folder. An invalid `settings.json`
stops the build too (`configError`). Editing the configuration or rebuilding a tool requires nothing more.

```powershell
TaktAutomation.exe allow-root C:\Projects
```

```powershell
TaktAutomation.exe deny-root C:\Projects
```

```powershell
TaktAutomation.exe roots
```

`allow-root` accepts only an existing directory and keeps the other contents of `settings.json`. An edit by hand gives the same result:

```json
{ "schemaVersion": 1, "hooks": { "allowedRoots": ["C:\\Projects"] } }
```

Allow only folders with your own projects: every configuration under them runs at every build, including one started through the CLI
or MCP. MCP cannot change the list. An old `trust.json` is ignored and can be deleted. Hooks from the project directory need
TaktBridge **0.5.6** or newer; TaktBridge **0.6.0** no longer has the menu item for approval.

## Action host (`hook --request <file>`)

An internal mode for Bridge. It reads the request, finds the configuration, verifies the allowed folders, runs the hooks of the `beforeCompile` phase one after another
(without a shell and PATH, `ArgumentList`, the environment of Mosaic + `env` + `MOSAIC_HOOK_REQUEST/RESULT`, `MOSAIC_BUILD_ID`), reads stdout/stderr
(1 MiB each at most), watches `timeoutMs` (it ends the process tree with `Kill(entireProcessTree)`) and the limit of the phase (capped at
`gateHardTimeoutMs − 2000`). It evaluates the protocol `json` or `exitCode` (MSBuild lines), the `reload` globs (changed mtime) and `reload`
from the result (only under the base directory of the configuration) and writes the result for Bridge. Exit 0 = `allow`, 1 = `deny`, 3 = a host error.
Reloads of hooks that already finished successfully get to the result even when a later hook or an exhausted phase limit rejects the build.

Messages for the panel have the text `<hookId>[ <code>]: <message>`, an absolute path, a line and a column. Every `deny` has at least one error.

The protocol `taktFrontend` in the `beforeCompile` phase reads diagnostics in the same format as `exitCode`. After a success the command `takt mosaic-frontend <project.taktproj>` saves the list of sources and the common xPRO next to the hook result in the working directory of the given build. The host verifies that each Takt source belongs to the directory of the Mosaic project and passes the output to Bridge. Project files the compiler wrote itself (the PUBLIC mirror, ST declarations and adapters) are listed in the result in the field `generated`; they must be existing `.st` or `.mos` files under the project directory and Bridge reloads them in Mosaic. The protocol requires `onFailure: fail`. [Configuration of the sample](../../examples/vscode/TaktToggle/takt.automation.json)

The `taktFrontend` result can state `"afterBuild": ["…", …]` (1–16 strings; Takt gives `["mosaic-verify", "<project.taktproj>"]`, D-092). In the `afterBuild` phase after a successful build the host then runs the same tool with the same `cwd` and `env` and with these arguments as the step `<hookId>.verify` (protocol `exitCode`, `onFailure: fail`), before the `afterSuccessfulBuild` hooks. A failure gives `integrationFailed/postBuildFailed`, the hooks of the configuration do not run and a deployment rejects the build.

Files in `%LOCALAPPDATA%\TaktAutomation\`: `settings.json` (optional; without `hooks.allowedRoots` no hooks run), `logs\hooks\<buildId>-<hookId>.log`
(the last 200; the values of `env` are not logged), `logs\host-errors.log` (host errors without a result).

### Language of messages

Texts for the user are in English in the code, in a call `Tr("…")` or `Tr($"…")`. The English text is also the key of the Czech translation in `src/Mosaic.Client/TextsCs.cs`. A missing translation shows in English. Bridge has the same solution in `TaktBridge/src/i18n.h` and `texts_cs.h`; its English texts are ASCII only, because some are converted to the Windows code page. `TextsTests` watches that both dictionaries are complete.

The language is set by the variable `TAKT_AUTOMATION_LANGUAGE` (`en`, `cs`), then `language` in `settings.json`, then the display language of Windows (Czech and Slovak give Czech). An invalid value is skipped so that hooks do not fail because of it; `doctor` reports it. Descriptions of the MCP tools are in English only. Machines read only codes and JSON fields, never the text of messages. (D-116)

### The `afterBuild` phase

Bridge starts the host after every allowed build if the group or the project has a configuration. The request contains `facts`. The host:
1. classifies the result of the build (rules 3–11, `BuildClassifier.ClassifyCompiler`); except for `succeeded` it ends without a manifest
   and without hooks (`phaseOutcome: skipped`);
2. writes the manifest to `%LOCALAPPDATA%\TaktAutomation\builds\<buildId>.json`;
3. a GUI build without `guiBoundaryQualified` does not go on (hooks are only for API builds);
4. verifies trust and runs `afterSuccessfulBuild` with the variable `${manifestFile}`; `onFailure: fail` → `phaseOutcome: failed`
   (the classification is then `integrationFailed/postBuildFailed` with `compilerOutcome: succeeded`), `warn` → a warning and it goes on.

## CLI

| Command | Description |
| --- | --- |
| `instances` | instances of Mosaic with Bridge (`InstanceInfo` + state and project) |
| `info` | `instance.status`: state, modal window (class and title), project, active operation and build |
| `start --mosaic <directory> [--group <.mpr> [--project <name>]] [--dismiss-startup-dialogs] [--monitor <monitor>]` | starts `Mosaic.exe`, waits for the pipe (≤ 60 s) and opens the project if given. With `--group` on a verified Mosaic it opens the project (without `--project` the active project of the group) **through the startup window** “Open - Project/Project group”: it writes `<group>\<project>\<project>.plc` as the first item of `HKCU\Software\Teco\Mosaic\1.0\MRUProjects` (as Mosaic does after each opening), verifies the selected row in “Recent projects” (group, project, location), ticks “Do not connect PLC” and clicks OK. Only this way does Mosaic switch the IO configuration mode (IOConfigurator/SelectPlc); through COM it would reject a project of the other mode. When the row does not match, it closes the window (with `--dismiss-startup-dialogs`) and opens the project through COM. `--dismiss-startup-dialogs` closes known startup dialogs. `--monitor` accepts `primary`, `secondary`, a number or a Windows name such as `DISPLAY162`. The main monitor is first, the others are ordered from left to right and, when equal, from top to bottom. |
| `project open <.mpr> [--project <name>]`, `project select <name>`, `project info`, `project close` | project operations. Bridge 0.6.3 rejects a project with another IO configuration mode than the instance has (`info` prints “IO configuration mode”) with `InteractionRequired`/`ioConfigMode` (exit 10) and advises opening the project once by hand in Mosaic. |
| `build [--all] [--changed <file>…] [--no-wait]` | a standard build (= GUI Compile), with `--all` a full build of the current project (= GUI Build all, Bridge 0.6.7; an older Bridge gets the rejection `Unsupported` and nothing is built), waiting, classification, manifest (`mode`: `standard` / `full`). The result contains `codeBytes`, the size of the program code from the window “Compiling” (Bridge 0.6.6; `null` when Mosaic did not show it); the manifest has it at the artifact `program`. |
| `build for <group.mpr> <name> [--all] [--changed <file>…] [--no-wait]` | Builds only the given project. It does not open or switch it. If the chosen instance has another group or project open, the command ends with the error `StaleProject`. With `--changed` it needs a Bridge that supports `build.checkedReload`: on a loading error it returns the path of the file and does not start the build. |
| `build status <buildId>`, `build list [--limit n]`, `diagnostics [<buildId>]` | results from the memory of Bridge (the last 32) |
| `cancel <operationId>` | `operation.cancel` |
| `quit` | `app.quit` and waiting for the end of the process |
| `mcp` | MCP server over stdio (see below) |

Selection of an instance: `--instance <id>`, `--pid <pid>` or `--group <.mpr>`; a single instance is chosen by itself, several instances without
a selector = exit 2 with a list of candidates. `--timeout <duration>` (`300s`, `5m`, `1500ms`; the default is `cli.buildTimeout` from
`settings.json`, otherwise 300 s).

- A mutation is sent **once**. After a lost connection the client only reconnects and goes on calling `operation.get`. A failed delivery of
  a mutation = exit 9 with instructions to verify the state (`info`, `build list`).
- Ctrl+C sends `operation.cancel`, waits 5 s at most and ends with exit 8. When `--timeout` runs out, the operation is not stopped (exit 7
  with `operationId`).
- `build status <buildId>` of an accepted build that still waits in the Bridge queue (no facts, `build.get` = `NotFound`) returns
  `{outcome: "running", phase: "queued"}` and exit 0 if the build is `activeBuildId` or the build of a waiting operation
  (`instance.status.activeOperationId` → `operation.get`). `mosaic_build_result` answers the same.
- Exit codes: 0 success, 1 internal error, 2 invalid input / `InstanceAmbiguous`, 3 `InstanceNotFound` / `Unsupported` /
  connection error / `ProtocolMismatch`, 4 `compileFailed`, 5 `rejected`, 6 `integrationFailed`, 7 waiting ran out,
  8 interrupted / `cancelled`, 9 `unknown` / uncertain delivery, 10 `Busy` / `InteractionRequired` / `GroupOpen` /
  `StaleProject` / `NoProject`, 11 `PermissionDenied`.
- Without `--json`, diagnostics are printed one per line as `[source] file(line[,column]): severity [code]: message`; the
  `problemMatcher` of the sample VS Code task reads this form (`examples/vscode/tasks.json`).
- `--json` prints exactly one document `{"schemaVersion":1,"ok","command","result","error"}`; a build result has the form
  `{buildId, operationId, origin, mode, outcome, reason, compilerOutcome, project, diagnostics, artifact, manifestFile, hooks, durationMs}`.

## MCP server

`TaktAutomation.exe mcp [--verbose]` is an MCP server over stdio. Stdout carries only MCP frames: the transport writes to the
raw stdout, `Console.Out` is redirected to stderr in this mode, where the logs go too (`[mcp time] tool: …`).
The end of the session = closing stdin.

| Tool | Policy | Matches the CLI |
| --- | --- | --- |
| `mosaic_list_instances` | reading | `instances` |
| `mosaic_project_info` (`instanceId?`, `groupPath?`) | reading | `project info` |
| `mosaic_open_project` (`groupPath`, `projectName?`, `instanceId?`) | `groupPath` under `mcp.allowedRoots` | `project open` |
| `mosaic_build` (`instanceId?`, `groupPath?`, `changedFiles?`, `timeoutSeconds?`, `all?`) | the open group under `mcp.allowedRoots` | `build` |
| `mosaic_build_result` (`buildId`, `instanceId?`) | reading | `build status` |
| `mosaic_build_diagnostics` (`buildId`, `instanceId?`, `maxItems?`) | reading | `diagnostics` |
| `mosaic_close_project` (`instanceId?`, `groupPath?`) | the open group under `mcp.allowedRoots` | `project close` |

- The result of a tool = `result` of the CLI (both text and `structuredContent`). An error: `isError: true` and
  `{"error": {"code", "name", "message"}, "result": partial | null}` with the code and name of the CLI error.
- `mcp.allowedRoots` is read at each mutation. The group file must lie inside one of the roots (after normalizing `..`,
  letter case does not matter; relative paths and paths `\\?\…` and `\\.\…` are rejected). An empty list, a missing or invalid
  `settings.json` = all mutations `PermissionDenied` (exit code 11) with instructions. An empty list is checked before
  connecting to Bridge, the group of the open project after `instance.status` and before a mutation is sent. A build sends
  `expected` = the verified project, so Bridge rejects a change of project between the check and the build (`StaleProject`).
  An error in the section `mcp` does not affect hooks or the CLI.
- Mutations are sent once. `mosaic_build` waits `timeoutSeconds` at most (1–86400, the default is `cli.buildTimeout`, otherwise
  300 s); when it runs out it returns `7 Timeout` with `buildId` and the state of the operation, and the build goes on. Cancelling an MCP request
  (`notifications/cancelled`) does not cancel the operation in Mosaic (like a disconnected IPC client).
- MCP does not offer changing the allowed folders (`allow-root`), installation, `start`, `quit`, `cancel` or starting processes or COM.

Sample client configurations (Claude Code `.mcp.json`, VS Code `mcp.json`) and a minimal VS Code task with a `problemMatcher` are
in [`examples/`](../../examples/automation/README.md). The [extension](vscode.md) provides a build from VS Code with results in Problems
(it calls `TaktAutomation --json`).

## Simulator

The K-series PLC simulator runs inside `Mosaic.exe`. All network access goes only to `127.0.0.1:61682`.

| Command | Description |
| --- | --- |
| `simulator status [--operation <id>]` | state of communication, `.PLC`, owners of the port, the loaded build; with `--operation` the state of an operation (after waiting ran out) |
| `simulator connect [--no-wait]` | turns communication on; Bridge first verifies `.PLC` (3/1) and the settings in the memory of Mosaic, the client then IDENT. There is no way to turn it off. |
| `simulator deploy <buildId> --restart cold\|warm\|none --method standard\|online [--if-online-unavailable fail\|standard] [--if-program-name-differs fail\|replace] [--no-run] [--no-wait]` | uploads the **last** successful build; `--no-run` (only with `standard`) stops it after the upload |
| `simulator run --restart cold\|warm\|none [--no-wait]`, `simulator halt` | RUN of the loaded program (only without another build since it was loaded) and HALT |
| `simulator read <name>…` | values by name from the `.map` symbols of the loaded build (SINT, USINT, INT, UINT, DINT, UDINT, REAL, LREAL) |

- **`--restart` is required.** `cold` clears all variables, `warm` keeps `RETAIN`. **`none` clears nothing**, not even
  for a new program, so the values of the old program stay in the registers. With `askrst=0` in `.PLC` the type must match
  `genrst`, otherwise `PermissionDenied`/`restartFixedByProject`.
- **A cold or warm restart of the loaded program in RUN**: Mosaic takes the command as done but restarts nothing. This concerns
  `simulator run` and `simulator deploy --method standard` of the build that is already loaded, which Bridge does not send again. The client
  stops the program first and waits for HALT, also with `--no-wait`. A restart that Bridge would refuse (`restartFixedByProject`,
  `StaleProject`) is refused before the stop. If RUN then fails, the message says that the program was stopped. When
  `operation.simulator.restartApplied` does not confirm the restart, the command (without `--no-wait`) ends with exit 9 and `result.reason` = `restartNotApplied`;
  this check applies to every `deploy` with `standard`. `deploy --method online` never stops the program for a restart.
- **`--method` is required** (0.6.0, Bridge 0.5.0). `standard` uploads the whole program and a running PLC stops during the
  upload. For now `online` only finds out that an online change cannot be made: with `--if-online-unavailable fail` it ends with the error
  `OnlineChangeUnavailable` (exit 10, `result.reasons`) and nothing changes in the PLC, with `standard` it uploads the whole program.
  A successful online change is not supported: in another state of the dialog a person decides. **An online change cannot be forced.**
- **A program of another name in the PLC** (Bridge 0.6.4): after the sending is confirmed, Mosaic
  asks in the dialog “Program names verification” (in Czech „Kontrola jmen programů“). By default Bridge
  answers “No”: nothing is uploaded, the PLC stays in the state before the operation and `deploy` ends with the error `ProgramNameMismatch` (1012,
  exit 10, `result.reasons`: `programNameMismatch` or `actionNameMismatch`). `--if-program-name-differs replace`
  replaces the program (answers “Yes”) and goes on with the usual sequence. A Bridge without the capability `simulator.programNameCheck`
  does not get `replace` (`Unsupported`). The result is also in `operation.simulator.nameCheck` (`reason`, `answer`).
- **The client and Bridge belong together:** a Bridge without the capability `simulator.deployMethod` would ignore `method`, so the client does not
  send it `deploy` (`Unsupported`). An older client gets `InvalidParams` from Bridge 0.5.0.
- **Client checks** (`SimulatorOperations.cs`): `.PLC` from the Bridge state, IDENT through `plc.exe` from the Mosaic installation before
  every mutation, for `deploy` the last build with the result `succeeded` and the SHA-256 of the artifact against the manifest, after `ok` the status
  word (160 RUN, 96 HALT). `plc.exe` runs only with the target `127.0.0.1:61682` and without `PLC_*` variables.
- **A long operation:** it waits `--timeout`, otherwise `cli.simulatorTimeout`, otherwise 900 s. When that runs out, exit 7 with `operationId`.
  The upload goes on and **the client does not repeat it**. Ctrl+C sends `operation.cancel` (it does not stop a running operation) and ends with exit 8.
- **Exit codes:** `cancelled` (a person closed the dialog) = 8; the state after the operation cannot be verified (`unverified`, status word) = 9;
  loss of communication during the operation (`communicationLost`) = 9; `StaleProject`, `Busy`, `InteractionRequired`,
  `OnlineChangeUnavailable`, `ProgramNameMismatch` = 10; `PermissionDenied` = 11 (`simulatorOff`, `simulatorNotVerified`,
  `restartFixedByProject`, `artifactMismatch`), the reason is also in `result.reason`.
- **`programState: "unknown"` after `deploy`** (exit 8 or 9): the state of the program in the PLC is not known, the message claims nothing about the upload
  and `simulator read` does not succeed until you load the build again (Bridge 0.4.3).
- MCP: `mosaic_simulator_status/connect/deploy/run/halt/operation/read`, all only for a project under `mcp.allowedRoots`.

## Physical PLC

The CLI also uploads the program and the `SendRoot` files to a physical PLC on the local Ethernet over UDP.
It is not possible through MCP ([reasons](architecture.md#decisions-of-the-tools-around-mosaic)).

| Command | Description |
| --- | --- |
| `plc status [--operation <id>]` | the target from `.PLC` of the open project, whether it is in `plc.allowedTargets`, the expected IDENT and for an allowed target the IDENT and state of the PLC; with `--operation` the state of an upload (after waiting ran out) |
| `plc halt --target-address <IPv4[:port]>` | stops the program in the PLC |
| `plc run --target-address <IPv4[:port]> --restart cold\|warm\|none` | starts the program that is in the PLC |
| `plc deploy <buildId> --target-address <IPv4[:port]> --restart cold\|warm\|none --method standard [--if-program-name-differs fail\|replace] [--no-run] [--no-wait]` | uploads the **last** successful build. Mosaic transfers the `SendRoot` files with it (`autofiletransfer=1`). |

**Allowed targets** are only in `%LOCALAPPDATA%\TaktAutomation\settings.json`. The user edits the list by hand; there is no CLI command and no MCP tool for it:

```json
{ "schemaVersion": 1, "plc": { "allowedTargets": ["192.0.2.22:61682"] } }
```

Before sending, the client checks in this order:

1. `--target-address` is in `plc.allowedTargets`. The check runs before connecting to Mosaic, so the tool does not contact another address at all.
2. `.PLC` of the project has the same target (`connection=2`, `mosaicplc=0`, `networksel=1`, `iptcp=0`, `isdyn=0`, `ipaddr`, port) and online changes off (`onlinechngs=0`, in Mosaic the option “Enable 'Online changes'”).
3. The build is the last successful build of the project and its artifact matches the manifest.
4. `plc.exe ident` matches the CPU of the project. The CPU is given by `ProductName` of the central unit in `IOConfigurator\CONFIG.XML` and `#useoption CPM` in `.mak`. Only the CP-1001 of the L series (`CP1001L`) is qualified so far.

Bridge then verifies `.PLC` and the address in the memory of Mosaic. Communication with the PLC must be on in Mosaic; Bridge does not turn it on (`plcOff`).

- Bridge handles the dialogs as for the simulator: sending (D1), the check of program names (D5), the warning before a running PLC is stopped (D4) and the type of restart (D2). It leaves another dialog to a person and the result is unverified.
- **A running PLC stops during the upload.** `--method` is required and `standard` is the only choice for a physical PLC.
- After `ok` the client reads IDENT and the state from `plc.exe info` again (`run`, with `--no-run` `halt`) and checks `SendRoot`. Every file must be in the PLC. It downloads and compares files up to 220 B. Larger files cannot be downloaded from the CP-1001 through `plc.exe`, so it verifies only that they are present.
- The exit codes are the same as for the simulator. 11 means a rejection with the reason in `result.reason`: `targetNotAllowed`, `targetMismatch`, `targetNotVerified`, `onlineChangesEnabled`, `identMismatch`, `identNotVerified`, `plcOff` or `artifactMismatch`. 3 means `Unsupported` (an old Bridge, `cpuNotQualified`). 9 means an unverified state after the upload (state of the PLC or `SendRoot`).

`plc halt` and `plc run` check the target by points 1, 2 (without online changes) and 4 and then call `plc.exe`; Bridge does not take part. Measured on a CP-1001 on 27 December 2026:

- The PLC serves one programming connection and keeps it for 5 s after `plc.exe info` or a control command; `ident` and `getsw` do not take it. The client repeats only a command refused for this reason, for 7 s, because the PLC did not execute it. Mosaic with its communication on holds the connection all the time: exit 11, `plcChannelHeld`.
- A cold or warm restart sent in RUN ends with success and restarts nothing. A running program is therefore stopped first, for about 5 s. If the restart then fails, the PLC stays in HALT and the message says so (exit 9).

An example for a test CP-1001 (the project `C:\Projects\CP1001.mpr`, built with `build --all`):

```powershell
TaktAutomation.exe plc deploy <buildId> --target-address 192.0.2.22 --restart cold --method standard --if-program-name-differs replace
```

## doctor

`doctor [--group <group.mpr>] [--mosaic <directory>]` checks the running Mosaic (path, hash, elevation), instances with a Bridge
pipe and Mosaic processes without a pipe, the installation of Bridge, `settings.json`, `hooks.allowedRoots`, the validity of the configuration of the group and of the projects in the group that have their own one, whether they lie in an allowed folder, and the last
Bridge logs with the state `active/inactive`. Exit 0 = no problems, 1 = problems found. All commands support `--json`
(one document on stdout, text on stderr).
