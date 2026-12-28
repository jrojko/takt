import * as vscode from "vscode";
import { command, LANGUAGE_TAKT, PREFIX, setting, settingId } from "../core/ids";
import { pathKey, samePath } from "../core/paths";
import type { Graph, GraphEdge, GraphNode, Source } from "./graphData";
import { sites } from "./graphData";
import { GraphPanel, GraphSelection } from "./graphPanel";
import { caption, GraphState, TaktProjects } from "./graphs";

const t = vscode.l10n.t;
export const showContextCommand = command("dependencyContext");
const showReferencesCommand = command("dependencyReferences");

const range = ({ start, end }: Source) => new vscode.Range(start.line, start.character, end.line, end.character);
const location = (source: Source) => new vscode.Location(vscode.Uri.file(source.file), range(source));

interface Occurrence { state: GraphState & { graph: Graph }; nodes: GraphNode[]; }

/** Navigation over the dependency graph in the editor: CodeLens, hover, definition, call hierarchy and the panel. */
export class GraphFeatures implements vscode.Disposable {
  private panel?: GraphPanel;
  private readonly links = new WeakMap<vscode.CallHierarchyItem, { state: Occurrence["state"]; ids: string[] }>();
  private readonly changed = new vscode.EventEmitter<void>();
  private readonly owned: vscode.Disposable[];

  constructor(private readonly context: vscode.ExtensionContext, private readonly projects: TaktProjects, private readonly analyze: (project: string) => Promise<void>) {
    const selector: vscode.DocumentSelector = { language: LANGUAGE_TAKT, scheme: "file" };
    this.owned = [
      this.changed,
      projects.onDidChange(() => { this.changed.fire(); this.panel?.update(); }),
      vscode.workspace.onDidChangeConfiguration(event => { if (event.affectsConfiguration(settingId("codeLens"))) this.changed.fire(); }),
      vscode.commands.registerCommand(showContextCommand, (project: string, selection: GraphSelection) => this.show(project, selection)),
      vscode.commands.registerCommand(showReferencesCommand, (uri: vscode.Uri, position: vscode.Position, sources: Source[]) =>
        vscode.commands.executeCommand("editor.action.showReferences", uri, position, sources.map(location))),
      vscode.languages.registerCodeActionsProvider(selector, { provideCodeActions: (document, _range, context) => this.cycleActions(document, context) },
        { providedCodeActionKinds: [vscode.CodeActionKind.QuickFix] }),
      vscode.languages.registerCodeLensProvider(selector, { onDidChangeCodeLenses: this.changed.event, provideCodeLenses: document => this.codeLenses(document) }),
      vscode.languages.registerHoverProvider(selector, { provideHover: (document, position) => this.hover(document, position) }),
      vscode.languages.registerDefinitionProvider(selector, {
        provideDefinition: (document, position) => {
          const found = new Map<string, vscode.Location>();
          for (const { state, edge } of this.callsAt(document, position)) {
            const source = state.graph.nodes.get(edge.to)!.source;
            if (source && edge.kind !== "handler") found.set(JSON.stringify(source), location(source));
          }
          return [...found.values()];
        },
      }),
      vscode.languages.registerCallHierarchyProvider(selector, {
        prepareCallHierarchy: (document, position) => this.at(document, position).map(({ state, nodes }) => this.hierarchyItem(state, nodes)),
        provideCallHierarchyIncomingCalls: item => this.calls(item, true).map(({ other, ranges }) => new vscode.CallHierarchyIncomingCall(other, ranges)),
        provideCallHierarchyOutgoingCalls: item => this.calls(item, false).map(({ other, ranges }) => new vscode.CallHierarchyOutgoingCall(other, ranges)),
      }),
    ];
  }

  dispose(): void { this.panel?.dispose(); this.owned.forEach(item => item.dispose()); }

  /** The analyzed project and the graph nodes of the declaration under the cursor, when it is clear. */
  selectionAt(document: vscode.TextDocument, position: vscode.Position): { project: string; nodes: string[] } | undefined {
    const found = this.at(document, position);
    return found.length === 1 ? { project: found[0]!.state.project, nodes: found[0]!.nodes.map(node => node.id) } : undefined;
  }

