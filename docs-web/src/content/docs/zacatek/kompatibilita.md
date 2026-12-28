---
title: Compatibility
slug: kompatibilita
description: Supported versions of Windows, Mosaic, PLCs and other tools, and the difference between verified and assumed.
sidebar: { order: 10 }
related: [instalace-nastroju, platformy-plc, nastroje-a-mosaic, reseni-problemu]
sources: [docs/developers/platform.md, docs/developers/open-points.md, TaktCompiler/tools/dist/README.md, TaktBridge/src/TaktBridge.cpp, docs/developers/takt-automation.md, TaktHA/custom_components/takt/manifest.json]
---

The tables distinguish what has actually been tried from what is only assumed. **Assumed** means that nothing speaks against it, but nobody has tried it.

## PLC series

| Target in `.taktproj` | PLC | Compilation | Simulator | Real PLC |
| --- | --- | --- | --- | --- |
| `F2` | Foxtrot 2, series I, for example CP-2000 | Mosaic window and `MosaicL.exe` | verified, separate `Tecomat.exe` | **assumed** |
| `K` | Foxtrot 1, CP-1000 | Mosaic window only | verified, built-in simulator | **assumed** |
| `L` | Foxtrot 1, CP-1001 | Mosaic window only | verified, built-in simulator | verified, hardware 2.8, software B.4 |

Other central units of these series may work, but have not been tried. Takt does not support other PLC series. For the differences in limits, see [Target platforms](/platformy-plc/).

## Features by series

| Feature | F2 | K | L |
| --- | --- | --- | --- |
| Language, timing, interoperation with ST | verified in the simulator | verified in the simulator | verified in the simulator, partly also on a PLC |
| `retain` across a restart | verified in the simulator | assumed | assumed |
| `retain` after a power failure | assumed | assumed | assumed |
| Data and commands for the web and Home Assistant | verified in the simulator | verified in the simulator on one project | verified on a PLC |
| Web Designer pages hosted on the PLC | assumed | assumed | verified on a PLC |
| Upload with the `plc deploy` command | not supported | not supported | verified on a PLC |
| Online program change | not supported | not supported | not supported |

`plc deploy` requires a project with online changes turned off.

## Computer and Mosaic

| Component | Version | Status |
| --- | --- | --- |
| Windows | 11, 64-bit | verified |
| Windows | 10, 64-bit | assumed |
| Linux, macOS | – | not supported |
| Mosaic for manual builds | 2026.1 | verified |
| Mosaic with TaktBridge | 2026.1(3) | verified, Bridge knows the fingerprint of this program |
| Mosaic with TaktBridge | any other version | not supported; Bridge does not install without [explicit confirmation](/takt-automation/#installing-bridge) and cannot control the simulator |
| Mosaic language | Czech, English | other languages are not supported for handling dialogs |
| `StdLib_V23_20261021.mlb` library | from Mosaic 2026.1 | verified, only programs with blocks such as `TON` need it |

## Other requirements

| Tool | Needs |
| --- | --- |
| Compiler from the package | nothing else |
| Compiler from the repository | .NET SDK 10 and Java 11 or newer |
| TaktAutomation | .NET 10 Runtime x64 |
| Takt Workbench (extension) | VS Code 1.100 or newer |
| Web Designer | Node.js 20 or newer |
| Web on the PLC | a current browser on a computer, tablet or phone |
| Home Assistant integration | Home Assistant; tested with version 2026.12, the lowest usable version is not known |

## Which versions belong together

- **TaktAutomation and TaktBridge:** always update them together. When one of them does not know a requested function, the command ends with an error and does nothing.
- **Takt Workbench and the compiler:** the extension asks the compiler about everything essential. With an older compiler, some hints may be missing.
- **Takt Workbench and TaktAutomation:** use both from the same release. The extension says so when it finds a version of TaktAutomation that is too old.
- **Home Assistant integration and the compiler:** update the integration first, then upload a program from the newer compiler.
- **The program, the web and the catalog** in the PLC must come from the same build. Clients check this and write nothing when they do not match.

## Use at your own risk

Takt is an independent project and not a product of Teco a. s. Teco has not reviewed or approved it, is not responsible for it and does not provide support for it. Please do not contact Teco about problems with Takt.

Takt is provided as is. To the extent permitted by law, the author gives no warranty, is not liable for any damage caused by its use, including damage to equipment or property and loss of data, and is not obliged to provide support, fixes or further versions. The binding wording is in sections 7 and 8 of the Apache License 2.0.

You are responsible for what runs in your PLC. Check and test each program before you upload it, and do not rely on Takt where a fault could endanger people or property.

## Licenses

Takt and its tools are under the Apache License 2.0. You may use and distribute the programs, webs and other files that you create with them under any terms, also commercially, including the parts of Takt inserted by the compiler. The same holds for the examples and for the code samples in this handbook. `takt.exe` also contains the .NET runtime of Microsoft, which has its own terms. The package of the compiler has the exact texts in the files `LICENSE`, `LICENSE-EXCEPTION.md` and `NOTICE`.

Mosaic and its libraries have their own license from Teco and are not supplied with Takt. The weather forecast on the web uses [Open-Meteo](https://open-meteo.com), which is free for non-commercial use only. The licenses of the tools and of the libraries they contain are included in the individual packages.
