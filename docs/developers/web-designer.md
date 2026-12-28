# Web Designer: internals

A description of the web editor for development. The [handbook](../../docs-web/src/content/docs/nastroje/web-designer.md) describes the use.

## Relation to contracts

The Designer loads `contractCatalog` from the output of `takt build` or `takt mosaic-verify`. A widget can require the ID of a contract, for example `house.water_tank`. Concrete entities offer the properties and commands they have. For a collection the common members are available. The [live runtime mode](web-runtime.md#live-reading-and-commands) runs the same model with real data.

## Running

The Designer needs Node.js 20 or newer and a web browser. The editing itself needs no npm packages, only packing the web for the PLC uses `esbuild`. The server is available only on this computer, by default at `http://127.0.0.1:8766/designer/`.

On Windows a double click on `start-designer.bat` is enough. A Chrome window opens, or the default browser. **File → Open → Browse…** offers a Windows dialog for a `*.taktproj` file. The project and another port can also be given at the start:

```bat
start-designer.bat --port 18766 --project D:\Projects\House
```

If the Designer already runs on the chosen port, the batch file opens the existing session and does not load the new project from the command line. It refuses another service on the same port. After you save your changes, `stop-designer.bat` ends a server started by the batch file, in the example above `stop-designer.bat --port 18766`.

When started by hand from the root of the repository, the server can open an application window in Microsoft Edge. Without Edge you can open the address printed in the terminal by hand. A server started directly with Node.js is ended with Ctrl+C in its terminal.

```powershell
node TaktWeb/designer/server.mjs
```

Options:

| Option | Meaning |
|---|---|
| `--project <.taktproj>` | Opens the project right after the start. A folder can be given only when it contains a single project. |
| `--shared-library <folder>` | Folder of the shared widget library. The default is `Documents\Takt\Widget library` or `Knihovna widgetů` by the language of the server; an existing folder has priority. |
| `--takt <path of takt.exe>` | The compiler for the command **Build project**. Otherwise `TaktCompiler/src/Takt.Cli/bin/{Debug,Release}/net10.0/takt.exe` is used. |
| `--port <n>` | Another port. |
| `--no-window` | Do not open a window, only the server (for a browser or tests). |

The settings (recent projects, shared library, path of the compiler) are saved to `%LOCALAPPDATA%\Takt\WebDesigner\settings.json`, not to the project.

The sample project is in `fixtures/DumDesigner`. Work on a copy so that the sample does not change:

```powershell
Copy-Item -Recurse TaktWeb/designer/fixtures/DumDesigner $env:TEMP/DumDesigner
```

```powershell
Copy-Item -Recurse TaktWeb/designer/fixtures/shared-widgets $env:TEMP/WidgetLibrary
```

```powershell
node TaktWeb/designer/server.mjs --project $env:TEMP/DumDesigner --shared-library $env:TEMP/WidgetLibrary
```

A separate Runtime with the edited web of the open project is at `http://127.0.0.1:8766/runtime/?project=edited`.

Tests of the core (document operations, catalog, bindings, synchronization with files):

```powershell
node TaktWeb/designer/test-core.mjs
```

Completeness of the translation and behaviour in a browser (Edge or Chrome, a built `takt`):

```powershell
node TaktWeb/designer/test-i18n.mjs
```

```powershell
node TaktWeb/designer/test-browser.mjs
```

## Languages

The texts in the code and in `schema.json` are in English and the English sentence is also the key of the translation ([D-115](../../TaktCompiler/docs/design-decisions.md#d-115-the-language-of-the-web-and-of-the-web-designer)). The Czech wording is in `src/texts-cs.js`, the texts of the runtime in `../runtime/texts-cs.js`.

- **`tr("Saved {0}", name)`** returns the text in the language of the window. Do not build a sentence from pieces; values belong in `{0}`. A vertical bar separates forms by count and the first value selects them: two in English (`"{0} file|{0} files"`), three in Czech (`"{0} soubor|{0} soubory|{0} souborů"`). `"Group##verb"` distinguishes equal English texts with different translations.
- **`webText(site, "Yes")`** and `webContent` are for texts and beginnings of IDs that the Designer puts into the web. They follow the language of the web, not of the window.
- **The language of the window** is set by `src/language.js` before the other modules load, because some constants are created at once. The order: `?lang=` in the address, the saved choice, the language of the browser. Switching therefore reloads the page.
- **The canvas and the preview** have their own instance of the runtime in an `iframe`, and so the language of the web.
- **The server** answers by the header `X-Takt-Language`. The console uses `TAKT_DESIGNER_LANGUAGE`, which the batch files set to `en` when it is missing, otherwise the language of the system.
- **Names of elements** are translated from `schema.json`. Descriptions (`description`) only help with editing by hand and are in English only. Sample data are in Czech.

`test-i18n.mjs` stops on a Czech text in the code or a new text without a Czech version. Exceptions, for example names of days, are listed in it.

## Relation to a Takt project

- A project is opened by choosing a `.taktproj` file (JSON with comments); one folder can have several projects. The web is in the folder `web/` next to the Takt sources: `site.json`, `pages/*.json`, `assets/` and project libraries.
- The optional key `"web"` in `.taktproj` sets another web folder. `takt mosaic-verify` uses the same key for packing. When the folder has several projects and the key is missing, the Designer does not open an existing `web/`, because it can belong to another project: it offers **It belongs to this project** (writes `"web": "web"`) or **Create a separate web** (`web-<name>`). The key is added after the opening `{` and the comments in the file stay.
- The catalog of components is the file `<output>/<name>.export.json` created by the Takt compiler. The Designer only reads it. When it is missing or invalid, the Designer says so and offers **Build project**; it does not substitute any sample devices.
- **Pack for the PLC** (Home → Project) saves the web and writes its files (`TKLIVE.*`, `TKSTYLE.CSS`, images, `INDEX.HTM`) to the folder `export.webDirectory` from `.taktproj`, for example `SendRoot/WWW`. Mosaic sends them to the PLC when the project is uploaded. An `INDEX.HTM` of another web (WebMaker) stays unchanged. It is not needed before an upload from Mosaic, every build packs the web. Packing uses `esbuild` from `node_modules` in the root of the repository.
- **Upload the web to the PLC** packs the web, compares it with the PLC and after a confirmation writes only the changed files and reads each of them back. The program does not change and keeps running. The first time the address is taken from the `.PLC` file of the project (not the simulator) and remembered. The Designer refuses a PLC that does not run the same build of the same project (the revision in `TKREV.JS`); then upload the program from Mosaic. The transfer uses the EPSNET file service over UDP (`host/plc-files.mjs`), because `plc.exe upload-file` does not transfer larger files to a Foxtrot 1. Reload open pages after the upload.
- After a build or a change of the catalog file on the disk the catalog is refreshed by itself and the bindings are checked again.
- A widget library is a folder, its name is the namespace and each widget is a file `<name>.json`. The widget `dum.lightRow` is in the file `dum/lightRow.json`. The optional `library.json` carries the name and description of the library. A project library is a folder of the web (`"libraries": ["widgets/dum"]`). Only the file of the changed widget is saved. A widget that another editor adds to the folder appears by itself.
- The shared widget library is a folder outside projects, with a subfolder for each library. A web refers to it as `"libraries": ["shared:dum"]`. The reference is added to `site.json` when a widget from the library is used for the first time. The folder can be changed in the application (File → Information → Change…, or on the Widgets tab); the choice is saved to the settings. When a library that the web uses is missing in the folder, the Designer reports it with one clear error and offers **Choose the library folder…** or **Copy the sample “dum”** (the folder `fixtures/shared-widgets/dum`). It loads a library that appears in the folder by itself.

## Functions

| Area | What works |
|---|---|
| Application | Ribbon (File, Home, Insert, Arrange, View, Simulation), quick access bar, document tabs, status bar, light and dark theme, Czech and English, appearance of the page on the canvas (Light, Dark, System; the View tab), layout of panels saved outside the project. |
| Files | Open a project (Windows dialog for `*.taktproj`), recent projects, Ctrl+S saves all changed files, ● in the title and tabs, a question when closing with unsaved changes, Reload from disk, Close project, Create a web in a project without one. |
| Undo and redo | Ctrl+Z, Ctrl+Y, Ctrl+Shift+Z; description of the step in the button; a drag is one step; the selection is restored. In a text field Ctrl+Z belongs to the field, in a list or check box to the document. |
| Web project | Pages, hierarchy, order, home page, navigation, change of a page ID with correction of links, copy of a page, image import. |
| Canvas | The page is rendered by the real Runtime. Selection, Ctrl/Shift selection, selection by dragging, Esc, Alt+↑ to the parent element, Ctrl+A, Delete, Ctrl+C/X/V, Ctrl+D, Ctrl+G, arrow keys, context menu. |
| Responsive layout | Insertion from the ribbon, the catalog and the widget library with a marker of the target position, moving inside a container and between containers, change of the layout of a container, preview on the displays of the web. |
| Displays | The list of displays with a name, kind and size (computer, tablets, phone, any number) is edited with **View → Edit displays** and saved to `site.json` → `displays`; without it the four default ones apply. The size is the visible area of the page in CSS pixels. The ribbon also offers a custom width and height and **Rotate**. The design shows the page with the navigation and the end of the display as a dashed line; a label above the canvas says whether the page fits or by how much it overflows. Conditionally hidden elements stay visible in the design and do not count in the overflow. The preview has exactly the size of the display and scrolls like the real page. |
| Free canvas | Dragging components from the catalog to a floor plan (the mark is chosen by the target), moving with snapping to edges and centers, guides, Shift limits the axis, Alt turns snapping off, resizing placed elements with handles or Ctrl+arrow keys (with Shift by 10; the top left corner stays), alignment, distribution, layers. A placed element (`place`) and its contents are one element in the tree, the selection and the inspector; the section **Position on the canvas** edits the position. Two nodes remain in the JSON. |
| Catalog | A view by rooms and by paths, a filter of the profile, search (Ctrl+E), multiple selection, number of usages, Find usages, insertion as a chosen representation, Create a collection from an array declaration, renaming and room. |
| Collections | A collection from the catalog in one step, selecting the template highlights all N items, a change of the template shows in all of them. |
| Bindings | An editor by the kind of source (constant, property of a component, input, item of a collection, state, event, count, entity of the same device, conversion of a value by a table, all conditions); it offers only available sources, incompatible properties are disabled with a reason; short notation, rejection of an incompatible binding with an explanation, the value from the simulation. |
| Actions | Selecting a component, going to a page, writing a property, a command, a widget event, a confirmation text. |
| Widgets | Widget Designer (double click on an instance or a library), inputs and sample data, a change shows in all instances, saving to a shared library outside the project (only the file of the changed widget is written), a new widget as a new file, a widget added to the folder outside the Designer, use of the same library in another project. Renaming a widget (a menu in the list of widgets or Rename… in the inspector) renames the file and corrects references in pages and other widgets in one history step. Removal deletes the file and is refused while the widget is used. Create a widget from the selection, also from a mark on a floor plan: the instance is wrapped in a placed element at the original position and selection works through a widget event. |
| Synchronization | The Source JSON panel with the selected node highlighted, Apply (Ctrl+Enter), merging of an unrelated external change, a conflict dialog, invalid JSON on the disk, a save refuses a newer file. |
| Diagnostics | Errors with the path of the file and a JSON Pointer, a click goes to the page and selects the node, an incorrect node is rendered as an error box in its place, an unknown component is reported as missing in the catalog. |
| Floor plans | The drawings `symbol`, the blind `blindPlan`, the label `badge`, visibility `visible`, the margin of the canvas (`originX`, `originY`) with a warning for an element outside the canvas, variants of the detail by profile, class (`profile#class`) and path (`@path`). Everything is set in the inspector. |
| Overview pages | The format of `text` (date, date and time, time, duration), a `field` with a scale and unit, the layout `cards`, new icons. Inserting a property with a duration creates a field in minutes; read-only values (date, time, duration) are inserted as formatted text. |
| Preview | F5 switches Design and Preview without changing the model. Simulation: normal operation, slow response, stale data, outage, rejection of a command. |

## Limits

- Saving rewrites the whole changed file canonically (`JSON.stringify(…, null, 2)`). The order of keys and unrelated nodes stay, but manual formatting and comments would be lost.
- When a file changed by another editor is loaded, its undo history is dropped.
- Containers have only named layout variants. Gaps, column spans and minimum widths are not in the schema, so the Designer cannot offer them.
- Themes: an editor of colors and density for the whole web, without a local override in a container.
- Rotation, anchors and importing an SVG with bindings to its elements are not implemented.
- An online mode with the PLC is not implemented.
- Integration into VS Code is not implemented, only designed.
- `test-browser.mjs` goes only through the main procedure; go through other changes of the interface by hand in a browser on a copy of the sample project.

## Structure

| Path | Contents |
|---|---|
| `src/core/` | The core without DOM: JSON Pointer, transactional history, merging of changes, element contracts from the schema, catalog, project index, binding types, validation, commands. |
| `src/ui/` | The application: ribbon, canvas, explorer, inspector, bottom panel. |
| `surface.html`, `surface.js` | The canvas in an `iframe` that runs the Runtime from `../runtime` and reports the rendered nodes. |
| `host/project-host.mjs` | The file side: Takt project, catalog, web, shared library, watching for changes. |
| `server.mjs` | Local server, API, Windows dialog, Edge window. |
| `fixtures/` | The sample project with a catalog from `takt build` and the shared library `shared-widgets/dum/` (a file per widget). |
