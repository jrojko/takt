# Architecture

Takt compiles `.takt` sources to xPRO assembler and helper files in Structured Text. Machine code is always created from them by Mosaic. Takt therefore has no assembler, linker or firmware of its own, and it talks to the PLC directly only through EPSNET and the web server, which the PLC already has.

## From the source to a running program

```text
 .takt + .taktproj          .mlb libraries, .st sources, IOConfigurator
        │                                   │
        └──────────────► takt ◄─────────────┘
                          │
        .mos, .st, layout.json, export.json
                          │
             Mosaic / MosaicL (assembler, linker)
                          │
              program + .map with addresses
                          │
             takt mosaic-verify ── mismatch ──► build fails, nothing is issued
                          │
        ┌─────────────────┼──────────────────┐
     program        TK*.XML, TKBIND.*   ENTITIES.JSN
        └─────────────────┼──────────────────┘
                         PLC
                ┌─────────┴─────────┐
         web server (HTTP)     EPSNET (UDP)
                │                   │
            TaktWeb          TaktHA
```

1. **Compilation.** `takt build` (from Mosaic `takt mosaic-frontend`) loads the project, the ST interfaces and the I/O and generates xPRO. It also computes the expected memory layout and a description of the published values.
2. **Build.** Mosaic assigns the addresses. Takt does not know them in advance, so the generated code uses symbols and the gate reads the addresses only from the map.
3. **Gate.** `takt mosaic-verify` compares the layout with the map. Only when they match does it fill in the addresses and issue the files for the web and Home Assistant. A program that did not pass the gate must not be uploaded: constant offsets could write to foreign memory ([D-075](../../TaktCompiler/docs/design-decisions.md#d-075-memory-layout-the-gate-after-a-mosaic-build-and-constant-offsets), [D-092](../../TaktCompiler/docs/design-decisions.md#d-092-the-catalog-and-the-gate-after-a-mosaic-build)).
4. **Operation.** Both the web and Home Assistant read values by segments. Before a write they verify the program revision and, for a direct write, also the identity of the upload ([D-094](../../TaktCompiler/docs/design-decisions.md#d-094-rules-for-export-clients), [D-105](../../TaktCompiler/docs/design-decisions.md#d-105-values-from-home-assistant-in-one-write)).

## Components

| Component | Responsible for | Depends on |
| --- | --- | --- |
| [TaktCompiler](../../TaktCompiler/README.md) | the language, compilation, the gate, packing the web; libraries and the program `takt` | .NET 10, Java for ANTLR during the build |
| [TaktBridge](takt-bridge.md) | a plugin inside Mosaic: the gate before a build, passing xPRO, the simulator, upload | Mosaic 2026.1, 32-bit COM |
| [TaktAutomation](takt-automation.md) | CLI and MCP server, running hooks, evaluation of a build, installation of the plugin | TaktBridge through a named pipe |
| [TaktWorkbench](vscode.md) | the VS Code extension: Mosaic projects, ST and xPRO, the editor of `.takt`, build, simulator, upload | each part only what it uses: TaktAutomation, or the program `takt` |
| [TaktWeb](../../TaktWeb/docs/README.md) | the page designer and the runtime in a browser | the catalog from the compiler |
| [TaktHA](home-assistant.md) | the integration `takt` for Home Assistant | the catalog from the compiler, EPSNET |
| [TaktFuzz](../../TaktFuzz/README.md) | random programs and an independent model of the language for tests | the program `takt`, the F2 simulator |
| [docs-web](../../docs-web/README.md) | the handbook; it takes diagnostics, the grammar and examples from the sources | the sources of the compiler |

## Interfaces that must stay in step

| Interface | Description | Who uses it |
| --- | --- | --- |
| `.taktproj` | [D-015](../../TaktCompiler/docs/design-decisions.md#d-015-project-format), the model [TaktProject.cs](../../TaktCompiler/src/Takt.Compiler/Project/TaktProject.cs) | compiler, editor, web designer |
| `<name>.export.json`, `TK*` files, `entities.json` | [Export catalog](../../TaktCompiler/docs/export-catalog.md) | TaktWeb, TaktHA |
| command protocol and direct writes | [Command protocol 2](../../TaktCompiler/docs/export-catalog.md#command-protocol-2) | the generated program, TaktWeb, TaktHA |
| `takt.automation.json` and the hook protocol | [TaktAutomation](takt-automation.md) | TaktAutomation, `takt mosaic-frontend` |
| JSON-RPC over a pipe | [TaktBridge](takt-bridge.md) | TaktAutomation |

To change any of them means to change all sides in one commit and to raise the version of the format if an old client would misread the new data. An example: an older integration rejects the Home Assistant catalog version 3 with an explanation.

## Inside the compiler

```text
text → Takt.Syntax → AST → Takt.Compiler → bound tree → IR → Takt.Backend.XPro → .mos, .st
                               ▲
                      Takt.Interop.Mosaic (.mlb, ST, I/O, map)            Takt.Cli joins the phases
```

| Project | Contents | Boundary |
| --- | --- | --- |
| `Takt.Syntax` | grammar, AST, preprocessor, syntax diagnostics | ANTLR types do not get out |
| `Takt.Compiler` | symbols, types, semantics, call graph, IR, exports | does not know xPRO or Mosaic files |
| `Takt.Backend.XPro` | IR to xPRO, layout, optimization of the output | the input is only IR |
| `Takt.Interop.Mosaic` | reading `.mlb`, ST, I/O, `.PLC` and the map; the gate, packing the web | writes to a Mosaic project only when explicitly asked |
| `Takt.Cli` | commands and writing files | no language logic |

Principles the rest stands on:

- **An incorrect program does not compile.** A syntax error stops semantics, a semantic error stops generation. A mistake of the user is a diagnostic, an exception is a bug of the compiler.
- **TK9001 rather than uncertain code.** The backend rejects what it cannot do safely.
- **Semantics decides the meaning.** The bound tree carries types, conversions and resolved symbols. Later phases look nothing up by name.
- **The output is deterministic.** The same input gives the same bytes on every computer. The program revision and the reference outputs depend on it.
- **xPRO conventions are measured.** A new instruction or layout needs a pattern from the ST compiler or an experiment on a target.

The handbook chapter [Compiler architecture](../../docs-web/src/content/docs/implementace/architektura-prekladace.md) has details for a first orientation in the code, the [xPRO description](../../TaktCompiler/docs/xpro-backend-plan.md) the conventions of the output.

## Decisions of the tools around Mosaic

| Decision | Reason |
| --- | --- |
| Bridge only collects facts; `BuildClassifier` in .NET judges the success of a build. | CLI, MCP and hooks then give the same result. |
| COM is called only from the main thread of Mosaic and the program is ended with `WM_CLOSE`. | Otherwise the plugin would be removed in the middle of its own call. |
| A client-side timeout does not cancel the operation, and no change is repeated by itself. | A second upload could stop a program that is already running. |
| Bridge answers only known dialogs in the expected order. It leaves an unknown one to a person. | Mosaic changes the texts and the order of dialogs by the state of the project. |
| Only the CLI can upload to a real PLC, not MCP. The address must be in `plc.allowedTargets`; the default list is empty and only the user changes it. | An upload stops the control of a real installation. |
| The target is verified in `.PLC`, in the memory of Mosaic and by asking the PLC for its type, the last time right before each confirmation. | Mosaic communicates by the settings in memory, which can differ from the file. |
| `plc deploy` requires online changes to be off. | With an identical program Mosaic otherwise offers an online change instead of a restart. |
| Hooks run only from `hooks.allowedRoots`. | The configuration of a project can start any program ([D-093](../../TaktCompiler/docs/design-decisions.md#d-093-allowed-folders-instead-of-approving-the-hook-configuration)). |
| In the VS Code extension the Takt part does not need Mosaic and the Mosaic part does not need Takt ([D-122](../../TaktCompiler/docs/design-decisions.md#d-122-one-extension-for-vs-code)). | Both the language and ordinary Mosaic projects can be used alone. |
