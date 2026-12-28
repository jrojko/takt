---
title: TaktAutomation and TaktBridge
slug: takt-automation
description: Controlling Mosaic from the command line, building Takt directly in Mosaic, the simulator, uploading to a PLC and tools for agents.
sidebar: { order: 60 }
related: [instalace-nastroju, nastroje-a-mosaic, vscode, nasazeni-na-plc, kompatibilita, reseni-problemu]
sources: [docs/developers/takt-automation.md, TaktAutomation/src/TaktAutomation/Program.cs, TaktAutomation/src/TaktAutomation/ClientCommands.cs, docs/developers/takt-bridge.md, examples/automation/README.md]
---

Mosaic itself does not offer a command line for projects of the K and L series, nor can it read Takt. These two tools add both:

| Tool | What it is | What it is for |
| --- | --- | --- |
| **TaktBridge** | The plugin `TaktBridge.dll` inside Mosaic | Makes `.takt` files available as project sources, runs configured programs (hooks) before a build and accepts commands from the same computer. |
| **TaktAutomation** | The program `TaktAutomation.exe` | The command line, an MCP server for agents, running hooks and installing Bridge. |

The graphical Mosaic window must be running during a build; TaktAutomation can start it itself. The versions of the two tools belong together.

## Building from the repository

You need .NET SDK 10 and, for the plugin, Visual Studio 2022 or newer with C++ tools for x86, the Windows SDK and an installed Mosaic 2026.1. The build reads the plugin interfaces from its `Mosaic.exe`; if it is elsewhere than in the default folder, set its path in the variable `MB_MOSAIC_EXE`. From the root of the repository:

```powershell
cmd /c TaktBridge\build.cmd
```

```powershell
.\TaktAutomation\publish.bat
```

Both files are then in the folder `TaktAutomation\out\publish`. Choose their location beforehand: Mosaic will run `TaktAutomation.exe` directly from there. If you move it, repeat the installation of Bridge.

## Installing Bridge

Close Mosaic and give the folder that contains `Mosaic.exe`:

```powershell
TaktAutomation.exe bridge install --mosaic "C:\Program Files (x86)\Teco\Mosaic 2026.1\Application"
```

**Only** this folder changes: `TaktBridge.dll` and `TaktBridge.json` with the path to `TaktAutomation.exe` are added. The previous version of the plugin stays as `.bak`. Nothing is written to the registry. If the folder belongs to an administrator, Windows asks for confirmation.

| Command or option | Meaning |
| --- | --- |
| `bridge status [--mosaic <folder>]` | The plugin version, the validity of the settings and the Mosaic fingerprint. |
| `bridge uninstall --mosaic <folder>` | Removes the plugin, its backup and its settings. Mosaic must not be running. |
| `--dll <file>` | Installs the plugin from a place other than next to `TaktAutomation.exe`. |
| `--accept-unknown-mosaic` | Allows installation into a Mosaic version that Bridge does not know. |

:::caution[Unknown Mosaic version]
Bridge works with an internal interface of Mosaic and has been verified only with version 2026.1(3). Use `--accept-unknown-mosaic` on a test installation only. Control of the simulator and the PLC stays disabled even with this option.
:::

## Checking the installation

```powershell
TaktAutomation.exe doctor --mosaic "C:\Program Files (x86)\Teco\Mosaic 2026.1\Application" --group C:\Projects\House.mpr
```

`doctor` goes through the running Mosaic, the plugin, the settings, the allowed folders and the project configurations. It ends with code `0` if it finds nothing and `1` if it does.

## Building Takt in Mosaic

The configuration `takt.automation.json` says what to run before a build. For Takt it looks like this:

```json
{
  "schemaVersion": 1,
  "hooks": {
    "beforeCompile": [
      {
        "id": "takt",
        "run": "C:\\Tools\\takt\\bin\\takt.exe",
        "args": ["mosaic-frontend", "FirstCycle.taktproj"],
        "protocol": "taktFrontend"
      }
    ]
  }
}
```

1. Save the file into the folder of the Mosaic project, next to its `.plc`.
2. Allow the folder with your projects. Until you do, Mosaic will not build a project with a hook:

   ```powershell
   TaktAutomation.exe allow-root C:\Projects
   ```

