---
title: Publishing symbols, HA and web overviews
slug: exporty-a-webove-prehledy
description: ST mirrors, build metadata, packing of bits and the PLC command channel.
sidebar: { order: 62 }
grammars: [attributes]
diagnostics: [TK0101, TK5006, TK5010, TK5011, TK5012]
related: [kontrakty-entit, integrace-mosaicu, generovani-xpro, pamet-a-platformy, implementace-procesu, export-web-a-ha, export-rozlozeni-a-konfigurace, export-povely-a-klienti]
sources: [TaktCompiler/src/Takt.Compiler/Exports/ContractBindings.cs, TaktCompiler/src/Takt.Compiler/Exports/ContractCatalog.cs, TaktCompiler/src/Takt.Compiler/Exports/HaExport.cs, TaktCompiler/src/Takt.Compiler/Exports/WebExport.cs, TaktCompiler/src/Takt.Interop.Mosaic/ExportVerification.cs, TaktCompiler/docs/language-constructs/build-and-integration.md, TaktCompiler/docs/web-view-design.md, TaktCompiler/src/Takt.Compiler/Exports/PublicExports.cs, TaktCompiler/src/Takt.Compiler/Exports/HaCatalog.cs, TaktCompiler/src/Takt.Compiler/Exports/WebView.cs, TaktCompiler/src/Takt.Compiler/IR/IrLowering.WebView.cs, TaktCompiler/src/Takt.Backend.XPro/XProEmitter.Public.cs, TaktCompiler/tests/Takt.Tests/CodeGen/PublicStructTests.cs, TaktCompiler/tests/Takt.Tests/CodeGen/WebViewTests.cs]
---

A published name, an address in the PLC and a description for a client are different parts of one contract. For symbolic entities (v1), `entities.json` contains a symbol and the identity of the build; the client finds the address in `.pub`. After the map has been verified, the catalog of the common export (v2) also has the particular addresses of read blocks and properties. Both paths use the build revision.

## From a contract to the catalog

For [entity contracts](/kontrakty-entit/), the selection of values takes place before their addresses in the PLC are known. When checking attributes, `SemanticAnalyzer` calls the method `ContractBindings.Compute`. It assigns the members of a component to the items of the contract. The method `GroupCommands` looks for common commands by the triple of contract identifier, entity key and command name. For every parameter, it computes the intersection of the constraints of the members. If a single member lacks the command, or if the parameters have no common range, it is not offered in the group.

The command line builds the catalog from the bindings by calling `ContractCatalog.Create`. The map after the Mosaic compilation is checked by `ExportVerification`. When looking for an error, two situations can thus be distinguished: if an entity is missing in the catalog, the selection and bindings in Takt have to be checked. If it is in the catalog but the client reads a wrong value, the addresses and the match of the build decide. The outputs for the individual clients are prepared by `WebExport` and `HaExport`.

## Declaring published symbols in ST

`PublicExports` checks the names and paths of published values and creates a model for `<name>.public.st`. The file contains declarations with directives for PUBLIC, reading or writing and, if needed, PUBLIC_API. It is the first of the [source files](/generovani-xpro/), so that it is available when the other parts are built.

The backend refers to published cells by generated symbols. For a published structure, the layout of the mirror corresponds to the normal layout of the data, so a block move can be used at a suitable known location. Leaving a member out of publishing with `[NotPublic]` does not mean leaving its memory out of the structure. If you need to verify a particular place and bit, use the Mosaic map and the [layout manifest](/pamet-a-platformy/).

