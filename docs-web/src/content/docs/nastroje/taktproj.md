---
title: The .taktproj file
slug: taktproj
description: All project keys, their types and default values, how paths are resolved and the precedence of the command line.
sidebar: { order: 30 }
related: [takt-cli, nastroje-a-mosaic, symboly-a-io, export-rozlozeni-a-konfigurace, preprocesor]
diagnostics: [TK0100, TK0101, TK5012]
sources: [TaktCompiler/src/Takt.Compiler/Project/TaktProject.cs, TaktCompiler/src/Takt.Interop.Mosaic/ProjectLoader.cs]
---

The project says which files make up the program and which PLC it is compiled for. It is JSON in which you may write comments and a comma after the last item.

```json source=examples/handbook/FirstCycle.taktproj
```

No key is required. Even the empty object `{}` is a valid project: it compiles all `.takt` files in the folder and its subfolders for Foxtrot 2.

:::caution[A typo in a key name is not reported]
The compiler ignores unknown keys and is case-sensitive. If you write `"Target": "K"`, the program is compiled for the default `F2` without a warning. When a setting has no effect, check the key name first.
:::

## Program and sources

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `name` | text | project file name | The prefix of all output files. |
| `target` | `"F2"`, `"K"`, `"L"` | `"F2"` | The [target series](/platformy-plc/). `"I"` is another way to write `"F2"`. The letter case of the value does not matter. |
| `sources` | array of paths | `["**/*.takt"]` | Sources. `*` stands for part of a name, `**` for any subfolders. Patterns skip the folders `bin`, `obj` and `out`. A file given by name must exist. |
| `defines` | array of names | `[]` | [Preprocessor](/preprocesor/) symbols. The compiler adds the symbol of the target series. |
| `output` | path | `"out"` | The output folder. |

