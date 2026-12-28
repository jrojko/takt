---
title: Public and integration of individual values
slug: public-a-integrace
description: Publishing individual symbols through PUBLIC, the original HA entities and webViews.
sidebar: { order: 90 }
related: [nastroje-a-mosaic, spoluprace-s-iec, atributy-a-integrace, export-web-a-ha, spolecny-export-v-praxi, diagnostika-taktu]
diagnostics: [TK0100, TK0101, TK5006, TK5007, TK5009, TK5010, TK5011, TK5012]
sources: [TaktCompiler/docs/web-view-design.md, TaktCompiler/src/Takt.Compiler/Exports/PublicExports.cs, TaktCompiler/src/Takt.Compiler/Exports/HaCatalog.cs, TaktCompiler/src/Takt.Compiler/Exports/WebView.cs, TaktCompiler/src/Takt.Compiler/IR/IrLowering.WebView.cs, TaktCompiler/src/Takt.Interop.Mosaic/MosaicSettings.cs, examples/05-public-home-assistant/README.md, examples/handbook/public/Integration.takt, examples/handbook/public/Integration.taktproj, examples/handbook/public/Status.webview.json]
---

This chapter describes how to publish individual symbols and the original symbolic bindings. For new projects, use [entity contracts](/kontrakty-entit/). For devices with the `[Device("light")]` or `[Device("cover")]` profile, use the [export with a profile](/spolecny-export-v-praxi/): Takt prepares memory for reading values, command handling and a catalog that Home Assistant loads from the PLC. Both mechanisms can exist side by side in one project; `[Public]` still has its own meaning.

This test project has two signals: Home Assistant writes the requested state to `command`, and the running PLC copies it to `indicator` in its cycle. The web overview only displays the indicator. This is a demonstration on simulated variables, not safety logic for a physical output.

```takt source=examples/handbook/public/Integration.takt
```

## Choose how to publish

| Need | Notation and result |
|---|---|
| Read and write a variable through the ordinary PUBLIC interface | `[Public]` → `{PUBLIC}` → the `.pub` file from Mosaic. |
| Show a result of the program; the client is not meant to write it | `[PublicOut]` → `{PUBLIC_OUT}` → an output PUBLIC item. Check the direction of structure members in PUX V3; a mere `.pub` cannot always express it. |
| Expose a value for the Teco API | `[PublicApi]` → `{PUBLIC_API}` → `TecoApi.pub` from Mosaic. It is not the same as `[Public]`. |
| Expose a typed entity for Home Assistant | An entity attribute, for example `[HaSwitch]`, publishes the necessary symbols and adds a record to `entities.json`. |
| Prepare data for your own web interface of the PLC | Add `webViews` to the project; the field layout and a client description are generated. |
| Describe a device once for both a static page and Home Assistant (state, commands, segments) | A [contract](/kontrakty-entit/) on the type and `[Expose]` on the instance, or the older `[Device("…")]` profile on the type and `[Web]`/`[HaLight]`/`[HaCover]` on the instance → a catalog, `TK*.XML` templates, `TKBIND.JS` and `entities.json` version 2; see [export with a profile](/spolecny-export-v-praxi/). |

The supported targets, named array elements, `[NotPublic]` on a structure member and edge cases are in the [attribute reference](/atributy-a-integrace/). Attributes are not user access control; expose only the values that the client really needs.

## Prepare the metadata and build

Save the first example as `Integration.takt`. Put the project `Integration.taktproj` in the same folder:

```json source=examples/handbook/public/Integration.taktproj
```

The file `Status.webview.json` says that the Boolean indicator is stored in bit 0 of the field `web_demo.status`:

```json source=examples/handbook/public/Status.webview.json
```

All keys are listed in the [web overview description](/webove-prehledy/).

```powershell
takt build Integration.taktproj
```

Among others, these lines appear in the ST declaration:

```text
command {PUBLIC} : BOOL;
indicator {PUBLIC_OUT} : BOOL;
```

