---
title: Compiler, project and Mosaic
slug: nastroje-a-mosaic
description: How the tools relate to each other, the outputs of the compiler, and manual and direct builds in Mosaic.
sidebar: { order: 10 }
related: [takt-cli, taktproj, takt-automation, prvni-projekt, spoluprace-s-iec, platformy-plc, public-a-integrace, export-rozlozeni-a-konfigurace, reseni-problemu]
diagnostics: [TK0101, TK5021, TK9001]
sources: [TaktCompiler/README.md, TaktCompiler/docs/mosaicl-and-simulator.md, TaktCompiler/src/Takt.Interop.Mosaic/ProjectLoader.cs, TaktCompiler/src/Takt.Interop.Mosaic/WebPackage.cs, docs/developers/takt-bridge.md, docs/developers/takt-automation.md]
---

The Takt compiler does not create the PLC program by itself. It generates source files, and Mosaic does the rest:

```text
.takt  →  Takt compiler  →  xPRO and ST  →  Mosaic  →  simulator or PLC
```

This tells you where to look for an error: a `TK…` message belongs to Takt, the others to Mosaic, and what shows up only at run time has to be found in the debugger.

## Which tool to use

| I want to | Tool |
| --- | --- |
| Check or build Takt | [`takt`](/takt-cli/) |
| Set up a project | [`.taktproj`](/taktproj/) |
| Write Takt with editor support | [Takt Workbench](/vscode/) |
| Build Takt directly in Mosaic | [TaktBridge](/takt-automation/) |
| Control Mosaic from the command line or with an agent | [TaktAutomation](/takt-automation/) |
| Control Mosaic from VS Code, upload to the simulator or a PLC | [Takt Workbench](/vscode/) |
| Design a web | [Web Designer](/web-designer/) |
| Connect Home Assistant | [Takt integration](/home-assistant/) |

## Building the compiler

The procedure is in the guide [Installing the tools](/instalace-nastroju/). To find out which version you are using, run `takt --version`.

## Commands and options

All commands and options are listed in [The takt command line](/takt-cli/).

## What belongs in a Takt project

The keys and their default values are listed in [The .taktproj file](/taktproj/). The type of central unit, the module configuration and the PLC address are set in the Mosaic project.

## Outputs of a manual build

`takt build` writes the following files to the `output` folder. Add those in the first table to the Mosaic project in the given order; the same order is in the `<name>.files` file.

| Order | File | When it is created |
| --- | --- | --- |
| 1 | `<name>.public.st` | The program publishes or exports something. |
| 2 | `<name>.decl.mos` | A type has `[IecExport]`. |
| 3 | `<name>.iec.st` | A type has `[IecExport]`. |
| 4 | Files from `iecSources` | The project lists them. They are copied with CRLF line endings. |
| 5 | `<name>.mos` | Always. |

| Other output | Purpose |
| --- | --- |
| `<name>.files` | The list and order of files for Mosaic. |
| `<name>.layout.json` | The basis for checking the memory layout. |
| `<name>.export.json`, `<name>.export.txt` | The [catalog of exposed devices](/export-rozlozeni-a-konfigurace/#build-and-the-check-after-mosaic) and its overview. |
| `entities.json`, `<overview>.web.json` | Metadata for [Home Assistant](/home-assistant/) and [web overviews](/webove-prehledy/). |

Do not edit the generated files; the next build overwrites them. Do not mix files from different builds. Fix a target code error (error [TK9001](/diagnostika-taktu/#tk9001)) in the Takt source. After the build in Mosaic, run `takt mosaic-verify` and upload the program only if it passes (error [TK5021](/diagnostika-taktu/#tk5021)).

## Direct builds with TaktBridge

With the [TaktBridge](/takt-automation/) plugin, `.takt` files are themselves sources of the Mosaic project. You start the build with a Mosaic button, see Takt errors among its messages, and the subsequent check runs by itself.

1. [Install Bridge](/takt-automation/#installing-bridge).
2. Put the `.taktproj` and [`takt.automation.json`](/takt-automation/#building-takt-in-mosaic) into the folder of the Mosaic project and allow the folder.
3. Save the `.takt` files as **UTF-8 with a BOM**, otherwise the Mosaic editor damages accented letters.
4. Add the files to the project in the order `<name>.public.st`, `<name>.decl.mos`, `<name>.iec.st`, ST files, `.takt` sources, `.mcf` task configuration. The first three only if the project needs them.
5. Use **Build all**.

| Difference | Manual build | With Bridge |
| --- | --- | --- |
| Main file in the project | `<name>.mos` | `.takt` sources |
| Files from `iecSources` | copies in the output folder | the original project files |
| `takt mosaic-verify` | you run it yourself | runs after the build |

Never include `<name>.mos` and `.takt` at the same time. When a file is missing or in the wrong place, the compiler message gives the correct order. A companion file that is no longer needed stays in the project empty, so that the reference to it remains valid.

## Simulator and real PLC

| Target | Build | Simulator |
| --- | --- | --- |
| `F2` | Mosaic window or `MosaicL.exe` | separate `Tecomat.exe` |
| `K`, `L` | Mosaic window only | built into Mosaic |

The procedures are in the guides [Simulator and finding errors](/simulator-a-hledani-chyb/) and [Preparing and uploading to a PLC](/nasazeni-na-plc/). If Takt warns about a missing setting of the Mosaic project (warning [TK0101](/diagnostika-taktu/#tk0101)), see [setting up the export](/public-a-integrace/#set-up-the-export-in-mosaic).

## Names in the generated code

Mosaic is not case-sensitive, Takt is. In the map and the debugger, therefore look for variables under these names:

| Takt | In Mosaic | Example |
| --- | --- | --- |
| Global variable | `G_<name>` | `G_button`, in a namespace `G_Demo_allOff` |
| Program member | `__root~<member>` | `__root~counter` |
| Member of a nested instance | `__root~<instance>~<member>` | `__root~toggle~count` |
| Type and program | `T_<name>`, `P_<name>` | `T_Toggle`, `P_Main` |
| Method | `M_<type>_<method>` | `M_Toggle_Takt` |
| Free function | `F_<name>` | `F_Limit` |
| Structure | `T_<name>` | `T_Range` |
| Names that differ only in letter case | suffix `_c<number>` | `G_state`, `G_State_c1` |
| Type with `[IecExport]` | unchanged | `EdgeCounter` |
| Published variable | path in the `.pub` file | `House.rooms[1].temperature` |

The map writes all names in upper case. Only published names are stable; the others can change with a new version of the compiler, so do not refer to them from other programs.

## When work comes to a halt

Common problems and their solutions are summarized in [Troubleshooting](/reseni-problemu/).
