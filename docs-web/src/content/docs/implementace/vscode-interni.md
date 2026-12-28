---
title: How the VS Code extension uses the compiler
slug: implementace-vscode
description: The data interface of the editor and a static dependency graph independent of the run of a PLC.
sidebar: { order: 68 }
related: [architektura-prekladace, vazba-a-typova-kontrola, integrace-mosaicu, implementace-procesu]
sources: [TaktCompiler/docs/language-constructs/E09-vscode-dependency-graph.md, TaktCompiler/src/Takt.Cli/EditorMembers.cs, TaktCompiler/src/Takt.Cli/DependencyExport.cs, TaktCompiler/src/Takt.Compiler/Builtins/BuiltinMembers.cs, TaktCompiler/src/Takt.Compiler/Analysis/DependencyBuilder.cs, TaktCompiler/src/Takt.Compiler/Analysis/DependencySequence.cs, TaktCompiler/tests/Takt.Tests/Cli/EditorMembersTests.cs, docs/developers/vscode.md, TaktWorkbench/src/takt/graphData.ts, TaktWorkbench/src/takt/graphPanel.ts]
---

The static graph can be obtained even without the editor and without a connected PLC:

```sh
takt check MyProject.taktproj --dependency-graph dependencies.json
```

The extension translates the data of the compiler into navigation and visualization, not the Takt source into a competing symbol model of its own. The graph can also be generated with the option `--dependency-graph` of `takt build`.

## Two kinds of editor data

**A dynamic query about the source.** Token highlighting has its own TextMate grammar, but the editor can obtain semantic members, types and conditionally inactive ranges from the compiler. The commands `editor-projects`, `editor-members` and `editor-inactive` read a JSON request from the standard input. A query can carry unsaved text; the result refers to the project found and its settings. The separate `builtin-members` exports the catalog that the binder also uses. In an ambiguous context, the editor is not to choose another project arbitrarily and show its preprocessor conditions.

**A graph for a particular analysis.** The CLI writes a versioned JSON atomically. Known recursion or exceeding a limit does not rule out saving the graph if it was built. If the analysis does not get far enough, it gives the reason for the unavailability. The extension can invalidate the result after a change of some input; as long as the content of the open source does not match, it is not to use old positions.

## Contract of the graph (schema 1)

| Field | What its use requires |
| --- | --- |
| `schemaVersion`, `projectId`, `revision` | Check the version of the schema. The ID identifies the project, the revision is a hash of the content of the analysis; it is not the `TaktRevision` running in the PLC. |
| `files`, `projectFiles`, `configurationFiles` | Process the source and project inputs. The text hashes serve to compare sources, not as an identifier of a binary build. |
| `nodes`, `edges` | Distinguish a declaration and its individual instances. An edge has its kind, its source, a flag of synchrony and, for alternatives, possibly a common identifier of the place. |
| `entryPoints`, `cycles`, `depthResults`, `diagnostics` | Interpret the depth found in relation to the particular entry point and target; do not turn unknown parts into a zero depth. |
| `sequenceBodies` | An optional ordered representation of a body for the static sequence view. A condition is a label, not a value recorded at run time. |

The source ranges in the export use a zero-based line and a column in UTF-16, with an exclusive end. The CLI diagnostics in the format `file(line,column)`, on the other hand, are intended for people and use positions from one.

### When the result is not complete

An indirect call can refer to several possible instances. The body of an external IEC call can be opaque. The graph can then still contain useful known relations or a cycle, but it does not prove the complete absence of synchronous recursion in the unknown part. `Tasks.Work.Enable()` creates an asynchronous relation to the task; it is not an edge for computing the depth of a synchronous call.

The sequence view shows the structure of conditions, loops, arguments and events. It says nothing about the number of passes through a loop or about the branch chosen in a certain PLC cycle. Drawing dependencies, reachability analysis and navigation work on the static graph; run-time tracing is kept separately in the original plan as the deferred item E09.9.

Details of the schema, checks and views are in `docs/language-constructs/E09-vscode-dependency-graph.md`, § 15. In the implementation, `Compilation.Dependencies` and `Takt.Cli/DependencyExport.cs` are authoritative; the frontend deals with loading, checking the version, filtering and drawing in `TaktWorkbench/src/takt/graph*.ts` and `TaktWorkbench/src/webview/`.
