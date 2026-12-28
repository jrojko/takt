---
title: Integration of the compiler with Mosaic
slug: integrace-mosaicu
description: IEC inputs, I/O import, ST adapters, library mode and the native build.
sidebar: { order: 60 }
diagnostics: [TK0100, TK0101, TK1012]
related: [architektura-prekladace, generovani-xpro, implementace-procesu, exporty-a-webove-prehledy, implementace-vscode]
sources: [TaktCompiler/docs/io-import.md, TaktCompiler/docs/language-constructs/build-and-integration.md, TaktCompiler/docs/mosaicl-and-simulator.md, TaktCompiler/src/Takt.Interop.Mosaic/ProjectLoader.cs, TaktCompiler/src/Takt.Interop.Mosaic/MlbReader.cs, TaktCompiler/src/Takt.Interop.Mosaic/IoConfiguratorReader.cs, TaktCompiler/src/Takt.Compiler/Iec/StDeclarations.cs, TaktCompiler/src/Takt.Cli/MosaicProjectFiles.cs, TaktCompiler/tests/Takt.Tests/Interop/IoConfiguratorTests.cs, TaktCompiler/tests/Takt.Tests/CodeGen/LibraryTests.cs, docs/developers/takt-bridge.md]
---

If Takt does not see an alias from an actual project, the first diagnostic step is not to guess its address, but to list what the compiler has loaded:

```sh
takt io MyProject.taktproj
takt check MyProject.taktproj --absolute-diagnostics
```

The first command lists the aliases from IOConfigurator with their type, direction and original path. The other verifies their use in the program. Both differ from checking the real physical input in the PLC.

## Inputs: what to compile and what just to read

| Source | What it is used for |
| --- | --- |
| `.taktproj` | Determines the sources, the target, the bindings to IEC, the output and other settings. It is read as JSON with comments and trailing commas. |
| `.mlb` in `libraries` | `MlbReader` reads the declarations in the part `__DECL` (Windows-1250), not the implementation of the library. Search order: `libraryPaths`, the project folder, its `LocalLib`, the Mosaic installation. |
| `iecSources` | The declarations of selected IEC structures, globals, functions and FBs are imported from ST sources; ST is still compiled by Mosaic. The list `iecPrograms` must refer to programs declared in the sources `iecSources`. |
| `*.symbols.json` | A manual description of symbols, e.g. globals or I/O without IOConfigurator. A double definition of the same alias from the catalog and IOConfigurator is an error. |
| `.PLC`, `.mcf` | `.PLC` helps to verify the publishing settings; `.mcf` is one of the inputs for finding out the occupancy of processes. They are not outputs of the Takt generator. |

IEC names are compared case-insensitively. An unknown type from an IEC declaration can be rejected only when used (error [TK1012](/diagnostika-taktu/#tk1012)). A project with a wrong path to a source may fail to load (error [TK0100](/diagnostika-taktu/#tk0100)). An incomplete setting of the connection to Mosaic can instead cause a warning and let the compilation continue (warning [TK0101](/diagnostika-taktu/#tk0101)).

### How an I/O alias is created

The import is based on `IOConfigurator/config.xml` and the accompanying descriptors `.tdd` and dictionaries `.tod`. The generated `CONFIG.ST` can be older than the actual configuration, so the import does not read from it. The rack (including the interface offset), the position and possibly the channel are filled into the template of the object name. The type of the alias is looked up by the segments of the path from the object to the individual members. Disabled devices are skipped.

The object range `#x6000–#x6FFF` denotes an input, `#x7000–#x7FFF` an output. The compiler uses the declared PLC alias, not an estimated physical address. It does not change the configuration during the import. The regression `IoConfiguratorTests.cs` has synthetic data and an optional verification against an actual project; the results of the implementation survey in `docs/io-import.md` distinguish a match of the catalog, a build in Mosaic and a run on F2 and K.

### A mixed program and a library

`[IecExport]` lets ST call a component through a generated `FUNCTION_BLOCK` adapter with an `{ASM}` body. The structure of the adapters and the connection with xPRO must be accepted by both the ST compiler and the assembler; simply adding a second `#pou` section to the same ST type does not fulfill this role. For this reason, the correct order of the [generated files](/generovani-xpro/) matters.

A project with its own `program` can explicitly call ST programs from `iecPrograms` inside P0. The necessary `__InstanceInit__` calls are in the init chain; the compiler generates them only when they arise according to the available declarations, so that a nonexistent label is not linked. The library mode without a program of its own leaves scheduling to the ST programs of Mosaic and does not generate P0 for the Takt cycle. P58 can still be created for globals and bindings. In such a mode, the project must not use `iecPrograms`, because it has nowhere to call them explicitly from.

## Native compilation in Mosaic

`TaktBridge.dll` registers `.takt` as a source for Mosaic. The `beforeCompile` hook runs before the sources are read; the Takt adapter gets `MOSAIC_HOOK_REQUEST` and `MOSAIC_HOOK_RESULT` and passes on the main xPRO including a list of input files. The environment parameters belong to the integration, they are not an ordinary replacement for `takt build`.

1. If an optional file `.public.st`, `.decl.mos` or `.iec.st` is needed, the project must include it in the correct order. The hook does not change the list in `.mak` for the user; in the case of an error, it reports the required change.
2. In this arrangement, the created files must be in the project folder. `MosaicProjectFiles` writes only changed content, so that a reload without a change does not invalidate a fresh compilation.
3. The native frontend returns the xPRO to the current build; at this moment, the run of the application is not verified yet. The integration with the editor and the build does not replace checking the PLC configuration or the choice between the simulator and a physical target.

Details of the bridge are in `docs/developers/takt-bridge.md`. For F2, the integration procedure is with MosaicL and a separate simulator; for K and L, the Mosaic GUI is needed; the test script `tests/Integration/Run-Integration.ps1` uses MosaicAuto for these series. Compiling Takt outside Windows verifies neither the Mosaic steps, nor the loading of the resulting program, nor its run.
