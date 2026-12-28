---
title: VS Code
slug: vscode
description: The Takt Workbench extension for Mosaic projects, Structured Text, xPRO and Takt, from editing to the upload to a PLC.
sidebar: { order: 40 }
related: [instalace-nastroju, prvni-projekt, nastroje-a-mosaic, takt-automation, simulator-a-hledani-chyb, nasazeni-na-plc, diagnostika-taktu]
sources: [TaktWorkbench/README.md, TaktWorkbench/package.json, docs/developers/vscode.md, examples/vscode/Simulation/README.md, TaktCompiler/docs/language-constructs/E09-vscode-dependency-graph.md]
---

The **Takt Workbench** extension turns VS Code into an environment for Foxtrot programs. It works with ordinary Mosaic projects, with projects that use Takt, and with Takt alone. It finds out from the contents of the folder what you have opened, and offers only what makes sense there.

## What you need

| You want to | You need besides VS Code |
| --- | --- |
| Browse projects, edit `.st`, `.mos` and `.takt` | nothing |
| Build, run in the simulator, upload to a PLC | Mosaic and [TaktAutomation with TaktBridge](/takt-automation/) |
| Build a Foxtrot 2 project without Takt | Mosaic is enough; its compiler MosaicL is used when TaktAutomation is missing |
| Check Takt, get completion and the graph | the compiler [`takt.exe`](/instalace-nastroju/) |

If you do not use Takt, you do not need its compiler, and the extension will not mention it.

## Installation

