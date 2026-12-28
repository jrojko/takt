---
title: Troubleshooting
slug: reseni-problemu
description: Common problems with compiling, in Mosaic, on the PLC, on the web and in Home Assistant, and their proven solutions.
sidebar: { order: 20 }
related: [diagnostika-taktu, simulator-a-hledani-chyb, nastroje-a-mosaic, kompatibilita]
diagnostics: [TK0100, TK0101, TK1002, TK1003, TK2002, TK3002, TK4010, TK4017, TK5021, TK9001, TK9002]
sources: [docs/developers/platform.md, docs/developers/open-points.md, docs/developers/takt-automation.md, docs/developers/home-assistant.md]
---

Find the place where your work stopped. If you know a `TK…` code, start in the [diagnostics catalog](/diagnostika-taktu/).

## Checking and compiling Takt

| Symptom | Cause and solution |
| --- | --- |
| Unknown type `TON` (error [TK1003](/diagnostika-taktu/#tk1003)) | The project lacks a library. Add `StdLib_V23_20261021.mlb` to [`libraries`](/taktproj/#libraries-st-and-io). |
| Library not found (error [TK0100](/diagnostika-taktu/#tk0100)) | The message lists the searched folders. Correct the name according to your Mosaic version, or copy the file to `LocalLib` next to the project. |
| Source not found (error [TK0100](/diagnostika-taktu/#tk0100)) | Paths are relative to the `.taktproj` file, not to the current folder. |
| A name does not exist although you can see it (error [TK1002](/diagnostika-taktu/#tk1002)) | Takt is case-sensitive: `takt` is not `Takt`. |
| A project setting has no effect | The compiler [does not report a typo](/taktproj/) in a key name. |
| `button = a \|\| b` for a `ref` port (error [TK3002](/diagnostika-taktu/#tk3002)) | Such a port needs a place in memory. Store the result in a data member and bind that. |
| `int` and `uint` in one expression (error [TK2002](/diagnostika-taktu/#tk2002)) | Use the same type, or [convert](/typove-konverze/) one of the values. |
| Calls nested too deeply (error [TK4010](/diagnostika-taktu/#tk4010); warning [TK4017](/diagnostika-taktu/#tk4017)) | Call the methods of nested instances from a higher level and merge small methods. |
| `check` passes, `build` does not (error [TK9001](/diagnostika-taktu/#tk9001); error [TK9002](/diagnostika-taktu/#tk9002)) | This is a [limit of the target code](/platformy-plc/#a-build-is-not-run-time-verification). Change the source, not the generated file. |

## Building in Mosaic

| Symptom | Cause and solution |
| --- | --- |
| An unknown symbol or an error in the generated `.mos` | The files are not in the order given by `<name>.files`, one is missing or comes from a different build, or the Mosaic project does not contain the same library. |
| An ST file compiles as if it were empty | It has LF line endings. Save it with Windows CRLF line endings. |
| Accented letters are damaged in the Mosaic editor | Save the `.takt` file as UTF-8 **with a BOM**. |
| "Too many '#module' definitions" | This appeared when Mosaic did not find its license key. Connect the key and start Mosaic again. |
| "Hidden window creation failed" when `MosaicL.exe` starts | Windows ran out of memory for window names, usually after many launches. Sign out or restart the computer. |
| A hook did not run and the build stopped | The project folder is not [allowed](/takt-automation/#building-takt-in-mosaic). |
| A build through `takt.exe` shows older behavior | Mosaic calls the compiler at the `run` path in `takt.automation.json`, not the one in `PATH`. Check it with `--version`. |
| The check after the build failed (error [TK5021](/diagnostika-taktu/#tk5021)) | Do not upload the program. Run **Build all**. If the error persists, turn off `constantOffsets` and check that the output and the map come from the same build. |

## Simulator and PLC

| Symptom | Cause and solution |
| --- | --- |
| A variable is not in the map | Look for the [generated name](/nastroje-a-mosaic/#names-in-the-generated-code). The map writes names in upper case. |
| Elements of a `bool` array in a structure have a strange address in the map | The Mosaic map lists them at the wrong byte; the program reads them correctly. Go by the `.pub` file. |
| The PLC stopped | Read the error in Mosaic. Most often it is an array index out of range or an exceeded cycle time. |
| `E-93-80 Stack pointer overrange` | Nested calls have local variables that are too large. Move them to members. |
| The Foxtrot 2 simulator ended during a division | The division `int.MinValue / -1` terminates it. Rule this case out in the program. |
| A comparison with NaN gives a different result than on the PLC | The built-in K and L simulator [differs](/platformy-plc/#real-comparisons-and-nan) from the PLC here. |
| Values after an upload make no sense | The program was started without a restart and old data stayed in memory. Use a cold restart. |

## Web and Home Assistant

| Symptom | Cause and solution |
| --- | --- |
| A device is missing | Does the instance have `[Expose]`, and has a new build taken place? |
| The `.pub` was not created (warning [TK0101](/diagnostika-taktu/#tk0101)) | Turn on the [PUBLIC export](/public-a-integrace/#set-up-the-export-in-mosaic) in Mosaic. |
| A client reports a different build | Upload the program and `SendRoot` from one build. |
| Other problems | [Web](/web-na-plc/#when-it-does-not-work), [Home Assistant](/home-assistant-v-praxi/#when-the-device-does-not-appear), [VS Code](/vscode/#when-it-does-not-work). |

## What to prepare for a bug report

1. The smallest program that shows the error.
2. The `.taktproj` file without names and addresses that you do not want to publish.
3. The output of `takt --version` and the Mosaic version.
4. The exact command and the full wording of the message.