  show(project: string, selection: GraphSelection = {}): void {
    this.panel ??= new GraphPanel(this.context.extensionUri, {
      closed: () => { this.panel = undefined; },
      refresh: state => this.analyze(state.project),
      navigate: async source => {
        const target = location(source);
        await vscode.window.showTextDocument(target.uri, { selection: target.range, viewColumn: vscode.ViewColumn.One });
      },
    });
    this.panel.show(this.projects.state(project), selection);
  }

  private get fresh(): Occurrence["state"][] {
    return [...this.projects.states.values()].filter((state): state is Occurrence["state"] => !state.stale && !!state.graph);
  }

  private declarations(document: vscode.TextDocument): Occurrence[] {
    const key = pathKey(document.uri.fsPath);
    return this.fresh.flatMap(state => [...state.graph.declarations.get(key)?.values() ?? []].map(nodes => ({ state, nodes })));
  }

  private at(document: vscode.TextDocument, position: vscode.Position): Occurrence[] {
    return this.declarations(document).filter(({ nodes }) => range(nodes[0]!.source!).contains(position));
  }

  /** The innermost calls at the position. */
  private callsAt(document: vscode.TextDocument, position: vscode.Position): Array<{ state: Occurrence["state"]; edge: GraphEdge }> {
    const key = pathKey(document.uri.fsPath);
    return this.fresh.flatMap(state => {
      let tightest: vscode.Range | undefined;
      const matches: Array<{ state: Occurrence["state"]; edge: GraphEdge }> = [];
      for (const edge of state.graph.executableSites.get(key) ?? []) {
        const at = range(edge.source!);
        if (!at.contains(position) || tightest && !tightest.contains(at)) continue;
        if (!tightest?.isEqual(at)) matches.length = 0;
        tightest = at;
        matches.push({ state, edge });
      }
      return matches;
    });
  }

  private cycleActions(document: vscode.TextDocument, { diagnostics }: vscode.CodeActionContext): vscode.CodeAction[] {
    return diagnostics.flatMap(diagnostic => {
      for (const state of this.fresh) {
        const message = state.graph.data.diagnostics.find(item => item.cycleId && item.code === diagnostic.code && item.message === diagnostic.message &&
          item.source && samePath(item.source.file, document.uri.fsPath) && range(item.source).start.isEqual(diagnostic.range.start));
        if (!message) continue;
        const action = new vscode.CodeAction(t("Show synchronous cycle"), vscode.CodeActionKind.QuickFix);
        action.diagnostics = [diagnostic];
        action.command = { title: action.title, command: showContextCommand, arguments: [state.project, { cycleId: message.cycleId }] };
        return [action];
      }
      return [];
    });
  }

  private codeLenses(document: vscode.TextDocument): vscode.CodeLens[] {
    if (!vscode.workspace.getConfiguration(PREFIX, document.uri).get(setting.codeLens)) return [];
    return this.declarations(document).flatMap(({ state, nodes }) => {
      const at = range(nodes[0]!.source!);
      const lenses = edgeGroups(state.graph, nodes).map(({ label, edges }) => new vscode.CodeLens(at,
        { title: label, command: showReferencesCommand, arguments: [document.uri, at.start, edges.map(edge => edge.source)] }));
      if (nodes[0]!.kind !== "event") lenses.push(new vscode.CodeLens(at, { title: depthLabel(nodes), command: "" }));
      lenses.push(new vscode.CodeLens(at, { title: nodes.length > 1 ? t("Show graph ({0} instances)", nodes.length) : t("Show graph"),
        command: showContextCommand, arguments: [state.project, { nodes: nodes.map(node => node.id) }] }));
      return lenses;
    });
  }