## Libraries, ST and I/O

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `libraries` | array | `[]` | Mosaic `.mlb` libraries, by name or path. [How they are found](#finding-libraries). |
| `libraryPaths` | array of paths | `[]` | Folders that are searched for libraries first. |
| `symbols` | array of paths | `[]` | [Symbol catalogs](/symboly-a-io/#symbol-catalog). |
| `ioConfig` | path | – | The IOConfigurator folder or its `config.xml`. |
| `mosaicProject` | path | the folder above `ioConfig` | The Mosaic project or its `.PLC` file. The compiler checks its settings and changes nothing (warning [TK0101](/diagnostika-taktu/#tk0101)). |
| `iecSources` | array of paths | `[]` | ST files from which Takt reads declarations and which belong to the build. |
| `iecPrograms` | array of names | `[]` | ST programs that the main cycle calls after the Takt program, in the given order. They must be declared in `iecSources`. |
| `contracts` | array of paths | `[]` | [Contract libraries](/kontrakty-entit/#your-own-library): `*.contract.json` files or folders that contain them. |

## Compilation and optimization

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `stringLiteralEncoding` | text | `"windows-1250"` | The [encoding of string literals](/retezce-kodovani/#encoding-of-literals) without a prefix. `"utf-8"` or a single-byte encoding compatible with ASCII. |
| `realComparisons` | `"ieee"`, `"platform"` | `"ieee"` | The behavior of comparisons [with NaN](/platformy-plc/#real-comparisons-and-nan). |
| `optimizations` | array | `[]` | [Optional optimizations](/optimalizace-a-overeni/#optional-optimizations): `O02`, `O05`, `O06`, `O07`, `O08`, `O09`, `O11`, `O12`, `O15`, `O16`. The basic optimizations always run. |
| `optimizationReport` | path | – | Where to write the report on the optimizations performed. |
| `constantOffsets` | `true`, `false` | `false` | Addresses members through constant offsets. `takt mosaic-verify` must then pass after every build, otherwise do not upload the program. |

## Web and Home Assistant

| Key | Type | Default | Meaning |
| --- | --- | --- | --- |
| `web` | path | – | The folder with pages from [Web Designer](/web-designer/). |
| `webShared` | path | `shared` in the web folder | Shared widget libraries. |
| `webViews` | array of paths | `[]` | Descriptions of [web overviews](/webove-prehledy/). |
| `homeAssistant.controllerId` | text | from `name` | The permanent identity of the PLC in Home Assistant. |
| `homeAssistant.name` | text | from `name` | The displayed name of the PLC. |
| `homeAssistant.plcTimeZone` | text | – | The time zone of the PLC clock, for example `"Europe/Prague"`. Entities with a date and time need it. |
| `export.strategy` | `"full"`, `"split"` | `"full"` | The [layout of the exported data](/export-rozlozeni-a-konfigurace/#the-split-and-full-strategies). |
| `export.segments` | array of objects | `fast` 100 ms, `slow` 1000 ms | Groups of data: `name` and `period` in the range 0 to 3,600,000 ms. Without `period`, 100 ms applies. |
| `export.webDirectory` | path | – | Where to write the files for the web, usually `"SendRoot/WWW"`. |
| `export.webBindings` | `"compact"`, `"full"` | `"compact"` | The form of the `TKBIND.JS` file. `full` is readable and serves for debugging. |
| `export.haDirectory` | path | – | Where to write the catalog for Home Assistant, usually `"SendRoot/TAKT"`. |
| `commands.webMailboxes` | 1 to 6 | `2` | How many web windows can wait at the same time for the confirmation of a command that goes through a [mailbox](/export-povely-a-klienti/). |

## How the keys depend on each other

- `iecPrograms` and `webViews` need a `program`. A [library for ST](/takt-v-existujicim-projektu/) cannot use them (error [TK0100](/diagnostika-taktu/#tk0100)), in the case of overviews (error [TK5012](/diagnostika-taktu/#tk5012)).
- `web` is packed only together with `export.webDirectory`.
- `mosaicProject` must be given if the Mosaic project is not above the `ioConfig` folder and you want its settings checked.
- When building directly in Mosaic, both `output` and the sources must be inside the folder of the Mosaic project.
- The type of central unit, the memory and the hardware do not belong in the project. They are determined by the Mosaic project.

## Paths

A relative path in the project is resolved from the folder of the `.taktproj` file, wherever you run the command from. Slashes can be ordinary ones; a backslash has to be doubled in JSON. Accented letters and spaces in folder names do not matter.

## Finding libraries

The compiler looks for a library given by name in this order and uses the first one found:

1. folders from `libraryPaths`,
2. the folder of the Takt project,
3. its `LocalLib` subfolder,
4. the `LIB` folders of installed Mosaic versions, newer ones first.

If it does not find the library, it lists all the searched folders (error [TK0100](/diagnostika-taktu/#tk0100)). Add the same library in the same version to the Mosaic project as well. `SysLib_V54_20261015.mlb` also needs `StdLib_V23_20261021.mlb` listed before it, otherwise the compilation in Mosaic fails.

## Precedence of the command line

[Command options](/takt-cli/#options-for-check-build-and-dump-ir) take precedence over the project. They replace single values and extend lists. The project `C:\House\House.taktproj` contains:

```json
{
  "target": "K",
  "output": "out",
  "defines": ["DEMO"],
  "libraries": ["StdLib_V23_20261021.mlb"]
}
```

You run the command from the folder `C:\Work`:

```powershell
takt build C:\House\House.taktproj --target L --define SERVICE --lib My.mlb -o result
```

| Setting | Result | Why |
| --- | --- | --- |
| target | `L` | The option replaced the value `K`. |
| symbols | `DEMO`, `SERVICE`, `FOXTROT_L` and other built-in ones | The option was added. The series symbol corresponds to the actual target. |
| libraries | `StdLib_V23_20261021.mlb` and `C:\Work\My.mlb` | The option was added. Its path is relative to the current folder. |
| output | `C:\Work\result` | The option replaced `C:\House\out`. Its path is relative to the current folder. |
| file names | `House` | Nobody specified it, so the project name applies. |

## A more complete example

```json
{
  "name": "House",
  "target": "L",
  "sources": ["src/**/*.takt"],
  "libraries": ["StdLib_V23_20261021.mlb"],
  "ioConfig": "IOConfigurator",
  "mosaicProject": ".",
  "iecSources": ["st/Other.st"],
  "iecPrograms": ["prgOther"],
  "homeAssistant": { "controllerId": "house", "name": "House", "plcTimeZone": "Europe/Prague" },
  "web": "web",
  "export": {
    "webDirectory": "SendRoot/WWW",
    "haDirectory": "SendRoot/TAKT"
  }
}
```
