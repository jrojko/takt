---
title: Storing and reading values in the PLC
slug: export-rozlozeni-a-konfigurace
description: The full and split strategies, groups of values, the refresh period and the files with addresses for the web and Home Assistant.
sidebar: { order: 246 }
diagnostics: [TK5014, TK5017, TK5018, TK5019, TK5020, TK5021]
related: [export-web-a-ha, export-povely-a-klienti, spolecny-export-v-praxi, nastroje-a-mosaic]
implementation: [exporty-a-webove-prehledy]
sources: [TaktCompiler/src/Takt.Compiler/IR/IrLowering.Export.cs, TaktCompiler/src/Takt.Compiler/Exports/ExportCatalog.cs, TaktCompiler/src/Takt.Interop.Mosaic/ExportVerification.cs, TaktCompiler/docs/export-catalog.md]
---

The web may need to read the position of a blind often, but it is enough to refresh other data rarely. And if a component has many auxiliary data members, it makes no sense to transfer them at every reading. Takt therefore makes it possible to choose **what will be in the memory block that is read** and **how the values read are divided into groups**. Changing this setting does not change the meaning of [the properties and commands of a device](/export-web-a-ha/).

## The `split` and `full` strategies

In the default mode `full`, the data of a whole instance form one contiguous block. That is simple for a small light. The mode `split` puts only the values of selected properties into the blocks that are read. It is suitable, for example, for a blind for which only the position and tilt are needed for display, while the program stores a number of auxiliary data about controlling the drive.

|  | `full` (default) | `split` |
| --- | --- | --- |
| What the client transfers | The whole block of the instance and any accompanying values. | Cells with the values of the selected properties. |
| A getter of the form `get => field` of the same type without a conversion | If the data member can be used directly, the client reads it inside the block of the instance. | If the data member can be used directly, the data member itself is in the block that is read; the instance refers to it. |
| A computed getter, a port or a `[Public]` data member | At the end of the cycle, the program writes the value to a separate cell after the block of the instance. | At the end of the cycle, the program writes the value to a cell of the corresponding segment. |
| Internal data members of the instance | They are part of the transferred block even if the client does not display them. | Nothing is copied into the block that is read because of them. |