  private hover(document: vscode.TextDocument, position: vscode.Position): vscode.Hover | undefined {
    const found = this.at(document, position);
    if (found.length) {
      const lines = found.map(({ state, nodes }) => [nodes[0]!.name, nodes.length > 1 ? t("{0} instances", nodes.length) : undefined,
        ...edgeGroups(state.graph, nodes).map(({ label }) => label), nodes[0]!.kind !== "event" ? depthLabel(nodes) : undefined].filter(Boolean).join(" · "));
      return new vscode.Hover(new vscode.MarkdownString().appendText(lines.join("\n")), range(found[0]!.nodes[0]!.source!));
    }
    const calls = this.callsAt(document, position);
    if (!calls.length) return undefined;
    const labels = new Set(calls.map(({ state, edge }) => `${edge.kind} → ${caption(state.graph.nodes.get(edge.to)!)}`));
    return new vscode.Hover(new vscode.MarkdownString().appendText([...labels].join("\n")), range(calls[0]!.edge.source!));
  }

  private hierarchyItem(state: Occurrence["state"], nodes: GraphNode[], via?: string): vscode.CallHierarchyItem {
    const node = nodes[0]!;
    const target = location(node.source!);
    const kind = node.kind === "event" ? vscode.SymbolKind.Event : node.kind === "function" ? vscode.SymbolKind.Function : vscode.SymbolKind.Method;
    const detail = [via, nodes.length > 1 ? t("{0} instances", nodes.length) : node.instancePath].filter(Boolean).join(" · ");
    const item = new vscode.CallHierarchyItem(kind, node.name, detail, target.uri, target.range, target.range);
    this.links.set(item, { state, ids: nodes.map(member => member.id) });
    return item;
  }

  private calls(item: vscode.CallHierarchyItem, backwards: boolean): Array<{ other: vscode.CallHierarchyItem; ranges: vscode.Range[] }> {
    const link = this.links.get(item);
    if (!link || link.state.stale) return [];
    const { graph } = link.state;
    const index = backwards ? graph.incoming : graph.outgoing;
    const groups = new Map<string, { node: GraphNode; kind: string; edges: GraphEdge[] }>();
    for (const edge of link.ids.flatMap(id => index.get(id) ?? [])) {
      const node = graph.nodes.get(backwards ? edge.from : edge.to)!;
      if (!edge.synchronous || !node.source) continue;
      const key = `${node.id}/${edge.kind}`;
      const group = groups.get(key) ?? { node, kind: edge.kind, edges: [] };
      group.edges.push(edge);
      groups.set(key, group);
    }
    return [...groups.values()].map(({ node, kind, edges }) => {
      const other = this.hierarchyItem(link.state, [node], kind);
      const file = (backwards ? other : item).uri.fsPath;
      return { other, ranges: sites(edges).filter(edge => samePath(edge.source!.file, file)).map(edge => range(edge.source!)) };
    });
  }
}

function edgeGroups(graph: Graph, nodes: GraphNode[]): Array<{ label: string; edges: GraphEdge[] }> {
  const incoming = nodes.flatMap(node => graph.incoming.get(node.id) ?? []);
  const outgoing = nodes.flatMap(node => graph.outgoing.get(node.id) ?? []);
  const emitted = sites(outgoing.filter(edge => edge.kind === "emit"));
  if (nodes[0]!.kind === "event") {
    const emitters = sites(incoming.filter(edge => edge.kind === "emit"));
    const subscribers = sites(outgoing.filter(edge => edge.kind === "handler"));
    return [{ label: t("Emitters: {0}", emitters.length), edges: emitters }, { label: t("Subscribers: {0}", subscribers.length), edges: subscribers }];
  }
  const callers = sites(incoming.filter(edge => edge.synchronous));
  return [{ label: t("Callers: {0}", callers.length), edges: callers }, { label: t("Emitted events: {0}", emitted.length), edges: emitted }];
}

function depthLabel(nodes: GraphNode[]): string {
  const depths = nodes.map(node => node.depth).filter((depth): depth is number => Number.isInteger(depth));
  if (!depths.length) return t("Call depth: unknown");
  const depth = Math.max(...depths);
  return nodes.every(node => node.depthComplete) ? t("Call depth: {0}", depth) : t("Call depth: at least {0}", depth);
}