`.pub` is created by **Mosaic**, not by Takt. If publishing is required in the project and the configuration does not generate it, the compiler points out the configuration (warning [TK0101](/diagnostika-taktu/#tk0101)). Check the settings in Mosaic. Distinguish the availability of a name in the map from the actual permission to write from the outside.

## Build number

For a program with HA entities, a web overview, profile devices or a catalog of contracts, the compiler first creates the outputs with a zero revision. Into the computation of SHA-256, it includes the texts of the generated sources and of the IEC sources in the order in which they are included in Mosaic, the names and SHA-256 of the libraries used and possibly also the serialized catalog of contracts. It uses the first 32 bits of the result as the build number and generates the outputs again:

- `TaktRevision` is a published `UDINT` that is set in P58.
- `revision` in the metadata is the same value as eight hexadecimal digits. It is neither a Git SHA nor the version of the language.
- When connecting to the PLC, a client is to compare the revisions and should not use old metadata to interpret new bit fields or send commands.

The particular entities `[HaLight]`, `[HaSwitch]`, `[HaButton]`, `[HaBinarySensor]` and `[HaSensor]` describe the bindings for a client. Neither the client nor the operation of Home Assistant is part of the output of the compiler.

## A web overview as generated code

`webViews` in the project determines the input files `*.webview.json`. The description carries groups and symbols, not PLC addresses of its own. `IrLowering.WebView.cs` deals with the existence and type of the symbols, command ranges and collisions. UI data pass to the result without interpretation.

| Which result to read from | What it means |
| --- | --- |
| `<view>.web.json` | Symbols, groups, the order of bits, command codes and the identity of the build. |
| `.pub` from the corresponding build | The addresses of the published values used by the particular running PLC. |
| Generated xPRO | Distribution of commands before the application cycle and packing of states after the explicitly added IEC calls in P0. |

Groups of bits are packed into 32-bit words in the order of the description. The command channel is a single published value that the handling processes and clears. It is neither a queue nor an acknowledgment protocol: two quick writes before the handling can overwrite each other. For `commands` groups, it cannot be assumed that any path to a member of an IEC global structure or a general expression will serve; see the verified forms in `WebViewTests.cs` and the differences from the older design in `docs/web-view-design.md`.

The project `TaktCompiler/tests/verify/WebView.taktproj` with an accompanying description shows real inputs. Detailed rules of the export attributes and examples of machine outputs are in `docs/language-constructs/build-and-integration.md`, D-034, D-038, D-039, D-041 and D-074.

## Common export of components (D-088 to D-095)

The new export uses the same principle of static redirection of stored data, not a new calling convention. `DeviceExports` maps properties to getters and setters and commands to methods. `IrLowering.Export.cs` prepares the root `TaktExport` with segments and eight-byte headers. `split` moves directly accessible data members by means of the D-034 pointers; `full` moves the block of a whole selected instance and the owner refers to it by a pointer. In both cases, one stored value remains for both clients; computed getters, ports and some public members are materialized in P64 as needed.

The periodic marks in the headers control the invalidation of the web cache, not the detection of changes. CRC is not computed in this version. Reading through EPSNET can see current values earlier than the web. [Strategy and configuration](/export-rozlozeni-a-konfigurace/).

`IrLowering.DirectWrites.cs` looks for commands that just assign constants or parameters to variables with a fixed address.
The backend determines symbols for them and `takt mosaic-verify` the addresses; Home Assistant then writes them without the mailbox. The reason why
a command needs the mailbox is in the catalog and in the export listing.

`IrLowering.Commands.cs` generates the dedicated HA mailbox and a configurable number of web mailboxes.
Before the main logic of the program, the PLC processes commands and reservations. A web reservation is valid until the command is processed
or until 3000 ms have elapsed. The PLC checks the identifier of the run, the number of the request and the token. When it discards an old
request, it keeps the previous acknowledgment. [Commands and rules for clients](/export-povely-a-klienti/).

`ExportCatalog` creates a logical catalog; `takt mosaic-verify` (in `Takt.Interop.Mosaic`) verifies the layout against the Mosaic map, adds the addresses and creates the XML and `TKBIND.JS` for the web and the catalog `entities.json` v2 for HA. The production gate is in C#; the Python check of the layout is an independent part of the tests. With `haDirectory`, the catalog is transferred to `//TAKT/ENTITIES.JSN`, possibly also `VAR.PUB` for v1 entities. After a change of the program, HA can thus refresh the entities from the PLC without a manual transfer of the catalog.
