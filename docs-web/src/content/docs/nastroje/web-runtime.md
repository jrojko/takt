---
title: Elements and behavior of the web on the PLC
slug: web-runtime
description: Building blocks of pages, expressions, display of values and the behavior of the web with commands, outages and a new program.
sidebar: { order: 80 }
related: [web-designer, web-na-plc, export-povely-a-klienti, export-web-a-ha, kontrakty-entit]
sources: [docs/developers/web-runtime.md, TaktWeb/runtime/schema.json, TaktWeb/runtime/plc-provider.js, TaktWeb/runtime/pack-foxtrot-l.mjs]
---

The runtime is a program in the browser that renders the web from the page descriptions and the project catalog. The PLC only stores its files; control does not depend on it. Most of the options below can be set [in the Designer](/web-designer/); you need their names when editing the JSON by hand.

## Page elements

| Element | What it is for |
| --- | --- |
| `text` | Text or a value. `format`: `date`, `datetime`, `time`, `duration`. A date that is not set is shown as "—". |
| `value`, `stat` | A number with a unit, `stat` with a label as a summary. `decimals` gives the number of decimal places. |
| `field` | An editable value or a switch. `scale` and `unit` convert units: with a `scale` of 60000, a duration in ms is entered in minutes. |
| `button` | An action. Its look is given by `style`: `primary` or `large`. |
| `table` | A table of devices, stacked on a phone. |
| `row`, `column`, `grid` | Layout. Named variants: `cards`, `stats`, `list`, `tiles`, `dashboard`, `columns`, `floor` and others. |
| `canvas` | A free area, for example a floor plan with an image. |
| `symbol`, `blindPlan`, `badge` | A marker, a blind and a badge on a floor plan. |
| `coverView`, `blindPreview`, `tank`, `saunaView` | An illustration of a gate and blinds, a tank and a sauna. |
| `panel`, `image`, `link` | A framed group, an image and a link. |
| `repeat`, `search` | Repeating a template for a collection of devices and searching in it. |
| `widget`, `detail` | Your own widget and a widget chosen by the kind of device. |
| `forecast` | The [weather forecast](#weather-forecast). |

Every element can have `visible`: it is displayed only when the value is `true`. The complete list of elements and their required fields is in the schema `TaktWeb/runtime/schema.json`, which the Designer uses to check pages.

## Expressions

Instead of a fixed value you can use an object with the key `ref`:

| `ref` | Meaning |
| --- | --- |
| `property` | A property of a device. |
| `state` | The state of the page, for example the currently selected device. |
| `input` | An input of a widget. |
| `item` | The item of the collection with which the element is repeated. |
| `count` | The number of devices that meet a condition. |
| `entity` | Another entity of the same device, given by `key`. |
| `event` | The value the user has just entered. |
| `map` | A conversion according to the `cases` table with the values `default` and `missing`. |
| `all` | All conditions in `of` hold. |

Without valid data the result is unknown. The element then does not show the last value as the actual one.

## Reading and commands

- **Reading:** the page polls according to the periods of the segments. In every response it checks that the data comes from the same build.
- **Command:** before sending, it checks the limits, the RUN state and that the program matches. Then it sends a single request and reads the values again.
- **Uncertain result:** it reports this and does not repeat the command. Check the actual state and decide yourself.
- **New program in the PLC:** the page writes nothing and reloads itself. If it still does not match the program after that, upload the program and the files from one build.

The exact rules are in [Commands and clients](/export-povely-a-klienti/). The runtime offers only devices that have the web allowed in the catalog.

## Appearance

In the side panel, the user chooses light or dark mode, or follows the system. The choice stays in their browser. The colors from `site.json` apply to light mode; dark mode takes over `accent` from them.

## Language

The key `"language"` in `site.json` is `"en"` or `"cs"`. A web without the key is older and stays Czech. It controls the messages of the runtime, numbers and dates: an English web shows `21 Dec 2026` and a decimal point. Texts of the pages and names from the program stay as they are written.

## Weather forecast

`forecast` downloads data from [Open-Meteo](https://open-meteo.com) directly in the browser, so the device needs the internet. The PLC takes no part in it.

- Only the location, rounded to about a kilometer, is sent.
- Data is downloaded at most once every half hour. Without the internet, the last forecast stays for at most 24 hours.
- The service is free for non-commercial use only and requires attribution, which the element displays.

## Trying it locally

Try the pages [in the Designer with the F5 key](/web-designer/#workflow). Only the web uploaded to the PLC shows real data, because the values are supplied by its web server.

## Packing

`takt mosaic-verify` packs the web into `export.webDirectory` during every build. The [list of files](/web-na-plc/#4-build-in-mosaic) is in the guide. You can pack a web without a Takt project by hand:

```powershell
node TaktWeb/runtime/pack-foxtrot-l.mjs --index web SendRoot/WWW
```

`--index` adds `INDEX.HTM`, which opens this web from the PLC address. Do not use it if you want to keep the WebMaker home page. A project with shared libraries needs their folder as the third argument.
