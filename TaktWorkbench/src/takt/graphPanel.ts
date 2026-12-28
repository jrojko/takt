import { randomBytes } from "node:crypto";
import * as vscode from "vscode";
import type { SequenceStep, Source } from "./graphData";
import type { GraphState } from "./graphs";

const t = vscode.l10n.t;

export interface GraphSelection { nodes?: string[]; cycleId?: string; }
interface Actions { closed(): void; refresh(state: GraphState): Promise<void>; navigate(source: Source): Promise<void>; }
interface Message { type?: string; revision?: string; id?: string; edge?: boolean; nodes?: string[]; edges?: string[]; view?: string; sequenceStart?: string; sequenceLevels?: number; }

const escape = (text: string) => text.replace(/[&<>"]/g, character => `&#${character.charCodeAt(0)};`);

/** The webview with the dependency graph. It gets the graph as data and sends back only what the user has chosen. */
export class GraphPanel {
  private readonly panel: vscode.WebviewPanel;
  private state?: GraphState;
  private selection?: GraphSelection;
  private ready = false;

  constructor(extension: vscode.Uri, private readonly actions: Actions) {
    this.panel = vscode.window.createWebviewPanel("taktDependencies", t("Dependency Graph"), vscode.ViewColumn.Beside,
      { enableScripts: true, localResourceRoots: [vscode.Uri.joinPath(extension, "dist"), vscode.Uri.joinPath(extension, "media")] });
    this.panel.webview.html = this.html(extension);
    this.panel.webview.onDidReceiveMessage((message: Message) => this.receive(message));
    this.panel.onDidDispose(actions.closed);
    this.panel.onDidChangeViewState(({ webviewPanel }) => { if (webviewPanel.visible) this.update(); });
  }

  dispose(): void { this.panel.dispose(); }

  show(state: GraphState, selection: GraphSelection): void {
    this.state = state;
    this.selection = selection;
    this.panel.reveal(vscode.ViewColumn.Beside, true);
    this.update();
  }

  update(): void {
    if (!this.ready || !this.state) return;
    const { graph, project, stale, running, problem } = this.state;
    void this.panel.webview.postMessage({ type: "graph", data: graph?.data, selection: this.selection, project, stale, running, problem });
    this.selection = undefined;
  }

  private async receive(message: Message): Promise<void> {
    if (message.type === "ready") { this.ready = true; this.update(); return; }
    const { state } = this;
    if (!state) return;
    if (message.type === "refresh") return this.actions.refresh(state);
    const { graph } = state;
    if (!graph || message.revision !== graph.data.revision) return;
    if (message.type === "navigate" && !state.stale) {
      const source = (message.edge ? graph.edges : graph.nodes).get(message.id!)?.source;
      if (source) await this.actions.navigate(source);
    }
    if (message.type === "export") await this.export(message, state);
  }

  /** Writes the visible part of the graph together with everything its edges refer to. */
  private async export(message: Message, state: GraphState): Promise<void> {
    const graph = state.graph!;
    const visible = [...new Set((message.nodes ?? []).filter(id => graph.nodes.has(id)))];
    const nodes = new Set(visible);
    const edges = new Set((message.edges ?? []).filter(id => graph.edges.has(id)));
    for (const id of edges) {
      const edge = graph.edges.get(id)!;
      nodes.add(edge.from).add(edge.to);
    }
    const uri = await vscode.window.showSaveDialog({ defaultUri: vscode.Uri.file("dependencies.json"), filters: { JSON: ["json"] } });
    if (!uri) return;
    const { data } = graph;
    const result: Record<string, unknown> = {
      schemaVersion: data.schemaVersion, projectId: data.projectId, revision: data.revision, analysis: data.analysis, stale: state.stale,
      view: String(message.view), visibleNodeIds: visible,
      nodes: data.nodes.filter(node => nodes.has(node.id)), edges: data.edges.filter(edge => edges.has(edge.id)),
      cycles: data.cycles.filter(cycle => cycle.edgeIds.every(id => edges.has(id))),
      depthResults: data.depthResults.filter(depth => nodes.has(depth.nodeId) && depth.edgeIds.every(id => edges.has(id))),
    };
    if (message.view === "sequence" && nodes.has(message.sequenceStart!)) {
      const owners = new Set([...nodes].flatMap(id => [id, graph.nodes.get(id)!.declarationId]));
      const keep = (steps: SequenceStep[]): SequenceStep[] => steps.map(step => ({
        ...step, edgeIds: step.edgeIds?.filter(id => edges.has(id)) ?? null, steps: step.steps ? keep(step.steps) : null,
      }));
      result.sequenceStart = message.sequenceStart;
      result.sequenceLevels = message.sequenceLevels;
      result.sequenceBodies = (data.sequenceBodies ?? []).filter(body => owners.has(body.ownerId)).map(body => ({ ...body, steps: keep(body.steps) }));
    }
    await vscode.workspace.fs.writeFile(uri, Buffer.from(JSON.stringify(result, null, 2) + "\n"));
  }

  private html(extension: vscode.Uri): string {
    const { webview } = this.panel;
    const nonce = randomBytes(16).toString("base64");
    const resource = (...parts: string[]) => webview.asWebviewUri(vscode.Uri.joinPath(extension, ...parts));
    const texts = JSON.stringify(vscode.l10n.bundle ?? {}).replaceAll("<", "\\u003c");
    return `<!doctype html>
<html lang="${vscode.env.language}">
<head>
<meta charset="utf-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src ${webview.cspSource}; script-src 'nonce-${nonce}';">
<link rel="stylesheet" href="${resource("media", "graph.css")}">
<title>${escape(t("Dependency Graph"))}</title>
</head>
<body>
<header>
  <label>${escape(t("View"))} <select id="view"><option value="instances">${escape(t("Instances"))}</option><option value="calls">${escape(t("Calls"))}</option><option value="events">${escape(t("Events"))}</option><option value="cycles">${escape(t("Cycles"))}</option><option value="types">${escape(t("Types"))}</option><option value="execution">${escape(t("Execution"))}</option><option value="impact">${escape(t("Impact"))}</option><option value="sequence">${escape(t("Sequence"))}</option></select></label>
  <label>${escape(t("Layout"))} <select id="engine"><option value="elk">${escape(t("ELK Layered"))}</option><option value="builtin">${escape(t("Built-in"))}</option></select></label>
  <label id="structureControl"><input id="structureOnly" type="checkbox" checked> ${escape(t("Structure only"))}</label>
  <label id="entryControl">${escape(t("Entry"))} <select id="entry"></select></label>
  <label id="focusControl">${escape(t("Focus"))} <select id="focusNode"></select></label>
  <label id="sequenceControl" hidden>${escape(t("Start"))} <select id="sequenceStart"></select></label>
  <label id="emptyBranchesControl" hidden><input id="hideEmptyBranches" type="checkbox"> ${escape(t("Hide empty branches"))}</label>
  <label>${escape(t("Scope"))} <select id="scope"></select></label>
  <label>${escape(t("Direction"))} <select id="direction"><option value="both">${escape(t("Both"))}</option><option value="incoming">${escape(t("Incoming"))}</option><option value="outgoing">${escape(t("Outgoing"))}</option></select></label>
  <label>${escape(t("Levels"))} <input id="levels" type="number" value="2" min="0" max="30"></label>
  <label>${escape(t("Search"))} <input id="search" type="search" placeholder="${escape(t("Name, type or path"))}"></label>
  <label>${escape(t("Nodes"))} <select id="nodeKind"><option value="">${escape(t("All"))}</option></select></label>
  <label>${escape(t("Edges"))} <select id="edgeKind"><option value="">${escape(t("All"))}</option></select></label>
  <label>${escape(t("Highlight"))} <select id="highlight"></select></label>
  <button id="zoomIn" aria-label="${escape(t("Zoom in"))}">+</button><button id="zoomOut" aria-label="${escape(t("Zoom out"))}">−</button>
  <button id="fit">${escape(t("Fit"))}</button><button id="inspector" aria-pressed="true">${escape(t("Inspector"))}</button><button id="reset">${escape(t("Reset"))}</button>
  <button id="refresh">${escape(t("Analyze"))}</button><button id="export">${escape(t("Export JSON"))}</button>
</header>
<main>
  <div id="viewport">
    <svg id="graph" role="group" aria-label="${escape(t("Dependency graph"))}">
      <defs><marker id="arrow" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="8" markerHeight="8" markerUnits="userSpaceOnUse" orient="auto-start-reverse"><path d="M 0 0 L 10 5 L 0 10 z"/></marker></defs>
      <g id="scene"></g>
    </svg>
  </div>
  <aside id="details" aria-label="${escape(t("Selection details"))}"></aside>
</main>
<footer><span id="status" role="status"></span><span id="layoutStatus"></span><span>${escape(t("Dashed edges: possible or conditional. Thick edges: selection or marked path. References are bindings, not data flow."))}</span></footer>
<script id="l10n" type="application/json" nonce="${nonce}">${texts}</script>
<script nonce="${nonce}" src="${resource("dist", "elk.bundled.js")}"></script>
<script nonce="${nonce}" src="${resource("dist", "webview.js")}"></script>
</body></html>`;
  }
}
