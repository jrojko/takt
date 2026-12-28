# Takt Workbench: the VS Code extension

How the extension in [`TaktWorkbench`](../../TaktWorkbench/README.md) is built and why. The [handbook](../../docs-web/src/content/docs/nastroje/vscode.md) describes the use, [D-122](../../TaktCompiler/docs/design-decisions.md#d-122-one-extension-for-vs-code) the decision about one extension.

## Build, tests and debugging

You need Node.js 22 or newer, npm 10 or newer and desktop VS Code 1.100 or newer. Run from the root of the repository:

| Command | What it does |
| --- | --- |
| `npm ci` | installs the locked development dependencies |
| `npm test` | type check, build, unit tests in Node |
| `npm run test:host` | tests in the installed VS Code, each case in a new profile; needs `dotnet build TaktCompiler/Takt.slnx` |
| `npm run package` | makes `TaktWorkbench/takt-workbench-<version>.vsix` |
| `npm run test:host -- --install` | the same host tests with the package installed |
| `TaktWorkbench\install-vsix.bat` | installs the package into your VS Code; `--dry-run` only shows what it would install |

The host tests are in [vscode-smoke.cjs](../../testing/vscode/vscode-smoke.cjs); names of cases as parameters run only those, `VSCODE_EXECUTABLE` chooses another VS Code. They set the paths of Mosaic to a missing folder, so they never touch Mosaic of the computer. The cases that need Mosaic run only when they are named, see [testing](../../testing/README.md#vs-code-with-mosaic).

**F5** opens a development window with [Takt.code-workspace](../../Takt.code-workspace). It uses the local Debug build of the compiler when no other is found.

## Modules

```text
extension.ts ─ workbench.ts            commands, status bar, views, contexts
                 │
   ┌─────────────┼───────────────┬──────────────┐
 core/         mosaic/          takt/           st/          webview/
 projects      session          compiler        symbols      drawing of the graph,
 problems      build            analysis        index        runs in the page
 tasks         simulator, plc   graphs
 tools         sourceFormat     language features
```

| Module | Owns | Must not |
| --- | --- | --- |
| `core` | the names (`ids.ts`), projects and the active project, the only diagnostic collection, tasks, looking up tools, running processes | know TaktAutomation or the commands of `takt` |
| `mosaic` | the connection to Mosaic, build, simulator, upload to a PLC, encoding and line endings of sources | talk to a PLC or Mosaic other than through TaktAutomation |
| `takt` | everything that asks `takt.exe`, the dependency graph | need Mosaic |
| `st` | an index of ST sources for navigation; it is not a compiler and reports no errors | |
| `webview` | layout and drawing of the graph; pure functions with tests in Node | read files |

- **Names.** The displayed name, the prefix of commands and settings, languages and the task type are in `src/core/ids.ts` and `package.json`; a test compares them. A change of the name touches only these two files, the texts and the documentation.
- **A project** is recognized by its files. A `.mpr` group, the `.PLC` and the `.mak` give the central unit, the sources, the target (simulator, fixed IP address, other) and through `takt.automation.json` the linked `.taktproj`. No setting says “this is a Takt project”.
- **Tools** are looked up in the order setting, installation or project, `PATH`. A setting that points nowhere is reported and not replaced by another version.
- **A missing tool** is a row in the **Tools** view or a mark beside the language, never a message that opens by itself.
- **Texts** are English in the code and Czech in `package.nls.cs.json` and `l10n/bundle.l10n.cs.json`; a test finds missing, extra and dynamically composed ones.

## One error, one message

`core/problems.ts` holds all messages, VS Code gets only the result. There are three sources:

| Source | Lives until |
| --- | --- |
| live analysis of an open `.takt` | the file is closed; then the messages of the last run apply again |
| the last build or check | the next run of the same project; an edit moves the message with the text, an edit of its line removes it |
| the dependency graph | the graph is stale |

The same file, start, code and text is one message. While a file is analyzed live, the messages of the last run that the live analysis would give too are not shown, so a fixed error disappears without a new build. Every line of the build still goes to the terminal of the task and to the output.

## Work with Mosaic

`MosaicSession` is the only owner of the connection. One operation runs at a time. It opens the project, verifies before every change that nobody has switched it in Mosaic, and returns the focus to the editor. A cancellation or a time limit ends only the waiting, and nothing is started twice. The K simulator serves one Mosaic at a time, so with another Mosaic connected to it the extension names the project that is in the way. For each project it remembers the `buildId` of the last build and of the uploaded program.

The upload to a real PLC adds only the choice and the confirmation to `plc deploy`: `plc status` first refuses an address that is not allowed or a PLC of another type, then comes the build, the choice of the restart and a modal window with the address, IDENT, mode, program, `buildId` and restart. TaktAutomation repeats all checks right before the upload. The user turns the communication with the PLC on in Mosaic. Verified on 27 December 2026 on a CP-1001 with online changes off: a refused confirmation, a program with another name, a cold restart, RUN. The extension has no command that changes `plc.allowedTargets`.

HALT and RUN of a real PLC use `plc halt` and `plc run` of TaktAutomation. They have commands of their own, separate from the simulator, and a modal window with the address, IDENT, mode and effect. The PLC has one programming connection, so the communication of Mosaic must be off. Verified on 27 December 2026 on a CP-1001: a refused confirmation, a refusal while Mosaic communicates, HALT, RUN without a restart, a warm and a cold restart, the last also of a running program. The restarts were confirmed by a counter in the program.

A restart sent in RUN reports success and restarts nothing, on the CP-1001 as well as in the K simulator. `plc run` therefore stops the program first; for the simulator the extension does it.

When TaktAutomation is not available, a Foxtrot 2 project without Takt and hooks is built by `MosaicL.exe`. MosaicL does not compile the K and L series.

## Online values and debugging

They are not implemented and nothing is prepared for them in the code. Experiments of 27 December 2026 on the K, L and F2 simulators and a CP-1001 showed that values can be read without Mosaic and without stopping the PLC, while stopping at a line works only in the simulators. The boundaries that follow:

- **Communication.** Reading belongs to a new command of `takt` that the extension starts as a long-running process, not to TaktAutomation: reading must not need a running Mosaic. In the extension it will be a module of its own beside `mosaic` and `takt`. It does not go through `MosaicSession` and does not wait for its operation; it only needs from it the selected project with the target address and the path of the debug data, and to be told when a build or an upload starts and ends, so that values disappear in time.
- **Addresses.** The compiler and the gate `takt mosaic-verify` know them. The extension only shows what it is given and computes no address. The result of a build can then also carry the paths of its files (`.map`, `.prg`, debug data).
- **Identity.** Values may be shown only when the program in the PLC is the one the debug data describe, and beside a line only when the source has not changed since that build. `ProjectRecord` holds the `buildId` and the target of the program uploaded from this window; it does not replace the check in the PLC. The proposed check compares `%S70..73` in the PLC with the debug data; that `%S70..71` is the checksum of the program in the `.prg` was found by experiment and is not documented by Teco.
- **Values in the editor** are decorations and hovers of that module. They do not go through `core/problems.ts` and do not need the debugger of VS Code, which shows values only in a stopped program. Values beside a line of a type also need a chosen instance, so the module will keep it for each type.
- **Writing** a value is a change of a real device and needs the same allowed address and confirmation as the upload.

## Comparison with the support from Teco

Teco publishes no extension of its own. The [history of Mosaic](https://www.tecomat.cz/en/sw-nastroje/mosaic-programovani-plc/mosaic-ke-stazeni-aktualni-verze/kompletni-historie-verzi-mosaic) mentions only compilation with VS Code in 2025.1 and improvements of the upload and RUN in 2026.1 Fix1, and the Marketplace has no result for *tecomat* and none from Teco for *teco* (27 December 2026). What Mosaic 2026.1 gives is the page **VS Code configuration**, which writes a `tasks.json` with nine tasks into the project, and the tools `VSC2M.exe` and `MosaicL.exe`. For the language it requires the extension *Structured text language support* (`Serhioromano.vscode-st`, MIT) by another author. No code, grammar, snippet or file was taken over.

The nine tasks, tried on 27 December 2026 with Mosaic 2026.1(3) on the K simulator:

| Task of Teco | What was found | Takt Workbench |
| --- | --- | --- |
| Compile Mosaic project (`MosaicL`) | Foxtrot 2 only. In the trial its `problemMatcher` matched no error that MosaicL printed, so **Problems** would stay empty. | **Build**: F2, K and L in Mosaic, F2 also by MosaicL; errors are in **Problems** |
| Upload TecoTar (`VSC2M upload-ttr`) | A `.ttr` exists only for Foxtrot 2. Not tried, there is no Foxtrot 2 for tests. | **Run in Simulator** (K), **Upload to PLC…** (CP-1001). An upload to Foxtrot 2 is not covered. |
| Disconnect Mosaic, Connect Mosaic | They work only when the project had its `.vscode/tasks.json` before Mosaic opened it. They report success without saying what Mosaic connected to. | **Run in Simulator** connects the simulator by itself after a check of the target. For a real PLC left out, see below. |
| Set PLC HALT | works, without a question | **Stop Simulator (HALT)**, **Stop PLC (HALT)…** |
| Set PLC RUN (hot restart), (cold restart) | They work after HALT. Sent in RUN to a CP-1001, the same command ends with success, but the program is not restarted. | **Start Simulator Program (RUN)…**, **Start PLC Program (RUN)…**; a running program is stopped first |
| Get current PLC mode | works | **Show Simulator or PLC State** |
| DEBUG Mosaic | ended with success while the program ran on; Mosaic was in the debugging mode already, so what the task changes is not known | left to the [design of debugging](#online-values-and-debugging) |

The tasks HALT, RUN and Upload go to the address written in `tasks.json` with no confirmation, no list of allowed addresses and no check that the PLC is the one of the project.

Other functions; the column about Teco and `vscode-st` comes from their documentation and manifests and was not tried in operation:

| Function | Teco + `vscode-st` (declared) | Takt Workbench |
| --- | --- | --- |
| Project tree, central unit, sources, libraries | no, only files | yes |
| Several projects at once | a configuration for each | yes, by the active file |
| ST: highlighting, snippets, outline | yes | yes |
| ST: formatting | yes, beta | keywords, indentation is left as it is |
| ST: definition, completion, hover | no | yes, from the sources of the project |
| xPRO: highlighting | no | yes |
| Takt | no | yes |
| Encoding | conversion ANSI ↔ UTF-8 from Mosaic | opens Windows-1250 correctly, warns about LF and a missing BOM |

Left out on purpose:

- **Turning the communication of Mosaic with a real PLC on and off.** Bridge deliberately leaves it to the user, because Mosaic connects by the settings in its memory, which can differ from the file. `VSC2M CONNECT` reports neither the target nor the result.
- **Upload of other central units.** `plc deploy` is verified only on the CP-1001.
- **Conversion of whole projects between encodings.** Mosaic has it on its own page; the extension fixes only a file that Mosaic would read wrong.
- **Rename and references in ST.** Without the libraries and the scopes of the ST compiler they would be guesses that change the source.

## Takt in the editor

The compiler answers all questions about the meaning of Takt; the extension only highlights by itself. `takt editor-members` gets the text being edited, the unsaved buffers of the same project and the saved `.taktproj`, and returns diagnostics, completion, hover, signatures, semantic tokens and definitions. `takt editor-projects` finds the owners of a source, `takt editor-inactive` the inactive branches; a source with several owners is not dimmed. Queries wait 350 ms after typing and four of them run at once at most. When another source of the project changes meanwhile, the query is repeated.

Completion of export attributes (`[Device("…")]`, `[Status("…")]`, `Segment = "…"` and others) and of contracts comes from the `export` catalog of the compiler. TK5018–TK5020 appear only after a build and TK5021 after `takt mosaic-verify`.

## Dependency graph

**PLC: Show Dependency Graph** opens the graph and analyzes the project when the graph is missing or stale. A check and a build refresh it. **Analyze** checks the project shown in the graph.

- **Instances** starts at the program hierarchy. Select an instance and use **Expand group** to inspect its members and hidden links.
- **Calls**, **Events** and **Cycles** show execution dependencies. Use **Scope**, **Direction**, **Levels**, search and kind filters to narrow the view. **Highlight** selects a diagnostic cycle or a longest known path.
- Double-click a node to open its source. The details panel links to individual calls, emissions and handlers. Pan by dragging, zoom with the mouse wheel or the buttons, and use **Fit** to show the current view.
- **Export JSON** saves the displayed selection with its original compiler edges. The status bar shows whether analysis is complete and marks the retained graph as stale after source changes or a failed analysis.

CodeLens shows callers, emitters, subscribers and known depth above analyzed declarations. Use **Show graph** for declaration context or **Show Call Hierarchy** from the editor to follow calls and event propagation. Hover shows the known targets of a call or emission. **Go to Definition** opens their Takt declarations. Turn CodeLens off with `taktWorkbench.takt.codeLens`. A cycle in **Problems** links to its source steps and offers **Show synchronous cycle** through Quick Fix.

To export the full graph from the command line, run `takt check project.taktproj --dependency-graph dependencies.json`. The export uses schema version 1 and includes source locations, cycles and call depth results.

Keywords and Takt identifiers are case-sensitive. Reserved `do` is highlighted even before the loop body or trailing `while` is typed. IEC symbols referenced by Takt are resolved case-insensitively by the compiler; TextMate highlighting does not attempt to infer that semantic distinction.

### Dependency graph visualization

The Instances view defaults to **Structure only**: containment becomes nested
containers, and reference bindings become named ports (including array indexes).
Disable Structure only to include aggregated synchronous execution edges, or
switch to Calls / Events / Cycles. Expand a component to show its members;
Inspector toggles the details pane. At low zoom, secondary labels are hidden.
Select a node to emphasize adjacent links; double-click to navigate (fresh graph
only). References denote bindings, not inferred data-flow direction.

The Webview uses an SVG renderer. Its built-in layered layout uses orthogonal routing and handles containment and cycles. Complex graphs can still have crossing or overlapping edges.

### ELK layout engine

The **Layout** selector offers **ELK Layered** and **Built-in** for graph views. ELK is the default. If ELK fails, the footer reports the reason and the graph uses Built-in. Instance graphs use a horizontal layout. The other graph views use a vertical layout. **Sequence** has a fixed time axis and keeps your layout choice for other views.

The build copies the unchanged `elk.bundled.js` and its licence from `node_modules` to `dist`; it is a separate file, because it is under EPL-2.0. The page loads it from the package, no network is used.

### E09.7 – Types, Execution, Impact

- **Types** shows compiler-declared types, including unused declarations, and explicit interface implementations. The inspector lists original members and source locations. Counts exclude template instances. **Scope** selects the type of the chosen instance.
- **Execution** traverses synchronous edges from the selected exported entry point (or all entries), outgoing only. The inspector reports bounded reachability, opaque targets, analysis status and compiler depth results. Select a depth highlight to show its path; increase Levels to see more. Results are potential reachability, not execution order.
- **Impact** selects an original symbol with Focus or the inspector's Show impact action. Incoming and outgoing traversals are independent (Both is their union), not an undirected neighborhood. Structural bindings are excluded. Results are not data-flow or change-impact guarantees.
- **Levels** measures traversal depth in graph edges. Search and kind filters can hide intermediate nodes. The inspector reports both the number reached and the number displayed. Export retains original semantic nodes and edges.

### Sequence

Choose **Sequence** in **View**, then select an entry point or event in **Start**. **Show sequence** in the inspector opens the sequence for a selected callable or event. **Levels** controls nested call expansion. Double-click a message to go to its source. **Export JSON** includes the compiler's structured sequence for the displayed selection.

The diagram shows a potential synchronous path from compiler control flow. Branches and indirect targets are marked as alternatives, loops show their structure, and handlers after a consumable event may be skipped. Opaque ST bodies, recursion and the display limit stop expansion.

Condition and call labels show the original source expressions, including call arguments and `foreach` headers. Consecutive `else if` clauses share one frame. Use **Hide empty branches** to keep branches that contain interactions or control transfers. A square on a participant's lifeline marks an explicit `return`. Click **+** or **−** beside a call to expand or collapse its body independently of **Levels**. Click an indirect call's target count to see the possible receiver instances.

#### Sequence presentation

Sequence diagrams use compact variable-height rows, participant type captions, schematic activation bars, and labelled control-flow frames. Empty branches are hidden by default (toggle **Hide empty branches** to inspect them). Dispatch summaries list possible recipients, with individual expansion or **Expand visible targets** / **Collapse all targets** in the inspector. **Reset call expansion** restores the Levels-based expansion. Activation lengths represent diagram structure, never PLC timing. Unresolved interactions are shown explicitly rather than silently omitted.