`out/Integration.files` puts `Integration.public.st` before `Integration.mos`. Separately, `entities.json` with the entity `demo_switch` and `web_demo.web.json` with the layout of states are created. These two JSON files are not part of the Mosaic build. The name `web_cmd` is required in the description, but this read-only overview creates no writable command channel in the PLC.

## Set up the export in Mosaic

Add the inputs to the Mosaic project in the order given by `.files`. Open the project settings for generating public variables. You can check the options below in the `[filesystem]` section of the `.PLC` file; set them in Mosaic, not by editing the export by hand.

| Option | What it means for deployment |
|---|---|
| **Assembler (.pub file)** (`genpub=1`) | The basis: an export of the names and addresses that the client needs. |
| **XML (.pux file)**, V3, UTF-8 (`genpuxver=3`, `puxutf8=1`) | Recommended mainly for the typed structure, more precise directions and names or comments with accented letters. |
| **IEC 1131 (.exp file)** (`geniecexp=1`) | A recommended IEC description of the published variables. |
| **Auto send newer files to PLC** | If an application on the PLC reads them, also turn on the transfer of the required `.pub`, `.pux` and `.exp` files (`autofiletransfer`, `sendpub`, `sendpux`, `sendexp`). |

On F2 with the command-line MosaicL, the ordinary PUBLIC export corresponds to `-epub` and the Teco API output to `-pub`. When `mosaicProject` or `ioConfig` points to an actual Mosaic configuration, `takt check` or `build` can warn about missing exports or settings (warning [TK0101](/diagnostika-taktu/#tk0101)). Even then the compiler does not change them.

## Connect a client to outputs of the same build

The following procedure concerns symbolic HA entities and `webViews`, not the command mailboxes of the shared export. In a project with a v2 catalog and `haDirectory`, symbolic v1 entities can be loaded from the catalog on the PLC together with `VAR.PUB`.

- **Home Assistant:** use a compatible integration that loads `entities.json` and looks up symbols of the same name in the `.pub`. Takt attributes do not install devices into Home Assistant by themselves. `[HaButton]` only provides a command bit; you write its handling and reset in Takt. The abilities of the client and what the compiler can describe are two different things. For text sensors, an older client needs support for `STRING[N]` and its encoding; check support for `double`/LREAL separately.
- **Web:** the page and its access to PLC data are a layer of their own (for example WebMaker). The `.web.json` says how to unpack the state and which codes to use; it does not generate the HTML or JavaScript of the page. A custom element from the example reads `web_demo.status`; bit 0 corresponds to `indicator`. The `lights` and `commands` groups also generate command processing. Use the codes from the current metadata, not ones derived by hand from the order of elements in an old file.
- **Matching builds:** deploy the metadata and the correct symbol export again together with the changed PLC program. The `revision` identifier in both JSON files corresponds to the value of `TaktRevision` in the program. It is neither the version of the documentation nor a commit number. If the client does not check the match, verify it before using data or commands.

Commands of a web overview are consumed before the main Takt cycle and the channel is cleared; states are prepared only after the main cycle and the attached ST programs. The channel is neither a queue nor a confirmation of a command. Two writes in quick succession can overwrite each other.

## When the client does not see the state

1. In Mosaic, check that the `.pub` was created and that it comes from the current build, not from an earlier attempt.
2. Look up the symbol exactly according to the `.pub` and the metadata. Internal xPRO debugging names are no substitute for published names. For an array or structure, check the path including the index and the direction.
3. Compare the revisions and check the type of value that the client can really read. The compiler rejects an invalid web definition (error [TK5012](/diagnostika-taktu/#tk5012)) as well as conflicting entity identifiers (error [TK5010](/diagnostika-taktu/#tk5010)).
4. In the simulator, change `command` and watch `indicator`; connect the actual control of a physical device only after you have verified the command interface and the safe limits in the PLC program.
