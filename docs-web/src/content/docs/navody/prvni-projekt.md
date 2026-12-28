---
title: First project and build
slug: prvni-projekt
description: Your own program in five steps, from writing it to the files for Mosaic and the first press of a button.
sidebar: { order: 20 }
related: [instalace-nastroju, simulator-a-hledani-chyb, komponenta-toggle, vscode, nastroje-a-mosaic, procesni-atributy, diagnostika-taktu]
sources: [TaktCompiler/docs/mosaicl-and-simulator.md, examples/handbook/FirstCycle.takt, examples/handbook/FirstCycle.taktproj]
---

The first program toggles a lamp: every press of a button turns it on or off. For now, both the button and the lamp are just variables in a simulated PLC, so you need no central unit, I/O module or library. In the following guides you will run the same lamp in the simulator, upload it to a PLC and connect it to the web and Home Assistant.

## 1. Prepare the tools

You need the `takt` compiler, Mosaic 2026.1 and an editor that saves text as UTF-8. The procedure is in [Installing the tools](/instalace-nastroju/). In a terminal, check that the compiler runs:

```powershell
takt --version
```

## 2. Create a folder for Takt

Save the [source FirstCycle.takt](/generated/examples/FirstCycle.takt.txt) and the [project FirstCycle.taktproj](/generated/examples/FirstCycle.taktproj.txt) into an empty working folder, or create them from the examples below. The links offer plain text, so remove the final `.txt` after downloading: the resulting names must be `FirstCycle.takt` and `FirstCycle.taktproj`.

```takt source=examples/handbook/FirstCycle.takt
```

`global` creates a variable visible from the program. `program` is the root of the application and `[Cycle]` marks a method that runs in the main PLC cycle. The PLC calls this method over and over, many times per second.

The condition `rising(button)` holds only in the cycle in which the button changed from `false` to `true`. Without it, the lamp would toggle in every cycle while the button is held. `lamp = !lamp` inverts the state of the lamp, which then stays until the next press.

The project file says which source to compile and where to put the result. `F2` means Foxtrot 2, here for a simulated series I project.

```json source=examples/handbook/FirstCycle.taktproj
```

## 3. Check and generate xPRO

In PowerShell opened in the working folder, run:

```powershell
takt check FirstCycle.taktproj
takt build FirstCycle.taktproj
```

The first command performs a check without generating code. The second creates `out/FirstCycle.mos` and `out/FirstCycle.files`. The first file is the xPRO source for Mosaic, the second is a list of sources and their order. In this project the list has a single file. If there is an error, look up the meaning of the `TK…` code in the [diagnostics](/diagnostika-taktu/).

The Takt compiler is now done; it has not uploaded anything to a simulator or a PLC yet.

## 4. Build and try it in Mosaic

1. In Mosaic, create a separate test project for **Foxtrot 2 (for example CP-2000)**. Do not add another user cyclic task: the main process `P 0` is provided by the generated Takt source.
2. Copy `FirstCycle.mos` into the project folder and add it to the project sources. The `.files` file is an aid for the order, not a source to compile.
3. Build the whole project in Mosaic. Connect to the **simulator** of the project, upload the compiled user program and check that the simulator is in **RUN** mode.
4. In the debugger, find `G_button` and `G_lamp`. The map may show names in upper case. Try this sequence:

| Step | `G_button` | `G_lamp` |
| --- | --- | --- |
| After start | `false` | `false` |
| Press | `true` | `true` |
| Hold | `true` | `true` |
| Release | `false` | `true` |
| Second press | `true` | `false` |

A detailed procedure for the simulator, also without the Mosaic window, is in the next guide, [Running in the simulator and finding errors](/simulator-a-hledani-chyb/).

## 5. Try something more

Change the condition to `if (falling(button))` and repeat the whole procedure from `takt build`. The lamp now toggles only when the button is released.

## Where to go next

- [Running in the simulator and finding errors](/simulator-a-hledani-chyb/): what to do when the program does not compile or does something other than you expect.
- [What happens in one cycle](/prvni-cykly-plc/): why `rising` matters so much.
- [The lamp as a Toggle component](/komponenta-toggle/): the same behavior for any number of lamps without copying code.
