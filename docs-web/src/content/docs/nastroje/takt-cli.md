---
title: The takt command line
slug: takt-cli
description: All commands, options, outputs and exit codes of the compiler.
sidebar: { order: 20 }
related: [taktproj, nastroje-a-mosaic, diagnostika-taktu, optimalizace-a-overeni]
diagnostics: [TK0100, TK5021]
sources: [TaktCompiler/src/Takt.Cli/Program.cs, TaktCompiler/src/Takt.Cli/MosaicVerify.cs]
---

```powershell
takt check FirstCycle.taktproj
takt build FirstCycle.taktproj -o out
```

The command is always the first argument; the order of the others does not matter. Options and commands are case-sensitive.

## Commands

| Command | What it does | Writes files |
| --- | --- | --- |
| `takt check <input>` | Checks the syntax and meaning of the program. | no |
| `takt build <input>` | Checks the program and creates the [files for Mosaic](/nastroje-a-mosaic/#outputs-of-a-manual-build). It also finds target code limits that `check` does not see. | yes |
| `takt mosaic-verify <project>` | After a build in Mosaic, compares the memory layout with the map, fills addresses into the catalogs and packs the web. | yes |
| `takt io <project or IOConfigurator folder>` | Lists the imported inputs and outputs. | no |
| `takt dump-ir <input>` | Prints the intermediate code. | no |
| `takt dump-ast <file.takt>` | Prints the syntax tree of one file. | no |
| `takt --version` | Prints the version, the language designation and the build fingerprint. | no |
| `takt --help`, `-h`, `help` | Prints help. | no |

Other commands are called by tools, not by people:

| Command | Who uses it |
| --- | --- |
| `takt mosaic-frontend <project>` | TaktBridge during a build in Mosaic. It does not work on its own; it needs the hook environment. |
| `takt editor-inactive`, `takt editor-members`, `takt editor-projects` | The VS Code extension. They read JSON from standard input. |
| `takt builtin-members` | The VS Code extension. Prints the catalog of built-in members as JSON. |

## Input

The input of `check`, `build` and `dump-ir` is either **one project** `.taktproj`, or **one or more** `.takt` **files** that together form one program. A project cannot be combined with other inputs.

## Options for `check`, `build` and `dump-ir`

| Option | Without a project | With a project |
| --- | --- | --- |
| `--target F2`, `K` or `L` | Target series, `F2` by default. | **Replaces** `target`. |
| `--name <name>` | Output name, by default taken from the first file. | **Replaces** `name`. |
| `-o <folder>`, `--output <folder>` | Where `build` writes, by default `out` next to the first file. | **Replaces** `output`. |
| `--lib <file.mlb>` | A Mosaic library. | **Added** to `libraries`. |
| `--symbols <file.symbols.json>` | A [symbol catalog](/symboly-a-io/#symbol-catalog). | **Added** to `symbols`. |
| `--define <symbol>` | A [preprocessor](/preprocesor/) symbol. | **Added** to `defines`. |
| `--absolute-diagnostics` | Diagnostics with absolute paths. | The same. |
| `--dependency-graph <file>` | Writes the dependency graph as JSON. Only `check` and `build`. | The same. |
| `--optimization-report <file>` | Writes an [optimization report](/optimalizace-a-overeni/#what-the-passes-did). Only `build`. | **Replaces** `optimizationReport`. |

`--lib`, `--symbols` and `--define` can be given repeatedly. For the others, the last one applies. The value is always a separate argument; the compiler does not know the form `--target=K`.

Relative paths on the command line are resolved from the **current folder**. Paths inside a project are resolved from the **project folder**. An example of conflicting settings is in [The .taktproj file](/taktproj/#precedence-of-the-command-line).

## Options for `mosaic-verify`

| Option | Meaning |
| --- | --- |
| `--map <file.map>` | The map from the Mosaic build. Without it, the map of the project that Mosaic is currently building is used. |
| `--listing <file.lst>` | The compilation listing for checking the program revision. Without it, a listing next to the map is used. If there is none, the revision is taken from the sources that Mosaic compiled (`Sysgen\*.mas`) and also looked up in the `.prg`. |
| `-o <folder>`, `--output <folder>` | The folder with the result of `takt build`, by default the project's `output`. |
| `--name <name>` | The output name, by default the project's `name`. |
| `--web-bindings compact` or `full` | The form of `TKBIND.JS`; replaces `export.webBindings`. |
| `--require-catalog` | Fails if the export catalog is missing. |
| `--require-layout` | Fails if the layout file is missing. |

The command accepts a single input, a `.taktproj` project. If it reports an error (error [TK5021](/diagnostika-taktu/#tk5021)), do not upload the program to a PLC.

## Option for `dump-ast`

`--no-spans` leaves out source positions.

## Output

The commands write diagnostics and the final status to **standard error**, even when everything went well:

```text
FirstCycle.takt(10,13): error TK1002: the name 'Lamp' does not exist in the current context
check: 1 error(s)
```

The form is `file(line,column): severity code: message`. The severity is `error` or `warning`. **Standard output** receives only what you asked for: the listings from `io`, `dump-ir`, `dump-ast` and `builtin-members`, the version and the help.

A `build` with an error creates no new files, but it does not delete old ones from the folder. On success it overwrites files of the same name and leaves others alone. The same input always gives byte-for-byte identical files.

## Exit codes

| Code | Meaning |
| --- | --- |
| `0` | Success. Warnings do not change it. |
| `1` | An error in the program, the project (error [TK0100](/diagnostika-taktu/#tk0100)) or its files. For `mosaic-verify`, the build did not pass the check. |
| `2` | Incorrect use: no command or an unknown one, an unknown option, a missing input, a project together with other files. |

```powershell
takt build FirstCycle.taktproj
if ($LASTEXITCODE -ne 0) { throw 'Takt build failed' }
```
