---
title: Web Designer
slug: web-designer
description: Designing pages over the project catalog, previewing them with simulated data and uploading the web to a PLC.
sidebar: { order: 70 }
related: [web-na-plc, web-runtime, kontrakty-entit, taktproj]
sources: [docs/developers/web-designer.md, TaktWeb/designer/server.mjs, TaktWeb/designer/host/project-host.mjs]
---

Web Designer is a page editor that runs in a browser on your computer. It offers devices from the catalog created by the compiler, so you cannot get the address or the type of a value wrong. The [guide](/web-na-plc/) takes you through your first page.

## Starting

You need Node.js 20 or newer. From the root of the repository:

```powershell
node TaktWeb/designer/server.mjs --project C:\Projects\FirstCycle\FirstCycle.taktproj
```

In an unpacked package the server is `designer\server.mjs`; give the path of the compiler with the option `--takt`.

On Windows, a double-click on `designer\start-designer.bat` is enough; `stop-designer.bat` stops it. Their messages are in Czech when the environment variable `TAKT_DESIGNER_LANGUAGE` is `cs`. The Designer is available only from this computer at `http://127.0.0.1:8766/designer/`.

| Option | Meaning |
| --- | --- |
| `--project <.taktproj>` | The project opened at startup. |
| `--shared-library <folder>` | A shared widget library. The default is `Documents\Takt\Widget library`, on a Czech system `Knihovna widgetů`; an existing folder takes precedence. |
| `--takt <takt.exe>` | The compiler for **Build project**. Otherwise the compiler built in the repository is used. |
| `--port <number>` | A different port. |
| `--no-window` | Does not open a browser window. |

## Language

The Designer speaks Czech and English. At first start it follows the language of the browser, later the choice in **View → Language**.

The web has its own language, independent of the language of the Designer. Set it in the web properties with **Web language**; it is saved in `site.json` as `"language": "en"`, and the Designer writes it into every new web. An older web without this key stays Czech. It determines the messages, the format of numbers and dates, and the default texts of new elements. Names and texts that you wrote are not translated. A new web gets the language of the Designer.

## Web files

| File | Contents |
| --- | --- |
| `web/site.json` | The name and language of the web, navigation, colors, home page, displays for the preview. |
| `web/pages/<id>.json` | One page. |
| `web/assets/` | Images, for example floor plans. |
| library folder | Your own widgets, each in its own file. |

The web folder is given by the [`web`](/taktproj/#web-and-home-assistant) key in the project. You can also edit the files by hand: the Designer notices a change on disk and asks if there is a conflict. It reformats a file when saving it.

## Workflow

1. **Build project** refreshes the device catalog. You need it after every change of `[Expose]` or attributes.
2. Drag a device from the **Components** tab onto the page or a floor plan. Choose how it should be displayed.
3. In the element properties, set bindings and actions. Only sources of the matching type are offered; unsuitable ones are disabled with an explanation.
4. **F5** switches between **Design** and **Preview**. The **Simulation** tab demonstrates normal operation, a slow response, stale data, an outage and a rejected command.
5. **Diagnostics** shows errors. Click one to go to the faulty element.
6. Save with Ctrl+S.

| You need | Use |
| --- | --- |
| The same for all devices of an array | A collection: one template for all items. |
| Your own repeated element | A widget. A change shows up everywhere it is used. |
| The same widgets in several projects | A shared library. The web refers to it as `shared:<name>`. |
| Markers on a floor plan | A free canvas with an image in the background. |
| To try a phone and a tablet | **View → Edit displays**. |

## Packing and uploading

During a build in Mosaic, the web is packed by itself. You need the buttons only when pages change without a change of the program:

| Button | What it does |
| --- | --- |
| **Pack for the PLC** | Writes the web files to `export.webDirectory`. Uploads nothing to the PLC. |
| **Upload the web to the PLC** | Compares the web with the PLC, uploads only the changed files after confirmation and verifies them. The program keeps running. |

The Designer refuses the upload if the PLC is not running the same build of the same project. In that case, upload the program from Mosaic. The first time, it suggests the PLC address according to the Mosaic project; check it. After the upload, refresh the page in the browser.

## Limitations

- The Designer does not show real data from a PLC. That is what the web uploaded to the PLC is for.
- Spacing and column widths cannot be set freely, only by choosing a layout.
- Colors apply to the whole web.
- Undo steps are lost for a file that another editor changed in the meantime.
