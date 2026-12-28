import { createHash, randomUUID } from "node:crypto";
import * as fs from "node:fs/promises";
import * as path from "node:path";
import * as vscode from "vscode";
import type { Diagnostics } from "../core/diagnostics";
import { errorText, UserError } from "../core/errors";
import { isInside, pathKey, samePath } from "../core/paths";
import { Problem, problemKey } from "../core/problems";
import { runTool } from "../core/process";
import type { TaktCompiler } from "./compiler";
import { Graph, GraphNode, GraphMessage, readGraph, Source } from "./graphData";
import { parseTaktLine } from "./messages";

const t = vscode.l10n.t;
const hash = (text: string) => createHash("sha256").update(text).digest("hex");
const isStructural = (file: string) => /\.(takt|taktproj|mcf)$/i.test(file);

/** The last analysis of one Takt project. `stale` means that the sources have changed since. */
export interface GraphState {
  readonly project: string;
  graph?: Graph;
  stale: boolean;
  running: boolean;
  problem?: string;
  revision: number;
  edits: number;
  configurationEdits: number;
}

export const caption = (node: GraphNode): string => node.instancePath && node.kind !== "instance" ? `${node.instancePath} · ${node.name}` : node.name;

/** Runs the Takt compiler over whole projects and keeps the dependency graph it writes. */
export class TaktProjects implements vscode.Disposable {
  readonly states = new Map<string, GraphState>();
  private readonly changed = new vscode.EventEmitter<void>();
  readonly onDidChange = this.changed.event;
  private readonly storage: string;
  private readonly owned: vscode.Disposable[];

  constructor(context: vscode.ExtensionContext, private readonly compiler: TaktCompiler, private readonly diagnostics: Diagnostics,
    private readonly output: vscode.OutputChannel) {
    this.storage = path.join(context.globalStorageUri.fsPath, "dependencies");
    const watcher = vscode.workspace.createFileSystemWatcher("**/*.{takt,taktproj,st,ST,mlb,json,xml,mcf,MCF}");
    this.owned = [this.changed, watcher,
      watcher.onDidCreate(uri => { if (isStructural(uri.fsPath)) this.invalidate(uri, true); }),
      watcher.onDidDelete(uri => this.invalidate(uri, isStructural(uri.fsPath))),
      watcher.onDidChange(uri => this.invalidate(uri, false, true)),
      vscode.workspace.onDidChangeTextDocument(({ document, contentChanges }) => { if (contentChanges.length) this.invalidate(document.uri); })];
  }

  dispose(): void { this.owned.forEach(item => item.dispose()); }

  state(project: string): GraphState {
    const key = pathKey(project);
    let state = this.states.get(key);
    if (!state) this.states.set(key, state = { project, revision: 0, edits: 0, configurationEdits: 0, stale: true, running: false });
    return state;
  }

  /** Checks or builds one project (.taktproj or a single .takt). Returns true without errors. */
  async run(action: "check" | "build", project: string, signal: AbortSignal, write: (line: string) => void): Promise<boolean> {
    const compiler = await this.compiler.find(project);
    if (!compiler) throw new UserError(t("The Takt compiler was not found."), "compilerPath");
    await saveSources(project);
    signal.throwIfAborted();
    const state = this.state(project);
    const revision = ++state.revision;
    const { configurationEdits } = state;
    state.running = true;
    this.changed.fire();
    await fs.mkdir(this.storage, { recursive: true });
    const file = path.join(this.storage, `${randomUUID()}.json`);
    const problems: Problem[] = [];
    const show = (line: string) => { this.output.appendLine(line); write(line); };
    show(action === "build" ? t("Building {0}", project) : t("Checking {0}", project));
    try {
      const code = await runTool(compiler.path, [action, project, "--absolute-diagnostics", "--dependency-graph", file], {
        cwd: path.dirname(project), signal, timeoutMs: 120_000,
        onLine: line => {
          show(line);
          const problem = parseTaktLine(line);
          if (problem) problems.push(problem);
        },
      });
      if (state.revision === revision) await this.finish(state, revision, configurationEdits, file, problems);
      return code === 0;
    } catch (error) {
      if (state.revision === revision) {
        state.stale = true;
        state.problem = signal.aborted ? t("The analysis was cancelled.") : errorText(error);
      }
      throw error;
    } finally {
      void fs.unlink(file).catch(() => {});
      if (state.revision === revision) state.running = false;
      this.publishGraphs();
    }
  }

