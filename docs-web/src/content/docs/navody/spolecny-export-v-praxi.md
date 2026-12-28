---
title: Exporting a light and a blind with a profile
slug: spolecny-export-v-praxi
description: From the declaration of a light through building and uploading to the PLC to automatic loading of the device in Home Assistant and on your own web.
sidebar: { order: 80 }
diagnostics: [TK5021]
related: [export-web-a-ha, export-rozlozeni-a-konfigurace, export-povely-a-klienti, public-a-integrace, nastroje-a-mosaic]
sources: [TaktCompiler/docs/export-catalog.md, examples/CP1001Projects/ExportPilot/README.md]
---

This procedure uses the older `[Device("light")]` profile and a hand-written web page. In a new project, start with the guides [Your own web on the PLC](/web-na-plc/) and [Devices in Home Assistant](/home-assistant-v-praxi/), which use [entity contracts](/kontrakty-entit/).

The aim is to control one light from both the web and Home Assistant and to see its actual state in both. The PLC holds the state: the web and Home Assistant read it and send the PLC a request when it should change. From one description of the light, Takt prepares the data for both clients. There is no need to maintain two lists of addresses or to copy the state into communication variables by hand in the program.

This guide builds on an already working [Takt project in Mosaic](/nastroje-a-mosaic/#direct-builds-with-taktbridge). It uses a test light without a physical output, so that you can safely try both a command and the resulting state.

## 1. Describe the device and choose its instance

Save the source as `Svetla.takt`:

~~~takt verify=full
[Device("light")]
type Light
{
    bool state;

    [Control("on")]
    bool On { get => state; set => state = value; }
}

program House
{
    [Web(Name = "Kitchen", Id = "kitchen"), HaLight(Name = "Kitchen", Id = "kitchen")]
    Light kitchen;

    void Takt() { }
}
~~~

`[Device("light")]` selects the light profile; `[Control("on")]` exposes the `on` property for reading and writing. The getter returns the state, the setter changes it. Only the attributes of the instance decide to whom the device is offered. When a command comes from HA or the web, a handler created by the compiler calls the `On` setter; you do not need to call it in `Takt()` or process communication registers by hand.

To expose the same device in HA only, leave out `[Web]`; for the web only, leave out `[HaLight]`. Without either attribute the instance is not part of the shared export. Keep `Id` the same if you are only renaming the device. `[Public]` is not needed for this export.

The exact notation, other properties and profiles are in the [reference of export attributes](/export-web-a-ha/).

## 2. Set up the project and the target folders

For a project with a CP-1001, `Svetla.taktproj` in the folder of the Mosaic project can look like this:

~~~json
{
  "name": "Svetla",
  "target": "L",
  "sources": ["Svetla.takt"],
  "output": "out",
  "mosaicProject": ".",
  "export": {
    "webDirectory": "SendRoot/WWW",
    "haDirectory": "SendRoot/TAKT"
  }
}
~~~

For another PLC series, adapt `target` to the Mosaic project. There is no need to set the strategy or segments here: the default `full` and the fast segment with a period of 100 ms are enough for a small light. A larger device can later be divided with `split`; this does not change the declaration of properties or their use. Details are in the [export configuration](/export-rozlozeni-a-konfigurace/).

Both paths are relative to the `.taktproj`. `webDirectory` determines where the generated data templates and web bindings go. `haDirectory` lets you upload the device catalog to the PLC together with the program; without this setting, the catalog has to be given to the integration in another supported way.

## 3. Build in Mosaic and upload the program

1. Connect the project to TaktBridge according to the [guide to integrated builds](/nastroje-a-mosaic/#direct-builds-with-taktbridge). The required generated ST declarations (mainly `Svetla.public.st`, if the compiler asks for it) belong before the Takt source. Keep the order given by the build output and diagnostics.
2. In the Mosaic project, turn on automatic sending of newer files to the PLC (`autofiletransfer`). For the web, set up a sign-in account with the appropriate permission in the WebMaker project. The required settings of the PUBLIC export are given by the project diagnostics; if `.pub`, `.pux` or `.exp` files are sent to an older PLC, use a short name for sending with at most eight characters.
3. Build the whole project in the usual way. The integrated path runs Takt, Mosaic and the subsequent `takt mosaic-verify` check. Only after a successful check are the files with final addresses created. If the check finds a mismatch in the layout (error [TK5021](/diagnostika-taktu/#tk5021)), do not upload the program; remove the cause and build again.
4. Check the outputs and upload the verified build, including the files from `SendRoot`, to the correct test PLC. Check the RUN mode.

For a separate manual build, run `takt mosaic-verify Svetla.taktproj` after the Mosaic build (with the actual path to the map in `--map` if necessary). `takt build` alone does not assign the final PLC addresses and is no substitute for the subsequent check.

| Output | What it is for |
| --- | --- |
| `out/Svetla.export.json` | The shared catalog, after the check including the addresses of properties and command IDs. |
| `out/Svetla.export.txt` | An overview of the export size, strategies and segments. |
| `SendRoot/WWW/TKD<n>.XML`, `TKCMD.XML`, `TKBIND.JS` | Data templates, the command channel and bindings for the web. |
| `SendRoot/TAKT/ENTITIES.JSN` | The catalog for HA, in the PLC as `//TAKT/ENTITIES.JSN`. |

In combination with the original HA entities, `SendRoot/TAKT/VAR.PUB` is also created for their symbolic addresses. The file `ENTITIES.JSN` deliberately has the extension `JSN`, not `JSON`: the older Foxtrot supports 8.3 file names. Mosaic creates the necessary folders during the transfer.

## 4. Connect Home Assistant

Install the integration according to [Integration for Home Assistant](/home-assistant/#installation-and-updates).

1. In Home Assistant, open **Settings → Devices & services → Add integration** and choose **Takt**.
2. Enter the IP address of the running PLC reachable from HA. When the catalog is loaded from the PLC, there is no need to enter a local path to `entities.json` or `.pub`.
3. After the catalog has loaded, find the light entity named Kitchen. Turn it on and off. Its state should match the value of `kitchen.On` in the PLC.

The integration downloads the catalog through the EPSNET file service, not from the web XML. The catalog determines the types and identities of entities, the ranges to read and the commands. You make an ordinary program change in Takt, build it and upload it together with the new catalog. When the integration detects a new build, it loads the catalog by itself and updates the list of entities, including the removal of those that no longer exist. An ordinary change of the PLC program does not require a restart of HA.

If HA starts while the PLC is unavailable, the integration connects again as soon as the PLC is available. During an outage, the state is marked as unavailable; old values are no confirmation that the device works.

## 5. Connect a web page

Takt creates an interface for the web, not the design of the page itself. After the upload, `//WWW` contains templates for reading (`TKD<n>.XML`, or a shared `TKDATA.XML`), commands (`TKCMD.XML`) and `TKBIND.JS`. The HTML, CSS, SVG and JavaScript of the visualization are separate files. The graphical Web Designer is not required.

A complete working example is the project `examples/CP1001Projects/ExportPilot` in the repository. It has its own pages `SendRoot/WWW/PILOT.HTM` and `BLINDS.HTM` with the corresponding scripts, contains lights and blinds and uses the generated bindings. If you first want to try a finished visualization, build this project with the appropriate configuration of a test PLC, upload it including the web and open `PILOT.HTM` after signing in. If you use your own `Svetla` example instead, prepare a page that matches its instances and properties; the pilot pages are not a universal automatic UI generator.

A custom page uses `window.TaktExport` from `TKBIND.JS`, reads data at intervals appropriate to how it changes and sends requests to set values as a single POST to the command template. Before reading by address and before sending a command, it checks that the revision matches. How to implement a client is described in [commands and rules for clients](/export-povely-a-klienti/).

The web and HA can control the same device: a change from HA is visible on the page and vice versa. The actual state is read from the PLC, not from the other client. When developing your own page, do not use addresses copied by hand from a different build.

:::caution[Do not mistake the test light for a physical output]
Here the setter changes only `bool state`. Only in a real component do you connect the logic to the I/O. Safe limits, the interlock of opposite directions of a drive and reactions to faults belong in the PLC program, not in client JavaScript or an HA automation. A web sign-in account does not protect individual PLC addresses.
:::

## 6. When the device does not appear or respond

| Symptom | What to check |
| --- | --- |
| The build does not contain the device | `[Device]`, the required properties and `[HaLight]` or `[Web]` on the right instance. |
| HA does not find the catalog | `haDirectory`, the transfer of `SendRoot`, the actual file `//TAKT/ENTITIES.JSN` and the availability of EPSNET from HA. |
| The web returns an error or empty data | Signing in, the upload of the `//WWW` files, whether the PLC is running and up-to-date generated templates. |
| The client reports a different revision | Reload the page or let HA load the new catalog; check that the same PLC build and its files were uploaded. |
| A command is rejected | The result of the command, the profile, the permitted target and the argument limits. A custom client must write the whole request at once. |
| The state does not match yet after a command | The confirmation says that the PLC called the setter or method; the change of the device may take time, and the web invalidates its cache periodically. |

## 7. Deploying contracts on a CP-1001

For a CP-1001, set `"target": "L"` in `.taktproj` and both folders `SendRoot/WWW` and `SendRoot/TAKT` in `export` according to the [export configuration](/export-rozlozeni-a-konfigurace/). For a manual build, build in Mosaic for the L series and then pass its map to `takt mosaic-verify`. After the map has been verified and `SendRoot` transferred, the running program, `//WWW/TKBIND.JS` and `//TAKT/ENTITIES.JSN` must have the same revision.

Specify the web project from Web Designer in `.taktproj` with `"web": "web"`. Every build in Mosaic then packs it into `SendRoot/WWW` by itself. After uploading the files, open `TKLIVE.HTM` on the PLC. In Home Assistant, add the integration for the address of the CP-1001 according to the [guide](/home-assistant-v-praxi/).

An example of sources, contracts and a web model is in the repository in `examples/contracts`. The kinds of entities and the attributes are explained in [Entity contracts](/kontrakty-entit/).

Continue with [data layout and configuration](/export-rozlozeni-a-konfigurace/) if you need more devices or different polling periods. For individual PUBLIC symbols and the Teco API there is a separate guide, [Public and integration](/public-a-integrace/).