The compiler does not change the chosen strategy by itself. `full` requires that it can verify the layout of the whole block. For types with references to interfaces, arrays of references, tracked strings, IEC blocks or `[IecExport]`, `Strategy = "split"` is needed (error [TK5020](/diagnostika-taktu/#tk5020)). With `full`, the whole instance is in a single segment, so `Segment` can be given only on the type or instance, not on individual properties (error [TK5014](/diagnostika-taktu/#tk5014)).

:::caution[What the client gets in the full mode]
The client also receives stored data members that have neither the attribute `[Status]` nor `[Control]`. If it is not to get some data in the transferred block, choose `split`. Even that does not restrict what can be read by a client that has direct access to the PLC memory.
:::

## Segments and refreshing data

A **segment** is a named group of values stored in one contiguous block of memory. For example, `fast` can carry the current position and `slow` data that the page does not need to refresh as often. The page can ask for the individual segments independently.

Every block is preceded by eight bytes of auxiliary data. The first two bytes form a **change mark**: a sixteen-bit counter that the PLC increases after processing the data of the segment according to its set period. By the mark, the web server recognizes when to stop returning a previously stored response. The period determines the refreshing of the mark, not how often the web or Home Assistant must send a query. Data can change between two increments, and the counter grows even if they have not changed.

Home Assistant uses EPSNET and reads the memory directly. It can therefore get a new value with an old mark. Matching marks guarantee neither matching values nor a consistent snapshot. After both a warm and a cold restart, the initial mark is derived from the PLC clock. The counter wraps around, and a shift or an invalid time can cause a mark to repeat. After a new connection, the client therefore loads the values again.

The compiler rejects a segment longer than 65,535 B (error [TK5018](/diagnostika-taktu/#tk5018)). If one segment or the summary block exceeds the capacity of one PLC web page (8,192 B), the compiler points out the limitation of the web transfer (warning [TK5019](/diagnostika-taktu/#tk5019)).

## Project configuration

~~~json
"export": {
  "strategy": "full",
  "segments": [ { "name": "fast", "period": 100 }, { "name": "slow", "period": 1000 } ],
  "webDirectory": "SendRoot/WWW",
  "haDirectory": "SendRoot/TAKT"
}
~~~

| Key | Default | Meaning |
| --- | --- | --- |
| `strategy` | `"full"` | The default layout for instances with `[Expose]` as well as for profiles. For a contract, `[Full]` or `[Split]` on the instance takes precedence; for a profile, its own `Strategy`. |
| `segments` | `fast` 100 ms, `slow` 1000 ms | Every item has a name (lowercase letters, digits or `_`) and a period of refreshing the mark in ms. A missing period means 100 ms, `0` means every cycle; the clock mark does not distinguish cycles shorter than 1 ms. |
| `webDirectory` | Not set | Where to copy the data files for the web after the check of the build. If the project also has an item `web`, the compilation also packs the web pages here. The path is relative to the project. With the automatic transfer turned on, Mosaic sends them from the given folder `SendRoot/WWW` to `//WWW` in the PLC. |
| `webBindings` | `compact` | The form of `TKBIND.JS`: `compact` contains only the data that the page reads, without indentation; `full` the whole indented slice of the catalog for debugging. The same is switched by `takt mosaic-verify --web-bindings full`. |
| `haDirectory` | Not set | Where to write the Home Assistant catalog as `ENTITIES.JSN` and, for older entities, also `VAR.PUB`. With the transfer turned on, Mosaic sends them from the given folder `SendRoot/TAKT` to `//TAKT`, from where the integration reads them. |

## Build and the check after Mosaic

The clients need to know the addresses valid for the program actually uploaded to the PLC. `takt build` creates `<name>.export.json`, a description of the devices, properties, limits and commands, and `<name>.export.txt` with the sizes of the blocks and an estimate of both strategies. The final addresses are supplied only by the Mosaic compilation. TaktAutomation then runs `takt mosaic-verify`, which verifies the layout against the map of the compilation and adds the addresses to the catalog and to the files for the clients.

| File | What it is for |
| --- | --- |
| `TKD<n>.XML` | A web template for reading one segment. |
| `TKDATA.XML` | One template for reading all data, if they fit in 8,192 B. |
| `TKRUN.XML` | Data about the running program. A direct command is verified here and sent to the same page. |
| `TKCMD.XML` | A web template for entering and acknowledging a command through a mailbox. It is created only when the program has such a command. |
| `TKBIND.JS` | Names, addresses and other data by which the page reads the values and puts together a command. It does not contain the design of the page. |
| `TKREV.JS` | The revision of the build and a hash of the content of `TKBIND.JS`. The page reads it without a cache and loads `TKBIND.JS?v=<hash>` from the browser cache, so it downloads the large file only after it changes. |
| `TKBIND.GZ` | The same as `TKBIND.JS` in gzip, about sixteen times smaller. The PLC web server does not compress, the page unpacks the file itself; when the browser cannot do that, it uses `TKBIND.JS`. |
| `entities.json` version 2 or 3 | The catalog for Home Assistant. EPSNET ranges have at most 246 B, one property that is read is not divided between ranges, and at most five readings are grouped into one datagram. |

If the layout does not match, `takt mosaic-verify` fails (error [TK5021](/diagnostika-taktu/#tk5021)), removes the generated web files, and the integration refuses the deployment. A manual upload does not run this check by itself; before it, the check has to be performed explicitly. The names `ENTITIES.JSN` and `VAR.PUB` respect the 8.3 limitation of older Foxtrots. The whole upload procedure is described in the [practical guide](/spolecny-export-v-praxi/), the format of the files in `TaktCompiler/docs/export-catalog.md`.
