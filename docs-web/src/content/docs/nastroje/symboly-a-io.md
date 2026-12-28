---
title: Symbols and I/O from Mosaic
slug: symboly-a-io
description: Names of inputs and outputs from the IOConfigurator and a manual symbol catalog for other global variables.
sidebar: { order: 35 }
related: [spoluprace-s-iec, typovane-porty-a-io, taktproj, takt-v-existujicim-projektu]
diagnostics: [TK0100, TK1012]
sources: [TaktCompiler/docs/io-import.md, TaktCompiler/src/Takt.Interop.Mosaic/IoConfiguratorReader.cs, TaktCompiler/src/Takt.Interop.Mosaic/SymbolCatalogFile.cs]
---

A Takt program never uses physical addresses. It accesses the inputs, outputs and variables of the Mosaic project by name, and the compiler checks their type and direction.

## Inputs and outputs from the IOConfigurator

In `.taktproj`, give the IOConfigurator folder:

```json
"ioConfig": "../MyProject/IOConfigurator"
```

Every name (alias) that an input or output has in the IOConfigurator is available in Takt as `IO.<name>`:

```takt verify=fragment
IO.Relay = IO.Button;
temperature = IO.OutdoorTemperature;
```

It is used in the same way in [port bindings](/typovane-porty-a-io/) of components.

| Rule | Details |
| --- | --- |
| Source | `config.xml` and the module descriptions `*.tdd` and `*.tod` from the same folder are read. `CONFIG.ST` is not read, as it may be older. Takt writes nothing to the Mosaic project. |
| Names | They are flat, and letter case does not matter in them. |
| Direction | Inputs are read-only. Outputs can be both read and changed. |
| Disabled devices | Their names are not taken over. |
| The image of a whole module and other unsupported types | The name is taken over, but the compiler rejects its use (error [TK1012](/diagnostika-taktu/#tk1012)). |
| A missing module description, an unknown object or a duplicate name | The project cannot be compiled (error [TK0100](/diagnostika-taktu/#tk0100)). |

This command prints what the compiler has read:

```powershell
takt io House.taktproj
```

Every line contains the name `IO.<alias>`, the type, the direction `in` or `out` and the original path in the module.

## Global variables from ST

Takt knows `VAR_GLOBAL` variables and structures from the files listed in `iecSources` without further work. The same applies to the interfaces of libraries in `libraries`. More in [Interoperation with IEC](/spoluprace-s-iec/).

## Symbol catalog

Describe variables that Takt cannot read from anywhere in a `*.symbols.json` file. Typically this is a project without the IOConfigurator, or ST whose source you do not want to add to `iecSources`.

```json
{
  "globals": [
    { "name": "EXISTINGALARMSTATE", "type": "BOOL", "access": "readwrite" }
  ],
  "io": [
    { "path": "Study.MainButton", "symbol": "r1_p3_DI1", "type": "BOOL", "access": "read" }
  ]
}
```

In a project, list the file in `"symbols": ["muj.symbols.json"]`; on the command line, use the `--symbols` option.

| Key | Meaning | Default |
| --- | --- | --- |
| `globals[].name` | The name of the variable. In Takt you write it directly or after an `extern` declaration. | required |
| `io[].path` | The name under `IO.`; it can have several parts: `IO.Study.MainButton`. | required |
| `symbol` | The actual name in the Mosaic project. | `name`, for I/O the last part of `path` |
| `type` | An IEC type, for example `BOOL`, `INT`, `REAL`. | required |
| `access` | `read` (the same as `readonly` and `input`) or `readwrite` (the same as `write` and `output`). | `readwrite` for `globals`, `read` for `io` |

The compiler has nothing to compare the catalog with. A wrong name or type is therefore reported only by Mosaic, or shows up at run time. If the same I/O name is in both the catalog and the IOConfigurator, the project cannot be compiled (error [TK0100](/diagnostika-taktu/#tk0100)).