1. Install [VS Code](https://code.visualstudio.com/Download) 1.100 or newer.
2. In the **Extensions** view, choose [**Install from VSIX…**](https://code.visualstudio.com/docs/configure/extensions/extension-marketplace#_install-from-a-vsix) and select `takt-workbench-<version>.vsix`.
3. Open the folder with the project by **File → Open Folder…** and confirm that you trust it. In restricted mode you can browse and edit, but no program is started.

The **PLC** icon in the activity bar opens two views. **Projects** shows the projects of the folder. **Tools** shows which Mosaic, TaktAutomation and Takt compiler were found and where.

### Settings

You usually do not have to set anything. Mosaic is looked up among the installed ones, TaktAutomation at the Mosaic where you installed TaktBridge and then in `PATH`. The Takt compiler is the one from `takt.automation.json` of the project, otherwise the one in `PATH`. If you fill in a path, it always wins.

| Setting | Meaning |
| --- | --- |
| `taktWorkbench.mosaic.path` | The absolute path of the `Application` folder with `Mosaic.exe`. |
| `taktWorkbench.automation.path` | The absolute path of `TaktAutomation.exe`. |
| `taktWorkbench.mosaic.startupMonitor` | Where to open Mosaic: `primary`, `secondary`, the number or the name of a screen. Empty keeps the usual place. |
| `taktWorkbench.takt.compilerPath` | The absolute path of `takt.exe`. |
| `taktWorkbench.takt.codeLens` | Shows calls, events and call depth above Takt declarations. On by default. |

The language of the extension follows the language of VS Code; it has English and Czech.

## Projects

Open the folder with the `.mpr` group, a folder above it, or the folder of one project; the group is found up to two levels above it. A folder or a workspace can contain several groups and Takt projects at once. A `.taktproj` that belongs to a Mosaic project is shown under that project, not a second time.

Commands work with the **active project**. It is the project of the file you are editing; for other files it is the last one used. The status bar shows it together with its target, for example `House · simulator`. Click it to choose another one.

## Commands

The commands are in the command palette under **PLC**, the most common ones also in the status bar and beside a project in the **Projects** view.

| Command | What it does |
| --- | --- |
| **Build** | Saves changes and builds the active project. A Mosaic project is built by Mosaic including Takt, a separate `.taktproj` by the Takt compiler to xPRO. The shortcut is Ctrl+Shift+B. |
| **Check Takt Project** | Checks the Takt project of the active file without building. A `.takt` file without a project is checked on its own. |
| **Run in Simulator** | Builds the project and uploads it to the simulator with a **cold restart**, so all variables are reset. Only the K simulator is supported, and it serves one running Mosaic at a time. |
| **Stop Simulator (HALT)**, **Start Simulator Program (RUN)…** | Stops the program in the simulator and starts it again, with the restart you choose. |
| **Upload to PLC…** | Builds the project and after your confirmation uploads it to a [real PLC](#upload-to-a-real-plc). |
| **Stop PLC (HALT)…**, **Start PLC Program (RUN)…** | Stops or starts the program in a [real PLC](#halt-and-run-of-a-real-plc) after your confirmation. |
| **Show Simulator or PLC State** | The mode and the uploaded program. |
| **Open in Mosaic** | Opens the project in Mosaic and starts Mosaic if necessary. |
| **Show Dependency Graph** | The [graph](#dependency-graph-and-sequence) of a Takt project. |
| **Open Project Group…**, **Select Project…**, **Refresh Projects and Tools**, **Show Output** | A group outside the folder, the active project, a new search for projects and tools, a detailed log. |

**Run in Simulator** is offered for a project that has the simulator selected in Mosaic, **Upload to PLC…** for a project with a fixed IP address. The target is changed in Mosaic, so the two buttons are never offered for the same project.

### Errors

Errors of Mosaic and of the Takt compiler are in the **Problems** panel; a click opens the line. An error is there once, even if both the editor and the build report it. When you fix a line, the message of the last build disappears from it. Look up the `TK…` numbers in the [diagnostics catalog](/diagnostika-taktu/).

### Your own tasks

A project can have a task in `.vscode/tasks.json`, for example to choose the default build:

```json
{
  "version": "2.0.0",
  "tasks": [
    { "type": "plc", "action": "build", "project": "House/Main/Main.plc", "group": { "kind": "build", "isDefault": true } }
  ]
}
```

`action` is `build` or `check`. `project` is a `.plc`, `.mpr`, `.taktproj` or `.takt` file relative to the opened folder. A `.taktproj` given directly is translated only to xPRO, even if it belongs to a Mosaic project.

## Upload to a real PLC

The upload uses [`plc deploy`](/takt-automation/#physical-plc) of TaktAutomation with all its checks. Prepare it once:

1. In Mosaic, set the project to the Ethernet connection with a fixed address and turn online changes off.
2. Add the address to `plc.allowedTargets` in `settings.json` of TaktAutomation. The extension never does that for you; for an address that is not allowed it says what to add.

Before an upload, open the project in Mosaic and turn on communication with the PLC in it. The extension never turns it on; without it the upload is refused and nothing is sent.

**Upload to PLC…** then goes like this:

1. It verifies that the address is allowed, online changes are off and the PLC of the expected type answers.
2. It builds the project.
3. You choose a warm restart, which keeps RETAIN variables, or a cold restart, which clears everything.
4. A window shows the address, the type and the mode of the PLC, the program, the build and the restart. The upload starts only after you confirm it. If a program with a different name runs in the PLC, you confirm its replacement once more.

:::caution[The PLC stops during the upload]
Outputs can change while the program is being replaced. Upload only when the connected devices can stand it.
:::

Currently only the CP-1001 can be uploaded to. Upload to other central units in Mosaic.

### HALT and RUN of a real PLC

**Stop PLC (HALT)…** and **Start PLC Program (RUN)…** work with the program that is already in the PLC; they do not build or upload anything. The address must be allowed and the project open in Mosaic, as for an upload. A window shows the address, the type and the mode of the PLC and what will happen, and nothing is sent before you confirm it.

- **Turn off the communication with the PLC in Mosaic first.** The PLC accepts these commands from one connection only, and Mosaic holds it.
- A warm or a cold restart of a running program stops it first, for about 5 seconds.
- After HALT the program controls nothing until you start it again.

## Structured Text and xPRO

In a folder with a Mosaic project, `.st` files open as **Mosaic Structured Text** and `.mos` files as **Mosaic xPRO**. The setting `files.associations` has precedence. Both have highlighting, folding and comments. For Structured Text there is also:

- the outline of a file and **Go to Symbol in Editor**,
- **Go to Definition**, hover and completion for functions, blocks, types, variables and members from the sources of the project,
- snippets and **Format Document**, which writes keywords in capitals.

The extension reads only the sources of the project. It does not know the contents of `.mlb` libraries; errors are reported by the build.

A file that Mosaic would read incorrectly has a warning with a quick fix: one with LF line endings, which Mosaic compiles as empty, and UTF-8 without a byte order mark. An existing file in Windows-1250 is opened and saved in that encoding.

## Takt

- The semantic check runs while you type, with the saved configuration, libraries and catalogs of the project.
- **Trigger Suggest** shows the names visible at the given place. After a dot it offers members of an object, a namespace or an enumeration, or IEC symbols. For calls you see the signature.
- For web and Home Assistant attributes, profiles, properties, segments and members of contracts are offered too, including your own libraries.
- Inactive preprocessor branches are dimmed by the target and symbols of the project. If a source belongs to several projects, they are not dimmed.

The final word is always given by **Check Takt Project** or **Build** on the saved files.

### Dependency graph and sequence

**Show Dependency Graph** analyzes the project if necessary and opens the graph. You can get the same data without the editor:

```powershell
takt check FirstCycle.taktproj --dependency-graph dependencies.json
```

| View | What it is for |
|---|---|
| **Instances** and **Types** | A tree of instances, their bindings and declared types. A reference binding does not prove the direction of data flow. |
| **Calls**, **Events**, **Cycles** | Statically known calls, user events and cycles in the graph. Narrowing by scope and filters makes orientation easier. |
| **Execution**, **Impact** | Nodes that can possibly be reached from an input or around the selected symbol, not a guaranteed run or an analysis of values. |
| **Sequence** | A possible course of synchronous execution including alternatives, loops and indirect targets. It is neither a new run nor a measurement of the cycle time. |

A double-click navigates to the source if the graph is up to date. **Analyze** updates the data from the saved project. **Export JSON** saves the displayed selection, whereas the command-line option creates the complete output. After a change of the source or an unsuccessful analysis you may see an earlier graph marked **stale**; do not take it as a description of the latest changes.

## When it does not work

| Symptom | What to check |
| --- | --- |
| **Build** or **Run in Simulator** is missing. | Does VS Code trust the folder? Does **Projects** show the project, and is the right one active? |
| “TaktAutomation was not found.” | Install [TaktBridge](/takt-automation/) to Mosaic, or set the path. Then run **Refresh Projects and Tools**. |
| The PLC refused the command, because another connection holds its programming channel. | Turn off the communication with the PLC in Mosaic, or close other programs connected to the PLC. |
| Beside the language of a `.takt` file you see that the compiler was not found. | Set `taktWorkbench.takt.compilerPath` or add `takt.exe` to `PATH`. |
| The build is still running in Mosaic. | The time limit ended only the waiting. `TaktAutomation.exe build status <buildId>` with the number from the message shows the result; do not start the build again. |
| You are asked to switch to Mosaic and close a window. | Mosaic waits for an answer that the extension must not give for you. |
| The PLC is not allowed. | Add its address to `plc.allowedTargets`, see [Upload to a real PLC](#upload-to-a-real-plc). |
| Anything else. | **Show Output** and [`doctor`](/takt-automation/#checking-the-installation). |
