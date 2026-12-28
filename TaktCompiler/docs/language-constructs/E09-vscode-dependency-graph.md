# E09 – Graph of events, calls and dependencies in VS Code

[← Overview of language constructs and proposals](README.md)

## Current implementation

| ID | Name of the construct | State | Implemented | Remaining |
|---|---|---|---|---|
| E09.1 | Semantic graph and identity of instances | Implemented |  | — |
| E09.2 | Detection of cycles and depth check | Implemented |  | The internal course of external ST initializations is opaque. |
| E09.3 | Versioned JSON and integration of diagnostics | Implemented |  | — |
| E09.4 | CodeLens, navigation and Call Hierarchy | Implemented |  | — |
| E09.5 | Interactive Call, Event and Cycle Graph | Implemented |  | — |
| E09.6 | Hierarchical Instance Graph | Implemented |  | — |
| E09.7 | Type, Execution and Impact Graph | Implemented |  | — |
| E09.8 | Static sequence diagrams | Implemented |  | — |
| E09.9 | Run-time tracing | Deferred |  | A separate future assignment. |

[Data contract, test coverage and known limits](#15-implementation)

## 1. Goal

Extend the compiler of the Takt language and its VS Code extension with a static analysis of synchronous calls and events, diagnostics of potential recursion and an interactive visualization of the architecture of a program.

The graph is derived from the source code. It is not a separate editable model and must not introduce another configuration layer that the user would have to keep synchronized with the program.

**Difficulty:** 3 (basic implementation of E09) · **Usefulness:** 5

## 2. Principles of the architecture

- The compiler is the only authoritative source of semantic information.
- The VS Code extension provides presentation, navigation, filtering and interaction; it does not repeat the semantic analysis.
- All views come from the same graph model.
- The analysis uses statically known instances, types, interfaces, references and event bindings.
- Keep the case-sensitive identity of Takt symbols and the case-insensitive resolution of identifiers that come from the IEC environment.
- The basic analysis must not require a connection to the PLC, a run of the program or run-time instrumentation.
- The extension must not upload the program to the PLC automatically when the graph is updated.

## 3. Semantic graph in the compiler

### 3.1 Nodes

The model must allow the representation of:

- root programs and their entry points;
- static component instances including the full path in the hierarchy;
- types, methods and events;
- single declarations of handlers, including inline ones;
- external ST functions and function blocks;
- unknown or opaque call targets.

The identity of a node must not be based only on the displayed name. Two instances of the same type have different nodes. Stable identifiers are to allow the selection in the editor to be restored after a change of the code if the symbol still exists.

### 3.2 Edges

| Kind | Meaning |
|---|---|
| `call` | An explicit call of a method or function |
| `indirectCall` | A potential target of an indirect call, for example through an interface |
| `emit` | Raising an event from a method or handler |
| `handler` | Binding of an event to a concrete handler |
| `taskEnable`, `taskDisable` | Setting or clearing the activation bit of a native task |
| `contains` | A structural relation of an instance and its member |
| `reference` | A statically known reference to another component or I/O |

The structural edges `contains` and `reference` are not by themselves edges of synchronous execution and must not cause false diagnostics of recursion.

A change of an activation bit belongs to the non-synchronous edges. It is shown in the Calls view and in the sequence diagram as a note at the place of the operation. The synchronous analysis of recursion, depth and reachability leaves it out. The method of the task itself has its own entry point by [L05](L05-program-processes.md).

Every place of a call and every `emit` must be traceable in the source code. Several places of a call between the same nodes must stay distinguishable, even if the visualization aggregates them into one edge.

### 3.3 Indirect calls

The compiler determines a conservative set of possible targets. If the target cannot be safely narrowed to a single instance, it includes all admissible targets. Conditional edges stay part of the analysis if the compiler cannot prove that they are unreachable.

Mark external ST calls with unknown behaviour as opaque. If a return to Takt cannot be excluded, the result of the analysis must not declare a full guarantee of acyclicity or a finite upper bound of the depth of the whole chain.

## 4. Check of cycles and call depth

### 4.1 Synchronous cycles

Make a projection of the graph of synchronous execution covering ordinary calls, possible targets of indirect calls and the bindings `emit → handler`. With an algorithm for strongly connected components (such as Tarjan or Kosaraju) identify cycles including direct recursion.

Example:

```csharp
on a.Changed b.Update();
on b.Changed a.Update();
```

If both methods `Update()` synchronously raise the corresponding events `Changed`, a cycle arises:

```mermaid
flowchart LR
    A["a.Update()"] -->|emit| EA(["a.Changed"])
    EA --> HA["on a.Changed"]
    HA --> B["b.Update()"]
    B -->|emit| EB(["b.Changed"])
    EB --> HB["on b.Changed"]
    HB --> A
```

In the first version reject potential synchronous cycles, even if some run-time conditions could end the recursion. A repeated call in further PLC cycles is not by itself a synchronous recursion. Bindings deferred in time, if the language supports them, must be distinguished from synchronous ones.

A diagnostic must contain at least one concrete closed chain of edges for each reported cyclic component. It is not necessary to enumerate all possible cycles.

### 4.2 Maximum depth

For the acyclic projection compute the longest path from each entry point of the program and compare it with the limit of the target environment.

- Distinguish the length of the graph path from the actual call depth: event nodes and structural nodes do not have to correspond to separate call frames.
- Define the metric and its unit by the actual way the target code is generated.
- Take hidden helper functions or FBs into account if they contribute to the limit of the target.
- When the limit is exceeded, give the concrete deepest chain, the value reached and the limit.
- If the limit or behaviour of an external target is not known, state this fact; do not invent a numeric limit.

The call depth is not the WCET. Sequential handlers can increase the execution time without increasing the maximum stack depth.

## 5. Diagnostics in VS Code

Use the standard diagnostic interface of VS Code, or the corresponding LSP mechanism if the existing extension uses it.

A diagnostic contains the severity, a stable error code, the primary source position and related source positions of the single steps of the chain (`DiagnosticRelatedInformation`). Adapt the concrete numeric codes to the existing diagnostic system of Takt.

Example:

```text
Error: Potential synchronous event cycle
  a.Update()
    → emit a.Changed
    → on a.Changed
    → b.Update()
    → emit b.Changed
    → on b.Changed
    → a.Update()
```

Required behaviour:

- errors are visible in the Problems panel and directly in the source code;
- from the related positions it is possible to go to the single steps of the chain;
- from the context of a diagnostic the graph of the concrete cycle can be opened;
- distinguish separately a proven/potential cycle, an exceeded limit and an incomplete analysis;
- if the state of the compilation allows it, export the graph even with an E09 error so that the cycle can be shown.

## 6. Data contract compiler–extension

The primary format is versioned JSON. DOT can serve as an optional export, not as the only semantic format.

Proposed name: `dependencies.json`. Adapt the location and the way of passing it to the existing integration of the compiler and VS Code. The file is a generated output, not a user configuration.

An illustrative cut of the contract:

```json
{
  "schemaVersion": 1,
  "analysis": {
    "status": "complete",
    "hasSynchronousCycles": false,
    "depthUnit": "targetCallFrames"
  },
  "nodes": [
    {
      "id": "method:a.Update",
      "kind": "method",
      "instanceId": "instance:a",
      "name": "Update",
      "source": {
        "file": "Sensor.takt",
        "start": { "line": 12, "character": 4 },
        "end": { "line": 12, "character": 10 }
      }
    },
    {
      "id": "event:a.Changed",
      "kind": "event",
      "instanceId": "instance:a",
      "name": "Changed"
    },
    {
      "id": "handler:main:1",
      "kind": "handler",
      "name": "on a.Changed"
    }
  ],
  "edges": [
    {
      "id": "edge:1",
      "from": "method:a.Update",
      "to": "event:a.Changed",
      "kind": "emit",
      "synchronous": true
    },
    {
      "id": "edge:2",
      "from": "event:a.Changed",
      "to": "handler:main:1",
      "kind": "handler",
      "synchronous": true,
      "order": 0
    }
  ],
  "entryPoints": [],
  "cycles": [],
  "depthResults": [],
  "diagnostics": []
}
```

The example is a cut, not a complete export of a valid project. The final contract must also describe the source ranges of edges, bindings to declarations, the identity of the project and the revision of the analysis, possible targets of an indirect call, uncertainty, conditionality and completeness of the graph.

Export the order of handlers only when the semantics of the language or the generated code determine it; otherwise mark it as undetermined. Unify the source positions with VS Code (zero-based lines and UTF-16 positions), or introduce an explicit conversion.

An update of the graph is to be atomic. The extension must reject an incompatible version of the schema and visibly mark the graph as outdated if it does not match the current source code. When the syntax or semantic analysis fails, the last available graph can be kept with its state marked.

## 7. Integration with the editor

### 7.1 CodeLens

Above relevant declarations show, for example:

```csharp
// 3 subscribers · 2 emitters · Show graph
 event Changed;

// 5 callers · 1 emitted event · Depth: 4 · Show graph
 void Update() {
     emit Changed;
 }
```

The texts above declarations represent CodeLens, not generated comments in the source code.

- `callers`: a list of calling places;
- `subscribers`: a list of handlers of the event;
- `emitters`: a list of raising places;
- `Depth`: the maximum known following depth by the defined metric;
- `Show graph`: opening the context graph.

For a declaration of a type with several instances distinguish the aggregated view from a view of a concrete instance. The number of calling places must not be confused with the number of unique calling methods. CodeLens must be configurable and possible to turn off.

### 7.2 Call Hierarchy

Use the standard `CallHierarchyProvider` or the corresponding LSP functionality. Support incoming and outgoing calls including synchronous propagation of events.

An implicit call through a handler must be distinguishable from an explicit call. If the standard interface does not allow a faithful representation of events and their bindings, add a separate tree view.

### 7.3 Hover and navigation

When the pointer is over a method, event or binding, show basic semantic information. Allow going to the declaration, the place of raising and the declaration of the handler.

## 8. Interactive graphic editor

### 8.1 Interface

The command `Takt: Show Dependency Graph` opens a separate `WebviewPanel`.

```text
┌───────────────────────────────────────────────────────────────┐
│ Takt – Dependency Graph                                      │
├───────────────────────────────────────────────────────────────┤
│ View: [Events ▾]  Scope: [office ▾]  Direction: [Both ▾]       │
│ Search: [____________]   [Cycles] [Fit] [Reset] [Export]      │
├────────────────────────────────────────────┬──────────────────┤
│                                            │ Selected node    │
│            ┌──────────────┐                │ office.Changed   │
│            │office.Update │                │ Kind: event      │
│            └──────┬───────┘                │ Emitters: 1      │
│                   │ emit                   │ Subscribers: 2   │
│            ╭──────▼───────╮                │                  │
│            │office.Changed│                │ Go to source     │
│            ╰──┬────────┬──╯                │ Show incoming    │
│               │        │                   │ Show outgoing    │
│         ┌─────▼───┐ ┌──▼───────────┐        │                  │
│         │handler 1│ │handler 2     │        │                  │
│         └─────────┘ └──────────────┘        │                  │
├────────────────────────────────────────────┴──────────────────┤
│ Analysis: complete · Graph revision: …                       │
└───────────────────────────────────────────────────────────────┘
```

### 8.2 Interaction

- Zoom, panning, fitting the graph to the size of the window.
- Searching for a node by name, type or the full path of the instance.
- Selecting a node and showing its details.
- A double click or an explicit command to go to the source code.
- Filtering of edges and nodes by kind.
- Incoming, outgoing or bidirectional dependencies from the selected node.
- Limiting the number of levels of dependencies shown.
- Collapsing and expanding groups of instances.
- Highlighting a concrete cycle or the deepest path.
- Keeping the context of the selection and filters when the graph is updated, if possible.
- Export of the selected graph to JSON; DOT and SVG as optional extensions.

### 8.3 Visual conventions

| Element | Display |
|---|---|
| Method | Rectangular node |
| Event | Rounded node |
| Handler | A separate node or an explicitly marked aggregated edge |
| Instance | A collapsible group with a name and type |
| Ordinary call | Solid directed edge |
| Raising an event | A distinct directed edge marked `emit` |
| Conditional or possible binding | Dashed edge with a corresponding legend |
| Opaque target | A warning symbol and a description of the uncertainty |
| Cyclic path | Strong highlighting of nodes and edges |

Respect the light, dark and high-contrast themes of VS Code. Meaning must not be conveyed by color only.

### 8.4 Technology

The current implementation uses its own SVG renderer without React or Cytoscape.js. Two algorithms are available in the `Layout` menu: `ELK Layered` (default) and `Built-in` (its own deterministic layered layout). The ELK adapter passes the hierarchy, ports and sizes of nodes; the renderer uses the returned coordinates and orthogonal routes of edges. The Instance Graph has a horizontal orientation, the other views a vertical one. When ELK is not available or fails, Built-in is used and the reason is shown in the status line. Asynchronous results of the layout must not overwrite a newer state of the graph.

When the VSIX is built, the script `prepare-elk.cjs` copies the locally available browser bundle `elk.bundled.js` and the licence files to `dependency-webview/vendor/`. The preparation can be started with the command `npm run prepare:elk`. The command `npm run vsix` does it automatically. If the package `elkjs` is not available, the dependency can be added in the npm workspace or the bundle prepared by hand. The built-in layout works without the library too.

The Webview must work offline, use locally packed resources and secure communication with the host extension. Do not allow arbitrary execution of code based on the contents of the graph.

## 9. Views of the graph

| View | Contents | Priority |
|---|---|---|
| Call Graph | Explicit and implicit synchronous calls | P1 |
| Event Graph | Sources of events, emits and handlers | P1 |
| Cycle Graph | Concrete cyclic components and diagnostic paths | P1 |
| Instance Graph | Hierarchy of instances and dependencies between components | P1 |
| Type Graph | Aggregated dependencies between types | P2 |
| Execution Graph | Potential calls from a chosen entry point | P2 |
| Impact Graph | Forward and backward reachability of the selected node | P2 |
| Sequence Diagram | Potential order of synchronous calls | P2 |

### 9.1 Instance Graph

An essential view for the component concept of Takt. It must allow the hierarchy to be collapsed by the actual structure of instances, not by a supposed structure of the house derived from names.

Example:

```mermaid
flowchart TD
    Alarm[alarm : Alarm] -->|Activated| Room[office : Room]
    Alarm --> Presence[presence : Presence]
    subgraph Office[office : Room – internal structure]
        Room -->|AllOff| Main[mainLight : Light]
        Room -->|AllOff| Desk[deskLight : Light]
    end
    Presence --> Desk
```

When a group is collapsed, aggregate the edges between components. Show the number of hidden bindings and allow them to be expanded. An aggregated cycle between groups is not automatically a proof of recursion; diagnostics always come from the original execution graph.

The default mode `Structure only` shows structural bindings; `contains` is represented by graphic nesting and reference bindings by named ports including array indexes. When the mode is turned off, aggregated synchronous bindings are shown too. References do not express a derived direction of data flow. The inspector is collapsible, a selection highlights the neighbouring bindings and secondary labels are hidden when zoomed out.

### 9.2 Type Graph

The view `Types` aggregates concrete instances and abstract contexts by the qualified type. The number of instances does not include template nodes. Aggregated edges keep the identity of the original bindings; the inspector provides a list of the original members and their source positions. `Scope` selects the type of the chosen instance, not its subtree. The aggregated graph is not used for diagnostics of recursion.

The export contains programs, components, interfaces, enumerations, structures, nominal types and aliases, including unused declarations. The relation `implements` leads from a component to the declared interface. For an unused type the inspector can open the declaration and shows zero concrete instances.

### 9.3 Execution Graph

The view `Execution` allows an exported entry point (`Entry`) or all entry points to be chosen. For a method assigned to several processes it shows their numbers together. The export keeps the order of methods within a process, in P0 including the handlers of the beginning and end of the cycle and the configured ST calls. A change of the loaded `.mcf` configuration can change the assigned task numbers, so the file is among the inputs of the graph. The view goes only through outgoing synchronous edges including possible indirect calls and propagation of events.

The inspector shows the reachability in the set scope, opaque targets, the state of the analysis and the depth results from the compiler. The deepest known path can be highlighted. The result is potential reachability, not the order of execution.

### 9.4 Impact Graph

Forward reachability answers the question what the selected method or event can activate directly or indirectly. Backward reachability shows possible sources of activation.

Do not confuse this view with a complete analysis of data dependencies or a guarantee of the impact of a program change. An analysis of reading and writing shared state would require another model.

In the implementation the starting symbol is chosen with `Focus` or the `Show impact` actions in the inspector. `Incoming` and `Outgoing` are separate directed traversals; `Both` is their union, not a traversal of an undirected graph. Structural bindings are excluded.

For both Execution and Impact, `Levels` limits the number of edges of the traversal, not the number of target call frames. Searching and filters of node kinds can hide intermediate nodes; the numbers of reached and shown nodes must therefore be distinguished. The export keeps the original semantic nodes and edges, not the synthetic identifiers of the type projection.

### 9.5 Sequence Diagram

In the view **Sequence** choose an entry point or event in the **Start** menu. The action **Show sequence** in the inspector opens the selected method, function, event or handler. **Levels** sets the default nesting of calls. A double click on a message opens its source place.

```mermaid
sequenceDiagram
    participant A as alarm
    participant R as office
    participant M as mainLight
    participant D as deskLight
    A->>R: emit Activated / handler
    R->>M: Off()
    M-->>R: return
    R->>D: Off()
    D-->>R: return
    R-->>A: return
```

The diagram shows the potential synchronous course of the program. Branches and possible targets of indirect calls are shown as alternatives, a loop has one structured body and the consumption of an event conditions the start of further handlers. An undetermined order is marked. The timeline has a fixed order derived from the compiler. The choice of ELK or Built-in applies when you return to a graph view.

The labels of conditions, calls and headers of `foreach` are taken from the source text. Related `else if` clauses share one frame and each carries its own evaluation of the condition. **Hide empty branches** hides empty branches. A square on the timeline of the method marks an explicit `return`, `break` and `continue` have separate marks of the transition. The body of a call can be expanded or collapsed directly in the diagram with the buttons **+** and **−**. A row with the number of possible targets of an indirect call expands to the concrete instances.

## 10. Updates and performance

- For the first version an update after an ordinary compilation of Takt is enough.
- Later a semantic analysis of unsaved source code or an analysis in the background with debounce and cancelling of outdated requests can be added.
- Do not open the whole graph of a large project automatically; limit the default view to the context of the active symbol or the root hierarchy of instances.
- A costly layout of the graph must not block the host extension.
- Verify usability on a synthetic project with thousands of nodes; set concrete time limits by measurement and the target development environment.

## 11. Stages of implementation

The rating 1–5 is indicative, before an inspection of the existing implementation.

| Stage | Output | Difficulty | Usefulness |
|---|---|---:|---:|
| E09.1 | Semantic graph and identity of instances | 3 | 5 |
| E09.2 | Detection of cycles and depth check | 2 | 5 |
| E09.3 | Versioned JSON and integration of diagnostics | 2 | 5 |
| E09.4 | CodeLens, navigation and Call Hierarchy | 2 | 5 |
| E09.5 | Interactive Call/Event/Cycle Graph | 3 | 5 |
| E09.6 | Hierarchical Instance Graph | 3 | 5 |
| E09.7 | Type, Execution and Impact Graph | 2 | 4 |
| E09.8 | Static sequence diagrams | 3 | 4 |
| E09.9 | Run-time tracing – a separate future assignment | 5 | 4 |

The stages E09.1–E09.8 are implemented. E09.9 is deferred to a separate assignment. The rating in the table comes from the original estimate of difficulty.

## 12. Acceptance criteria and tests

| ID | Scenario | Expected result |
|---|---|---|
| T01 | Direct recursion of a method | An error and a traceable cyclic path |
| T02 | Indirect recursion by ordinary calls | An error including the chain |
| T03 | A cycle through two synchronous handlers | An error and the complete chain emit/handler/call |
| T04 | An event with three independent handlers | All bindings, without false recursion |
| T05 | A conditional recursive branch | A conservative rejection if unreachability cannot be proven |
| T06 | Two independent instances of the same type | Different nodes, without a false joining of their calls |
| T07 | An indirect call through an interface | All statically admissible targets included |
| T08 | An opaque ST function | An explicit mark of an incomplete analysis |
| T09 | An acyclic path at the limit | Accepted |
| T10 | An acyclic path over the limit | An error with the value, limit and path |
| T11 | Sequential handlers without nesting | The depth is not wrongly the sum of their depths |
| T12 | A structural cycle of references without recursion of calls | No error of synchronous recursion |
| T13 | A change of a declaration or binding and a compilation | Update of the graph and diagnostics |
| T14 | A double click on a node or a choice of a related diagnostic | Going to the right source position |
| T15 | A compilation with an E09 error | The cyclic graph is available if the semantic analysis was completed |
| T16 | A failed analysis or incompatible JSON | A visible outdated or unavailable state, without pretending to be current |
| T17 | Collapsing and expanding a group of instances | Bindings kept, original diagnostics unchanged |
| T18 | Repeated activation in different PLC cycles | Does not by itself cause an error of synchronous recursion |
| T19 | Different letter case in Takt and IEC symbols | The identity follows the rules of the language concerned |
| T20 | Opening the graph without a connection to the PLC and the internet | Fully working static visualization |

## 13. Out of scope

- Graphic editing of the program and generation of source code back from it.
- Automatic removal of recursion or changes of the order of handlers.
- Automatic computation of the WCET from the call graph alone.
- A complete analysis of states and data dependencies.
- Run-time tracing and instrumentation of Foxtrot; solve separately.

## 14. Instructions for the implementation

Before starting changes, go through the existing compiler, semantic model, generator of the target code, diagnostics and the VS Code extension. Identify existing mechanisms that can be extended instead of building a parallel infrastructure.

Verify in particular the actual representation of handlers, the order of their execution, the rules of indirect calls, the depth limit of the target and the way the compiler communicates with the extension. Adapt the proposed command names, the JSON schema and libraries to the existing conventions of the project.

Divide the implementation by stages, add automatic tests of the compiler and integration tests of the extension. Document the data contract and the user controls. For each stage give the acceptance criteria met, the known limits and any deviations from the assignment.

## 15. Implementation

### Export and diagnostics

`takt check <project.taktproj> --dependency-graph <path>` and the same option of `takt build` write a JSON document atomically. With the error TK4009 or TK4010 the output stays readable if the analyzed graph is available. With a syntax error or another blocking semantic error the output contains the state `unavailable`. Without the option `--dependency-graph` the file is not made. Tasks of the extension pass a path in its storage and remove the file after processing.

| Field of version 1 | Meaning |
|---|---|
| `schemaVersion`, `projectId`, `revision` | The version is 1, the identity is the absolute path to the project or to the first separate source. The revision is the SHA-256 of the serialized contents of the analysis. |
| `projectFiles`, `files`, `configurationFiles` | Project inputs, absolute paths and SHA-256 of the text of the analyzed sources and paths of the known libraries, symbols, descriptions of web overviews, ST sources and the used `.mcf` configuration. The hash of sources uses UTF-8 without BOM and keeps line ends. |
| `analysis` | The state `complete`, `incomplete` or `unavailable`, the occurrence of known cycles, the presence of generated entries, the target, the origin of the limit and the unit `targetCallFrames`. A known cycle can be found in an incomplete analysis too. |
| `nodes` | The identity combines the kind of the node, the qualified symbol and, as needed, the full path of the instance. `declarationId` groups instances of the same declaration. `template` marks an abstract context of a type without a concrete instance. `opaque` marks an opaque target. `depth` and `depthComplete` describe the known depth from the node, or its unavailability. |
| `edges` | Edges have an `id` unique in the revision, the ends `from` and `to`, a kind and the flags `synchronous`, `conditional` and `possible`. `siteId` groups alternative targets of the same source place. `order` is the order of the handler for a concrete instance and event, otherwise `null`. |
| `entryPoints`, `cycles`, `depthResults`, `diagnostics` | Entry points carry the limit of the target and the frames of the outer caller. A cycle refers to the nodes of the component and to one closed chain of edges. Depth results have the longest known chain and a completeness flag. A diagnostic uses a stable code, classification, severity, source position and the IDs of steps. |
| `sequenceBodies` | An optional field of version 1. `ownerId` is the ID of a shared declaration or of a concrete node of an event or generated routine. The ordered `steps` carry the kind, label, source and nested steps. The optional `condition` contains the source text of the condition or selector. Interactions refer through `siteId` to possible targets for the current instance or through `edgeIds` to already ordered edges. |

Type nodes carry `typeKind` and the qualified name in `type`. The edges `implements` are structural. The steps `choice`, `branch`, `elseIf`, `case`, `optional`, `loop` and `phase` capture the structure of the control flow. The steps `return`, `break`, `continue` and `fallthrough` mark transitions out of the ordinary sequence. `unordered` marks a group without a guaranteed order. Calls inside a condition are separate steps `interaction` at the place of evaluation. The text in `condition` serves as a label.

The source range `source` contains the absolute `file` and zero-based `start` and `end` with the items `line` and `character` in UTF-16. The end is exclusive. Generated and external nodes can have the range `null` or the source of the generating declaration. The ID of a handler declaration comes from the path of the source, the event and the order of the handler for this pair.

TK4009 marks a synchronous cycle and TK4010 exceeding the limit of the target. TK4027 identifies an opaque binding in the graph. The analysis uses the existing verified F2 values 17 for the cycle and 24 for generated initializations. For K it gives the verified safe value 16, because the exact limit was not measured. The entry and each nested call add one frame, an event node zero. Sequential handlers form alternative paths from the event and the depth is their maximum. Generated initialization routines take their bindings from the IR, including IEC instance initializers. When the process ends before the IR is run, their availability is marked directly in the contract.

For separate programs from `iecPrograms` the analysis shares with xPRO the rules for the existence of `__InstanceInit__`. It considers own initializers, pointers and nested declared types. An unknown declaration of a program is judged conservatively, the same as in xPRO generation. Each emitted call has its own entry **P 58**, one known frame and an opaque body. Calls of initializers and `Startup` are sequential in P 58, so their depths are not added.

### Coverage of the stages

| Stage | Implementation and coverage |
|---|---|
| E09.1 | Static hierarchy, source identities, bindings of ports and arrays of references and conservative alternatives of receivers. Tests T04, T06–T08 and T19 on the semantic model. For a receiver passed as a parameter the analysis can use all compatible instances. |
| E09.2 | Tests T01–T05, T09–T12 and T18. A regression compares the P 58 entries with the generated xPRO for a program with initialization, without it, with a nested FB and with an external declaration. |
| E09.3 | Atomic export and diagnostics with references to steps. Tests T13, T15 and T16 on the CLI, rejection of an incompatible version in the extension. The VS Code integration watches changes of known files in the open workspace and verifies the hash of Takt sources when it takes over the graph. |
| E09.4 | CodeLens, hover, incoming and outgoing Call Hierarchy and opening a cycle from a diagnostic. A host test of the extension covers diagnostics, placement, CodeLens, the hierarchy, going to a declaration, opening the panel and invalidation after a change of the buffer (T14). |
| E09.5–E09.6 | The views Calls, Events, Cycles and the hierarchy Instances. The Webview resources are part of the package and the display makes no network requests. The projection of grouping, direction and scope has automatic tests including a synthetic graph with 5,000 nodes. The [manual of the extension](../../../docs/developers/vscode.md#dependency-graph) describes the controls and export. |
| E09.7 | Tests cover unused declarations, `implements` bindings, the identity of edges, directed reachability, the entry point and opaque targets. |
| E09.8 | Tests check the order of arguments, nested branches, phases of loops, possible targets of indirect calls, the order and consumption of events, the end of expansion at recursion and the rendering of SVG. |

### Visualization and state of verification

- `dependency-webview/model.js`: projection and aggregation of the graph, the structural mode and the new views of E09.7.
- `dependency-webview/layout.js`: its own layered layout; it does not guarantee the removal of all crossings and collisions of lines.
- `dependency-webview/elk-layout.js`: the ELK adapter for the hierarchy, ports and geometry of edges.
- `dependency-webview/sequence-model.js` and `sequence-render.js` show ordered interactions and frames of branches and loops on an SVG timeline.
- `dependency-webview/graph.js` and `graph.css`: the SVG renderer, selection, navigation, filters, inspector and asynchronous updates.
- `dependency-panel.cjs`: the host panel, the choice of the view and layout.
- `prepare-elk.cjs`: preparation of the local library for distribution.

An automatic matrix tries all seven graph views with the Built-in layout and with the real library ELK.js. It checks the placement of nodes and the routing of all shown edges. The sequence view has its own test of the structure, timeline and navigation. `npm test` runs both sets. For the test with the real ELK.js the library must be available in the npm workspace.

The complete set of the compiler passed with 1,019 tests, the set of the extension with 28 tests without skipping. The host test in an isolated VS Code and the build of the VSIX with a local ELK passed too. The export of the project TaktZony loaded in all views. Both layouts processed its nonempty graphs, and the program entry had five participants in the Sequence view. The empty view Cycles in TaktZony corresponds to an analysis without synchronous recursion. A separate regression scenario covers cyclic edges.

### Remaining limits

External ST bodies and their internal depth stay opaque. `Levels` controls the automatic expansion of a sequence. Even with manual expansion the traversal stops at a repeated entry to the same call on the active path or at the limit of 500 shown steps. The run of the program determines the number of passes through a loop and the actual choice of branches. An analysis of reading and writing shared state and run-time tracing stay outside this scope.

In a local measurement `takt check` exported a synthetic project with 1,000 instances in about 0.84 s including the start of the process. The export had 5,004 nodes and 7,002 edges. A unit test of the projection for the Webview selects from 5,000 nodes three nodes in the required context up to two levels.
