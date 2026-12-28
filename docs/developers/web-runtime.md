# Web runtime: internals

A description of rendering, live data and packing for development. The [handbook](../../docs-web/src/content/docs/nastroje/web-runtime.md) describes the use.

Start a local static server from the root of the repository and open the [House overview](http://127.0.0.1:8765/runtime/#prehled).

```powershell
python -m http.server 8765 --bind 127.0.0.1 --directory TaktWeb
```

Any HTTP server for static files will do. The sample house is in [TaktWeb/demo](../../TaktWeb/demo/README.md); the runtime shows it when the address does not select another project. The prototype loads JSON and modules over HTTP. All resources are local and `MockProvider` serves the values. Changes of the simulation live in the browser session that is open.

| File | Contents |
|---|---|
| [demo/site.json](../../TaktWeb/demo/site.json) | Manifest, home page, frame, navigation, theme and local resources |
| [demo/pages/](../../TaktWeb/demo/pages/) | Overview, an SVG floor plan with selection, lists and an editable table |
| [demo/widgets/dum/](../../TaktWeb/demo/widgets/dum/) | The library `dum`, one file per widget: rows, details and composite energy; `library.json` with the name |
| [schema.json](../../TaktWeb/runtime/schema.json) | JSON Schema 2020-12 for the subset of the model used by the prototype |
| [model.js](../../TaktWeb/runtime/model.js), [app.js](../../TaktWeb/runtime/app.js), [renderers.js](../../TaktWeb/runtime/renderers.js) | Loading of the model, navigation, contexts, reactive bindings and the registry of renderers |
| [mock-provider.js](../../TaktWeb/runtime/mock-provider.js) | A catalog of 60 lights, 30 blinds, 9 circuits and other sources, values and simulated commands |

A change of the declaration of one row in the library shows in all its uses. A higher number of simulated instances in `mockDevices()` extends the collection view. The page `pudorys.json` sets the places of the marks on the floor plan.

Verification in Edge or Chrome needs Node.js with a native WebSocket (verified with Node.js 24). The script starts its own local server and a temporary browser profile.

```powershell
node TaktWeb/runtime/verify-browser.mjs "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe"
```

An existing directory for screenshots can be added after the path of the browser. The data model and MockProvider can be verified separately with the command `node TaktWeb/runtime/verify-provider.mjs`. The examples in the [TaktWeb overview](../../TaktWeb/docs/README.md) describe a practical deployment.

## Floor plans in the style of BLINDS.HTM

Elements and expressions for floor plans of the storeys.

| Element or expression | Meaning |
|---|---|
| `canvas` with `originX`, `originY`, `imageWidth`, `imageHeight` | The canvas starts to the left of or above the background. Elements can lie outside the image (negative `x`, `y`). |
| `grid` with the layout `floor` | A floor plan and a narrow column of the detail. The floor plan fits the height of the display, on the Designer canvas too. Up to a width of 900 px the detail is below it. |
| `symbol` | A drawing in a placed element: `bulb`, `wall`, `shower`, `pir`, `lock`, `ladder`, `ladderNarrow`, `fan`, `pump`, `heat`, `gate`, `shutter` around the center; `window`, `door`, `led`, `garage`, `bench`, `stove` fill the whole element. `active` turns the state on, `place.rotate` rotates. A drawing without an action lets a tap through to the element below it. `turnOn` and `turnOff` are actions for a tap on an already selected symbol that is off or on; the first tap only selects (`action`) and without data nothing is switched. |
| `blindPlan` | A blind as slats in the glass of a window: `position`, `tilt`, `opening`, `closing`, `side` (the side of the arrows: `left` or `right` for a vertical one, `top` or `bottom` for a horizontal one), `label`, `note`. Vertical or horizontal by the dimensions of the element. Without `tilt` (a garage door) the strips are solid and the description does not mention slats. |
| `badge` | A label with a text and the tone `neutral`, `ok`, `info`, `night`, `warn`, `alert`, `off`. |
| `blindPreview` with `variant: "window"` | A view of a window with a blind as in BLINDS.HTM. |
| `button` with `pressed`, `tooltip`, `style` | A pressed state by an expression, a tooltip and the style `primary` or `large`. |
| `table` with columns with `width` | The width of a column in proportion to the others, 1 without it. On a narrow display the row folds below itself and the widths are not used. |
| `value`, `stat` with `decimals` | A fixed number of decimal places. |
| `value` on a canvas | `second` adds another value (below the first, next to it in a wide element), `background` a background color and `transparency` its transparency in percent (default 12). The font follows the size of the element. |
| `visible` (on every element) | The element shows only with the value `true`. In the design it stays visible, half transparent. |
| `{"ref": "entity", "device": …, "key": "Regime"}` | Another entity of the same contract instance (mode, blind buttons). |
| `{"ref": "map", "value": …, "cases": {…}, "default": …, "missing": …}` | Conversion of a value by a table; `missing` applies without data. |
| `{"ref": "all", "of": […]}` | All conditions hold; without data the result is unknown unless some condition certainly does not hold. |

The detail selects a widget by the key of the variant in this order: the longest `@path` of the declaration, `profile#class` (the class of the device from the catalog, for example `takt.cover#garage`), `profile`. An input of a widget can state a class too (`"profile": "takt.cover#blind"`). The Designer then checks the properties only of the devices that belong to the class. The Runtime neither shows nor offers entities whose `Clients` in the catalog do not contain `web`.

## Overview pages

Elements for the overview of the house and the pages Weather, Irrigation, Garden and Alarm.

| Element or property | Meaning |
|---|---|
| `text` with `format` | In a Czech web `date` → „21.12.2026“, `datetime` → „21.12.2026 06:30“, `time` → „06:30“, `duration` (ms) → „12:05“ (minutes and seconds, longer ones with hours). The zero PLC date (1970-01-01) shows as “—”. The formats match the original WebMaker pages. |
| `field` with `scale` and `unit` | A number in other units than the property has: `value / scale` is shown, `input · scale` is written. A duration in ms is thus edited in minutes (`scale` 60000, `unit` “min”). `min`, `max` and `step` are in the displayed units. |
| `grid` with the layout `cards` | Cards (panels) side by side, at least 290 px. On a phone one below another. |
| `grid` with the layout `stats` on a phone | Summaries two side by side, without icons. |
| the icons `temperature`, `wind`, `gauge`, `alarm`, `garden`, `heat`, `home`, `grid` | For summaries and navigation. |
| `coverView` | A view of a garage door (`kind: "garage"`), a sliding gate (`"gate"`) or a summary of blinds (`"blind"`): `position` 0 closed to 100 open, an arrow flashes during `opening` and `closing`. Below the picture is the `label` and the state, which `note` can replace. |
| `tank` | A tank with a level: `value`, full at `max`, `unit`, `decimals`. `shape: "well"` draws a drilled well. Below the limit `low` the water is red. |
| `forecast` | A weather forecast for the place `latitude`, `longitude`: the next 24 hours by three (`daysOnly` turns them off) and `days` days (default 7). See [Weather forecast](#weather-forecast). |
| `saunaView` | A sauna: `active` tints the cabin, `heating` shows a burning stove. |
| `row` with the layouts `scenes` and `tiles` | `scenes` spreads pictures of gates and tanks evenly, `tiles` puts small elements close to each other. |
| `column` with the layout `list` | Rows with a label on the left and a value, switch or field on the right. |
| `grid` with the layout `dashboard` | Three columns of panels, the first wider. Up to a width of 900 px the third is below them, on a phone all are below each other. |
| `grid` with the layout `columns` | Equally wide columns side by side, at least 240 px. On a phone below each other. |
| `row` with the layout `values` | Summaries (`stat`) closely on one row, a small label above the number and no icons. Up to a width of 900 px a few side by side. |
| `row` with the layout `energy` in a panel | The summaries have no frames of their own, the panel is one block. |

When a property with a duration is inserted, the Designer offers a field in minutes; it inserts a read-only value (date, time, duration) as a `text` with a format.

## Weather forecast

The element `forecast` ([forecast.js](../../TaktWeb/runtime/forecast.js)) downloads the forecast from [Open-Meteo](https://open-meteo.com) directly in the browser; the PLC takes no part. The device therefore needs the internet. The service needs no key or registration and is free for non-commercial use; the data have the CC BY 4.0 licence, so the element states the source.

- Only the location rounded to two decimal places (about 1 km) is sent.
- It is downloaded once every half hour at most and saved in `localStorage`, so neither moving between pages nor a reload repeats it.
- Without the internet the last forecast stays for 24 hours at most. After 2 hours the element says that it cannot be refreshed. The outage does not affect other elements of the page.

Verification without a network: `node --test TaktWeb/runtime/forecast.test.js`.

## Height of a page

A page is not divided into screens. It is designed to fit the display, and when it is higher, all of it scrolls; the navigation stays in place. The sizes of displays for the Designer are in `site.json` in the field `displays`. The Runtime does not use them and the package for the PLC does not contain them.

## Color mode

A button in the side panel rotates the modes Light, Dark and System (`prefers-color-scheme`). The choice is saved in the `localStorage` of the browser. [theme.js](../../TaktWeb/runtime/theme.js) sets the attribute `data-theme` (`light` or `dark`) on `<html>`; a short script in [index.html](../../TaktWeb/runtime/index.html) does so before the first rendering. The colors are variables in `:root` of the file [style.css](../../TaktWeb/runtime/style.css); the dark mode overrides them in the single block `:root[data-theme="dark"]`. The colors from `site.json` apply to the light mode, the dark mode takes only `accent` from them. In the dark mode the background of the canvas (`canvas`) is inverted, so a light floor plan has dark rooms and light walls.

## Language

`site.language` (`"cs"` or `"en"`; a web without the key is older and stays Czech) is set by `Runtime` and `start.js` before the first text is created. `i18n.js` translates the texts ([rules](web-designer.md#languages)); the script of every web carries the Czech wording. The language of the page and the text during loading are in the HTML: both `WebPackage.cs` and `pack-foxtrot-l.mjs` choose `page-en.html` or `page-cs.html`, which `build-runtime.mjs` prepares.

## Live reading and commands

`index.html?project=live` loads `site.json`, pages, widgets, the static runtime files and `TKBIND.JS` from the same folder. It looks for shared libraries in the form `shared:<name>` under `shared/<name>/`. The web server of the PLC serves the files `TKD*.XML`, `TKRUN.XML` and `TKCMD.XML`. `takt mosaic-verify` creates them together with the bindings for the given build.

A layout prepared in the Designer is used on the PLC with the same file model. The Runtime reads the segments by their period and in every response checks the program revision and the fingerprint of the upload (`S70..S73`), which it remembered before loading the bindings. After a change it writes nothing and reloads the page, at the earliest 30 s after the previous load.

- **Direct command** (`direct` in the bindings, [D-107](../../TaktCompiler/docs/design-decisions.md#d-107-common-commands-from-the-web-by-a-direct-write)): the runtime checks the values, reads `TKRUN.XML` (RUN, revision, fingerprint) and sends one POST. The response of the same program is the confirmation. Then it reads the segments again.
- **Other commands** (`[Checked]`, computations, groups) go through the mailbox in `TKCMD.XML`, after the same check. The result says that the PLC handler accepted them.
- The runtime reports an **uncertain result** and does not repeat the command by itself.

## Deployment to the Foxtrot L series

A Takt project with the items `"web"` and `"export": { "webDirectory": "SendRoot/WWW" }` does not have to pack anything: `takt mosaic-verify` does it at every build in Mosaic ([D-111](../../TaktCompiler/docs/design-decisions.md)). The compiler carries a prepared runtime. After a change of the files in this folder renew it and build the compiler again, otherwise the build ends with an error:

```powershell
node TaktWeb/runtime/build-runtime.mjs
```

Packing by hand serves the Web Designer and webs without a Takt project. The CP-1001 uses 8.3 file names. The following command from the root of the repository packs a web project with pages and widgets to `TKLIVE.HTM`, `TKLIVE.JS` and `TKSTYLE.CSS`. If the project has shared libraries, add the path of their root as the third argument.

```powershell
node TaktWeb/runtime/pack-foxtrot-l.mjs [--index] <web-project> <output-folder>
```

Put the contents of the output folder and `TKBIND.JS` with `TK*.XML` from `mosaic-verify` in `SendRoot/WWW` and transfer them from Mosaic together with the program. Open `TKLIVE.HTM` on the PLC. With `--index` it also creates `INDEX.HTM`, which redirects to `TKLIVE.HTM`, so both the web server after signing in and the address of the PLC without a page open this web instead of the WebMaker pages. A Mosaic project with its own WebMaker pages does not use `--index`. The package opens in the live mode. If signing in is required, use the account of the PLC web. The package versions the script and the style by their contents. The web server of the PLC does not compress, so the package also writes `TKLIVE.GZ` (the script in gzip), and `TKLIVE.HTM` unpacks it with a small embedded loader through `DecompressionStream`; without that or without the file it loads `TKLIVE.JS`. In the same way the runtime reads `TKBIND.GZ` from `mosaic-verify` and otherwise `TKBIND.JS`. Upload files larger than one datagram to the CP-1001 with Mosaic. The runtime reads the small `TKREV.JS` with the revision and the fingerprint of the contents of the bindings without a cache and takes `TKBIND.JS?v=<fingerprint>` from the cache of the browser. It loads a copy with another fingerprint (an unfinished upload) again; without `TKREV.JS` it loads `TKBIND.JS` without a cache as before.