  private async finish(state: GraphState, revision: number, configurationEdits: number, file: string, problems: Problem[]): Promise<void> {
    let sources = [...new Set(problems.map(item => item.file))];
    let reported = new Set<string>();
    try {
      const graph = readGraph(await fs.readFile(file, "utf8"), state.project);
      sources = graph.data.files.map(item => item.file);
      if (graph.data.analysis.status === "unavailable") throw new Error(t("The compiler could not analyze the sources."));
      const { edits } = state;
      const open = new Map(vscode.workspace.textDocuments.filter(document => document.uri.scheme === "file").map(document => [pathKey(document.uri.fsPath), document]));
      const matches = await Promise.all(graph.data.files.map(async snapshot => {
        const document = open.get(pathKey(snapshot.file));
        const text = document ? document.getText() : (await fs.readFile(snapshot.file, "utf8")).replace(/^\uFEFF/, "");
        return hash(text) === snapshot.sha256.toLowerCase();
      }));
      if (state.revision !== revision) return;
      state.graph = graph;
      state.stale = state.edits !== edits || state.configurationEdits !== configurationEdits || matches.includes(false);
      state.problem = state.stale ? t("The sources have changed since the analysis.") : undefined;
      // The graph gives these messages with related places and takes them back when the sources change.
      if (!state.stale) reported = new Set(graph.data.diagnostics.filter(item => item.source).map(item => key(toProblem(item, graph))));
    } catch (error) {
      if (state.revision !== revision) return;
      state.stale = true;
      state.problem = (error as NodeJS.ErrnoException).code === "ENOENT" ? t("The compiler did not write a dependency graph.") : errorText(error);
    }
    this.diagnostics.setRun(pathKey(state.project), problems.filter(item => !reported.has(key(item))), sources);
  }

  private publishGraphs(): void {
    for (const state of this.states.values()) {
      const graph = state.stale ? undefined : state.graph;
      this.diagnostics.setGraph(pathKey(state.project), graph?.data.diagnostics.filter(item => item.source).map(item => toProblem(item, graph)) ?? []);
    }
    this.changed.fire();
  }

  private invalidate(uri: vscode.Uri, structure = false, fromDisk = false): void {
    if (uri.scheme !== "file") return;
    const file = uri.fsPath;
    let affected = false;
    for (const state of this.states.values()) {
      const snapshot = state.graph?.data.files.find(source => samePath(source.file, file));
      const inProject = isInside(file, path.dirname(state.project));
      if (!samePath(file, state.project) && !snapshot && !state.graph?.data.configurationFiles?.some(source => samePath(source, file)) &&
          !(inProject && (structure || state.running && /\.takt$/i.test(file)))) continue;
      if (fromDisk && snapshot && !structure && !state.running) {
        // Saving an unchanged text must not throw the graph away.
        const revision = state.graph!.data.revision;
        void fs.readFile(file, "utf8").then(text => {
          if (state.graph?.data.revision === revision && hash(text.replace(/^\uFEFF/, "")) !== snapshot.sha256.toLowerCase()) this.invalidate(uri);
        }, () => this.invalidate(uri));
        continue;
      }
      state.edits++;
      if (structure || !/\.takt$/i.test(file)) state.configurationEdits++;
      if (!state.stale) affected = true;
      state.stale = true;
      state.problem = t("The sources have changed since the analysis.");
    }
    if (affected) this.publishGraphs();
  }
}

const key = (item: Problem) => pathKey(item.file) + problemKey(item);

function toProblem(message: GraphMessage, graph: Graph): Problem {
  const source = message.source!;
  return {
    ...position(source), severity: message.severity, code: message.code, message: message.message, source: "Takt",
    related: message.edgeIds.map(id => graph.edges.get(id)).filter(edge => edge?.source).map(edge => ({
      ...position(edge!.source!), message: `${caption(graph.nodes.get(edge!.from)!)} → ${edge!.kind} → ${caption(graph.nodes.get(edge!.to)!)}`,
    })),
  };
}

const position = ({ file, start, end }: Source) =>
  ({ file, line: start.line, character: start.character, endLine: end.line, endCharacter: end.character });

/** Saves the open sources of the project; the compiler reads files from the disk. */
async function saveSources(project: string): Promise<void> {
  const dirty = vscode.workspace.textDocuments.filter(document => document.isDirty && document.uri.scheme === "file" &&
    (samePath(document.uri.fsPath, project) || /\.(takt|taktproj|json)$/i.test(document.uri.fsPath) && isInside(document.uri.fsPath, path.dirname(project)) ||
      document.languageId === "takt"));
  for (const document of dirty) {
    if (!await document.save()) throw new UserError(t("{0} could not be saved.", path.basename(document.uri.fsPath)));
  }
}
