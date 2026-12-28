# Takt – a compiler for Tecomat Foxtrot

[Česky](README.cs.md)

Takt is a small, statically typed language for PLCs with a syntax close to C#: components with state, ports and methods,
declarative wiring, explicit execution. From a Takt project, the `takt` compiler creates **source files of a Mosaic
project** (xPRO and auxiliary ST), which Mosaic compiles; the program then runs in a Tecomat Foxtrot PLC. It can also export
types to ST, expose variables (PUBLIC / PUBLIC_API), and describe entities for Home Assistant (`entities.json`) and web overviews.

**Handbook:** open [handbook/README.md](handbook/README.md) in a Markdown viewer, for example the preview in VS Code. It leads to the first project, the explanation of the language, the reference, the diagnostics and the implementation. The chapters, examples and diagrams are part of the package. You need no internet, web server or Node.js to read it.

The files in `docs` are additional technical documents. Some links in them lead to tests and sources that are only in the repository.

## Contents of the package

| Path | Contents |
|---|---|
| `bin\takt.exe` | the compiler – a self-contained executable for Windows x64, **.NET is not required** |
| `handbook\README.md` | contents of the handbook, chapters in `markdown\`, syntax diagrams in `syntax\` |
| `handbook\temata.json` | a machine-readable index of topics with paths to the files in this package |
| `prirucka\` | the same handbook in Czech |
| `docs\design-decisions.md` | valid design decisions and their reasons |
| `docs\xpro-backend-plan.md` | conventions of the generated xPRO: files, names, calls, layout |
| `docs\mosaicl-and-simulator.md` | compiling in MosaicL, the simulator `Tecomat.exe`, upload over VSC2M, checking over EPSNET, the K series in the GUI |
| `docs\diagnostics.md`, `docs\io-import.md`, `docs\web-view-design.md` | reference documents |
| `Takt.g4`, `Takt.ebnf` | the grammar of the language (ANTLR4 and structural EBNF) |
| `examples\` | 9 examples, each with a `README.md` |
| `CHANGELOG.md` | changes |
| `LICENSE`, `LICENSE-EXCEPTION.md`, `NOTICE` | licence of Takt, the exception for generated programs and examples, the notice about .NET in `takt.exe` |
| `THIRD-PARTY-NOTICES.md`, `licenses\` | licences of the bundled components |
| `BUILDINFO.txt` | version, commit, SHA-256 of `takt.exe` |

## Requirements

* **Windows x64.**
* **Mosaic 2026.1** (Teco) – to compile the generated files and for the libraries. Examples with timers use
  `StdLib_V23_20261021.mlb`; `takt` finds it in `C:\Program Files (x86)\Teco\Mosaic*\LIB`.
* A Foxtrot 2 (`F2`), CP-1000 (`K`) or CP-1001 (`L`) as the target PLC. What is verified on which series is listed in
  [Compatibility](handbook/markdown/kompatibilita.md).

## Quick start

```powershell
# 1. add bin to PATH (or call takt.exe with its full path)
$env:PATH = "$PWD\bin;$env:PATH"
takt --version

# 2. the first example
cd examples\01-toggle
takt check Toggle.taktproj
takt build Toggle.taktproj        # -> out\Toggle.mos, out\Toggle.files
```

3. Add the files from `out\` to a Mosaic project **in the order given in `<name>.files`**, compile and run it
   ([Compiler, project and Mosaic](handbook/markdown/nastroje-a-mosaic.md)).

## Update

Unpack the new version into a new folder and change the path in `PATH`, in the setting `taktWorkbench.takt.compilerPath` and in `takt.automation.json`.
Then compile your projects again: a new version changes `TaktRevision`, so the program, the web and the catalogue have to be uploaded together.
Incompatible changes and the way to convert a project are in `CHANGELOG.md`.

## Examples

| Folder | What it shows |
|---|---|
| `01-toggle` | the smallest program: a component, `in`/`out` ports, an edge, a program |
| `02-light-with-timer` | `TON` from StdLib, time literals, a namespace, methods |
| `03-interfaces-and-groups` | interfaces, reference arrays, shared instances, polymorphic calls |
| `04-arrays-and-loops` | arrays of values, instances and FBs, `foreach`, loops, local arrays, functions, `ref` parameters |
| `05-public-home-assistant` | `[Public]`, `[PublicApi]`, HA attributes, `entities.json`, `TaktRevision` |
| `06-web-view` | `*.webview.json`: bit fields, commands, `web.json` |
| `07-mixed-takt-st` | `[IecExport]` → an ST function block, an ST program in a Takt project |
| `08-io-from-ioconfigurator` | I/O aliases from IOConfigurator (`IO.<alias>`), `takt io` |
| `09-library-for-st` | a library without a Takt program: `[IecExport]` types for an ST program with its own task configuration (without `P 0`) |

## Use at your own risk

Takt is an independent project and not a product of Teco a. s. Teco is not responsible for it and does not provide support for it. It is provided as is: to the extent permitted by law, the author gives no warranty, is not liable for damage and is not obliged to provide support. Check and test each program before you upload it to a PLC.

## Licence

Takt is under the Apache License 2.0 (`LICENSE`). You may use and distribute the programs that you create with it under any terms, with the parts
inserted by the compiler. The same holds for the examples and the samples in the handbook (`LICENSE-EXCEPTION.md`).

`takt.exe` contains the .NET runtime of Microsoft, to which the licence of Takt does not apply. By using or distributing `takt.exe` you agree to the terms
for this part (`NOTICE`). The licences of the bundled parts (.NET, ANTLR 4) are in `THIRD-PARTY-NOTICES.md`.
