---
title: Your own web on the PLC
slug: web-na-plc
description: From exposing the lamp through designing a page and previewing it on the computer to opening the web hosted on the PLC.
sidebar: { order: 50 }
related: [nasazeni-na-plc, web-designer, web-runtime, kontrakty-entit, export-rozlozeni-a-konfigurace, home-assistant-v-praxi]
diagnostics: [TK5021]
sources: [examples/handbook/web-and-ha/FirstCycle.takt, examples/handbook/web-and-ha/FirstCycle.taktproj, examples/handbook/web-and-ha/web/site.json, examples/handbook/web-and-ha/web/pages/lamp.json, docs/developers/web-designer.md, docs/developers/web-runtime.md]
---

You will now control the lamp from the [first project](/prvni-projekt/) from a browser. The page is served by the PLC itself: no other server or cloud is needed. The program holds the state of the lamp; the page only reads it and sends a request to change it.

## Prerequisites

- The program works [in the simulator](/simulator-a-hledani-chyb/) and you know how to [upload it to a PLC](/nasazeni-na-plc/).
- An L series PLC (CP-1001). Other series have not been tried with this web.
- A Mosaic project with [TaktBridge](/nastroje-a-mosaic/#direct-builds-with-taktbridge).
- For graphical design, Node.js 20 or newer and a checkout of the Takt repository with its packages installed (`npm ci` in its root). You can use the finished page from this guide without the Designer too.

## 1. Expose the lamp

Add two attributes to the variable. `[Switch]` says that it is a switch that can be both read and set. `[Expose]` offers it to clients under the permanent identifier `lamp`.

```takt source=examples/handbook/web-and-ha/FirstCycle.takt
```

The behavior of the program has not changed. The button still toggles the lamp, and the web is just another way to change the same variable. So you can click the lamp at any time, and the next press of the button inverts it again.

`"lamp"` is the identity of the device. You can change the name `Kitchen lamp` at any time, but not the identity: pages and Home Assistant refer to it. Other kinds of devices, such as a dimmable light or a blind, are described in [entity contracts](/kontrakty-entit/).

## 2. Complete the project

```json source=examples/handbook/web-and-ha/FirstCycle.taktproj
```

`web` is the folder with the page sources. `export.webDirectory` is the folder that Mosaic transfers to `//WWW` in the PLC during an upload. `haDirectory` and `homeAssistant` are used only in the [next guide](/home-assistant-v-praxi/). All paths are relative to the `.taktproj` file, which should be in the folder of the Mosaic project.

```powershell
takt build FirstCycle.taktproj
```

**Expected result:** `out` now also contains the catalog `FirstCycle.export.json` and the source `FirstCycle.public.st`, and the output reports `1 contract entit(ies)`. The catalog has no addresses yet; only Mosaic determines them.

## 3. Design a page

Finished files to download: [site.json](/generated/examples/web-and-ha/web/site.json.txt) and [lampa.json](/generated/examples/web-and-ha/web/pages/lamp.json.txt). Save them without the `.txt` extension as `web/site.json` and `web/pages/lamp.json`. `site.json` describes the whole web, and each page has its own file:

```json source=examples/handbook/web-and-ha/web/pages/lamp.json
```

The `field` element reads the `Value` property of the device `contract:lamp:` and writes a new value to it after a click. `contract:` means a device exposed with `[Expose]`, followed by its identifier. After the last colon comes the member key; a standalone variable has it empty.

You can assemble the same thing with the mouse in Web Designer. Run it from the root of the repository with the path to your project:

```powershell
node TaktWeb/designer/server.mjs --project C:\Projects\FirstCycle\FirstCycle.taktproj
```

With the Web Designer package, use `designer\server.mjs` from its folder and add the option `--takt` with the path of `takt.exe`.

1. In the component catalog, find **Kitchen lamp** and drag it onto the page.
2. Save the changes (Ctrl+S).
3. Press **F5** to switch to the preview and click the switch.

**Expected result:** the switch in the preview changes state. The data is simulated; the Designer does not connect to the PLC while you design. The **Simulation** tab can also demonstrate a slow response, an outage and a rejected command. Details are in [Web Designer](/web-designer/).

## 4. Build in Mosaic

1. Add `out\FirstCycle.public.st` to the Mosaic project, followed by `FirstCycle.takt`. For a manual build, use `FirstCycle.mos` instead of the latter.
2. Turn on generation of the `.pub` file and automatic sending of files to the PLC. The names of the options are in [Public and integration](/public-a-integrace/#set-up-the-export-in-mosaic).
3. In WebMaker, create a web user who is allowed to change values.
4. Use **Build all**. After a successful build, `takt mosaic-verify` runs by itself: it compares the memory layout with the map, fills in the addresses and packs the pages.

For a manual build, run the check yourself:

```powershell
takt mosaic-verify FirstCycle.taktproj --map Sysgen\FirstCycle.map
```

**Expected result:** the output contains `mosaic-verify: PASS` and the `SendRoot\WWW` folder contains the files below. If the check fails (error [TK5021](/diagnostika-taktu/#tk5021)), do not upload anything.

| File | Contents |
| --- | --- |
| `TKLIVE.HTM`, `TKLIVE.JS`, `TKLIVE.GZ`, `TKSTYLE.CSS` | Your pages and the program that renders them. |
| `INDEX.HTM` | Redirects from the PLC address to `TKLIVE.HTM`. It is not created if the folder contains the home page of another web. |
| `TKBIND.JS`, `TKBIND.GZ`, `TKREV.JS` | Addresses of the values and the build identifier. |
| `TKD1.XML`, `TKRUN.XML` | Templates through which the page reads and writes. |

## 5. Upload and open

Upload the program together with the `SendRoot` folder according to [Preparing and uploading to a PLC](/nasazeni-na-plc/#5-upload). Then open the PLC address in a browser, or `TKLIVE.HTM` directly, and sign in as the WebMaker user.

**What changes in the PLC** is the program and the files of the same name in `//WWW`. Your own WebMaker pages with other names stay.

## 6. Verify

1. The page shows the actual state of the lamp.
2. After you click the switch, `G_lamp` changes in the Mosaic debugger.
3. After you press the button, the change appears on the page.
4. Turn the PLC off. The page must show that the data is not valid, not present the last state as the actual one.

After every further change of the program, always upload both the program and the files from the same build. An open page recognizes a changed build, writes nothing and reloads itself. If you change only the look of the pages, **Upload the web to the PLC** in the Designer is enough and the program keeps running.

:::caution[Signing in to the web does not protect individual values]
Whoever signs in with an account that has write permission can change everything that is exposed. Limits and interlocks belong in the PLC program. Do not expose the PLC web to the internet.
:::

## When it does not work

| Symptom | What to check |
| --- | --- |
| The lamp is not in the Designer catalog. | Did `takt build` run, and does the variable have `[Expose]`? |
| `SendRoot\WWW` is empty. | Did `takt mosaic-verify` run, and is `export.webDirectory` set? |
| The browser opens the original web. | Open `TKLIVE.HTM` directly. |
| The page reports a different build. | Upload the program and `SendRoot` from the same build. |
| The value can be read but not changed. | Does the signed-in user have write permission? |

The next step is [devices in Home Assistant](/home-assistant-v-praxi/).