3. Add the `.takt` files to the Mosaic project in the order given in [Compiler, project and Mosaic](/nastroje-a-mosaic/#direct-builds-with-taktbridge).
4. Use **Compile**. Takt errors appear among the Mosaic messages. After a successful build, `takt mosaic-verify` runs by itself.

:::caution[Allow only folders with your own projects]
A hook is an arbitrary program that runs with your permissions during every build. By allowing a folder you allow hooks in all projects under it, including those that someone adds later.
:::

| Command | Meaning |
| --- | --- |
| `allow-root <folder>` | Allows hooks in the folder and below it. |
| `deny-root <folder>` | Withdraws the permission. |
| `roots` | Lists the allowed folders. |

## Configuring hooks

`takt.automation.json` can be in two places, even in both at once. In that case the hooks of the group run first, then those of the project.

| Location | Applies to | Relative paths are resolved from |
| --- | --- | --- |
| next to the `.mpr` | all projects of the group | the group folder: for `House.mpr` it is `House\` |
| next to the `.plc` | one project | the project folder |

There are two events: `beforeCompile` before a build and `afterSuccessfulBuild` after a successful build. `afterSuccessfulBuild` hooks run only after a build from the command line, VS Code or MCP, not after a button in Mosaic.

| Field | Meaning | Default |
| --- | --- | --- |
| `id` | The name of the hook in messages. | required |
| `run` | The program to run. It is run directly, without a command line and without searching `PATH`. | required |
| `args` | An array of arguments. | `[]` |
| `cwd` | The working folder. | the folder from which paths are resolved |
| `env` | Additional environment variables. | – |
| `timeoutMs` | The longest run. After that the program is terminated together with the processes it started. | 30,000 |
| `onFailure` | `fail` stops the build, `warn` only warns. | `fail` |
| `protocol` | How the result is read: `exitCode`, `json` or `taktFrontend`. | `json` |
| `reload` | Patterns of files that Mosaic should reload after a change. | – |
| `projects` | For a group only: which projects the hook applies to. | all |

In values you can use `${groupDir}`, `${projectDir}`, `${env:NAME}` and, after a build, also `${manifestFile}` with a summary of the result. Write a dollar sign as `$$`. An unknown field is an error. One build may have only one `taktFrontend` hook.

- **`exitCode`:** `0` means success. Mosaic shows lines of the form `file(line,column): error CODE: text` as its own messages.
- **`json`:** the program writes its result to the file given in the environment variable `MOSAIC_HOOK_RESULT`. It finds its input in `MOSAIC_HOOK_REQUEST`.
- **`taktFrontend`:** only for `takt mosaic-frontend`.

Hook outputs are in `%LOCALAPPDATA%\TaktAutomation\logs\hooks`.

## User settings

You edit `%LOCALAPPDATA%\TaktAutomation\settings.json` by hand, except for the allowed hook folders. Everything is optional.

```json
{
  "schemaVersion": 1,
  "hooks": {
    "allowedRoots": ["C:\\Projects"],
    "defaultTimeoutMs": 30000,
    "phaseTimeoutMs": { "beforeCompile": 60000, "afterSuccessfulBuild": 120000 }
  },
  "mcp": { "allowedRoots": ["C:\\Projects"] },
  "cli": { "buildTimeout": "300s", "simulatorTimeout": "900s" },
  "plc": { "allowedTargets": ["192.0.2.22:61682"] },
  "language": "en"
}
```

| Key | Meaning | When not set |
| --- | --- | --- |
| `hooks.allowedRoots` | Folders in which hooks may run. | none |
| `hooks.defaultTimeoutMs`, `hooks.phaseTimeoutMs` | The limit for one hook and for a whole phase. | the values from the example |
| `mcp.allowedRoots` | Projects that an agent may change through MCP. | none |
| `cli.buildTimeout`, `cli.simulatorTimeout` | How long to wait for a build and for the simulator. | the values from the example |
| `plc.allowedTargets` | Real PLCs to which uploading is allowed. | none |
| `language` | The language of the messages, `"en"` or `"cs"`. | by the language of Windows |

The messages of the tool and of Bridge are in English or Czech. Without `language`, Czech and Slovak Windows get Czech and all others get English. The environment variable `TAKT_AUTOMATION_LANGUAGE` with the value `en` or `cs` takes precedence. Bridge reads the setting when Mosaic starts. The names and descriptions of the MCP tools are always in English. `doctor` shows the language in use and reports an unknown value.

## Commands

| Command | Meaning |
| --- | --- |
| `instances` | Running Mosaics with Bridge. |
| `info` | The state of Mosaic: the open project, the operation in progress, an open dialog. |
| `start --mosaic <folder>` | Starts Mosaic. Options: `--group <.mpr>`, `--project <name>`, `--dismiss-startup-dialogs` and `--monitor primary`, `secondary`, the number or the name of a screen. |
| `project open <.mpr> [--project <name>]` | Opens a group and a project. |
| `project select <name>`, `project info`, `project close` | Switches to, describes or closes a project. |
| `build [--all] [--changed <file>…] [--no-wait]` | Builds the open project. `--all` corresponds to **Build all**. `--changed` first reloads files changed outside Mosaic. |
| `build for <.mpr> <name>` | Builds a project only if it is the one that is open. It accepts the same options. |
| `build status <buildId>`, `build list [--limit <n>]` | Results of recent builds. |
| `diagnostics [<buildId>]` | Build messages. |
| `editor reload <file>…` | Loads the contents from disk into open editors. **Unsaved changes in them are lost.** |
| `editor current` | Which editor is open in Mosaic, with its `hwnd` and `pid` numbers. |
| `editor restore --editor-window <hwnd> --editor-pid <pid> --instance <id>` | Returns the focus to the editor from `editor current`. The VS Code extension uses it. |
| `cancel <operationId>` | Cancels an operation that allows it. |
| `quit` | Closes Mosaic. |
| `mcp [--verbose]` | The [MCP server](#tools-for-agents-mcp). |

If several Mosaics are running, select one with `--instance <id>`, `--pid <pid>` or `--group <.mpr>`. Limit waiting with `--timeout`, for example `300s`, `5m` or `1500ms`.

`--json` prints a single document `{"schemaVersion", "ok", "command", "result", "error"}`. The result of a build contains, among other things, `buildId`, `outcome`, `diagnostics` and the program size `codeBytes`.

### Exit codes

| Code | Meaning | What to do |
| --- | --- | --- |
| `0` | success | |
| `1` | internal error, for `doctor` a finding | Read the message and the log in `%LOCALAPPDATA%\TaktAutomation\logs`. |
| `2` | incorrect input or several Mosaics | Correct the command, select an instance. |
| `3` | Mosaic not found, unsupported function | Start Mosaic, bring the tool versions into line. |
| `4` | the build ended with errors | Fix the program. |
| `5` | a hook stopped the build | Read its message. |
| `6` | the build passed, the subsequent check did not | Do not upload the program. |
| `7` | waiting timed out, the operation **continues** | Find out the state by ID, do not repeat the command. |
| `8` | interrupted | |
| `9` | the result is uncertain | Check the actual state before you try anything else. |
| `10` | Mosaic is busy, is waiting for an answer in a dialog or has a different project open | Look at Mosaic. |
| `11` | not allowed by the settings or by the target check | The reason is in the message. |

A command that changes something is sent once and is never repeated automatically.

## Simulator

This applies to the K and L series, whose simulator runs inside Mosaic. The project must have the simulator selected in Mosaic; the commands refuse anything else.

The `build` command prints the `<buildId>`. The last command reads the variable `global int count`.

```powershell
TaktAutomation.exe build
```

```powershell
TaktAutomation.exe simulator connect
```

```powershell
TaktAutomation.exe simulator deploy <buildId> --restart cold --method standard
```

```powershell
TaktAutomation.exe simulator read G_count
```

| Command | Meaning |
| --- | --- |
| `simulator status [--operation <id>]` | The state of the connection and the loaded program, or of one operation. |
| `simulator connect` | Turns communication on. Mosaic saves all open files while doing so. |
| `simulator deploy <buildId>` | Uploads the last successful build. If it is already loaded, a cold or a warm restart with `--method standard` only stops it and starts it again. |
| `simulator run --restart <type>`, `simulator halt` | Starts or stops the loaded program. A cold or a warm restart first stops a running program; `none` lets it run on. |
| `simulator read <name>…` | Reads numeric variables by their [names in the map](/nastroje-a-mosaic/#names-in-the-generated-code). It handles integers from 8 to 32 bits and real numbers, but not `bool`, strings or arrays. At most 200 names at a time. |

| Option | Values |
| --- | --- |
| `--restart` (required) | `cold` resets all variables, `warm` keeps retentive ones, `none` resets nothing, so the values of the old program stay in memory. |
| `--method` (required for `deploy`) | `standard` uploads the whole program and stops it during the upload. `online` only finds out that a change at run time is not possible. |
| `--if-online-unavailable` | What to do with `online`: `fail` ends, `standard` uploads the whole program. |
| `--if-program-name-differs` | The PLC contains a program of a different name: `fail` (default) uploads nothing, `replace` replaces it. |
| `--no-run` | The program stays stopped after the upload. |
| `--no-wait` | Does not wait for the result and returns the operation ID. |

## Physical PLC

:::caution[An upload stops control]
A running PLC stops during an upload. First go through the guide [Preparing and uploading to a PLC](/nasazeni-na-plc/).
:::

First add the PLC address to `plc.allowedTargets` yourself. There is deliberately no command for it. Then:

```powershell
TaktAutomation.exe plc status
```

```powershell
TaktAutomation.exe plc deploy <buildId> --target-address 192.0.2.22 --restart cold --method standard
```

The options `--restart`, `--if-program-name-differs`, `--no-run` and `--no-wait` mean the same as for the simulator; `--method` can only be `standard`. The `SendRoot` files are transferred together with the program.

Before the upload it is checked that:

1. the address is in the list of allowed ones,
2. the project in Mosaic points to the same address and has the option "Enable 'Online changes'" turned off,
3. it is the last successful build and its files have not changed since,
4. the central unit that the project is intended for answers at the address. The CP-1001 is supported.

Turn on communication with the PLC in Mosaic yourself. After the upload the tool checks the state of the PLC and the presence of the files from `SendRoot`. It compares the contents only for small files; it cannot download larger ones from a CP-1001. Code `9` means that the result could not be verified: check the PLC before you repeat the upload.

You can stop the program in the PLC and start it again:

```powershell
TaktAutomation.exe plc halt --target-address 192.0.2.22
```

```powershell
TaktAutomation.exe plc run --target-address 192.0.2.22 --restart warm
```

The address and the central unit are checked as for an upload. Turn off communication with the PLC in Mosaic first, otherwise the PLC refuses the command. A restart of a running program stops it for about 5 seconds.

## Tools for agents (MCP)

`TaktAutomation.exe mcp` is an MCP server over standard input and output. For Claude Code, put it into `.mcp.json` in the root of the project:

```json
{
  "mcpServers": {
    "mosaic": {
      "type": "stdio",
      "command": "C:\\Takt\\TaktAutomation\\out\\publish\\TaktAutomation.exe",
      "args": ["mcp"]
    }
  }
}
```

VS Code reads `.vscode/mcp.json` with the same contents under the key `servers`.

| Tool | Inputs | Corresponds to the command |
| --- | --- | --- |
| `mosaic_list_instances` | – | `instances` |
| `mosaic_project_info` | – | `project info` |
| `mosaic_open_project` | `groupPath`, `projectName?` | `project open` |
| `mosaic_close_project` | – | `project close` |
| `mosaic_build` | `all?`, `changedFiles?`, `timeoutSeconds?` | `build` |
| `mosaic_build_result` | `buildId` | `build status` |
| `mosaic_build_diagnostics` | `buildId`, `maxItems?` | `diagnostics` |
| `mosaic_simulator_status` | – | `simulator status` |
| `mosaic_simulator_operation` | `operationId` | `simulator status --operation` |
| `mosaic_simulator_connect` | `timeoutSeconds?` | `simulator connect` |
| `mosaic_simulator_deploy` | `buildId`, `restart`, `method`, `ifOnlineUnavailable?`, `ifProgramNameDiffers?`, `run?`, `timeoutSeconds?` | `simulator deploy` |
| `mosaic_simulator_run` | `restart`, `timeoutSeconds?` | `simulator run` |
| `mosaic_simulator_halt` | `timeoutSeconds?` | `simulator halt` |
| `mosaic_simulator_read` | `names` | `simulator read` |

For all except the first, Mosaic can be selected with `instanceId`, for most also with `groupPath`. An agent may open, build, close and control the simulator only for projects under `mcp.allowedRoots`. Uploading to a real PLC, installing Bridge and changing the allowed folders are not possible through MCP.
