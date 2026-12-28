import * as vscode from "vscode";
import type { Diagnostics } from "../core/diagnostics";
import { LANGUAGE_TAKT } from "../core/ids";
import type { Problem } from "../core/problems";
import type { Projects } from "../core/projects";
import type { TaktCompiler } from "./compiler";
import type { Catalog } from "./exportAttributes";

export interface Declaration { filePath?: string; line?: number; column?: number; endLine?: number; endColumn?: number; iec?: boolean; }
export interface Member {
  name: string; kind: string; signature: string; documentation: string; availability?: string; targetNote?: string;
  parameters: Array<{ name: string; type: string }>; callable?: boolean; iec?: boolean; readOnly?: boolean; declaration?: Declaration;
}
export interface Use { start: number; end: number; member: Member; }
export interface UserTask extends Declaration { name: string; process?: string; }
/** The answer of `takt editor-members`. The extension has no list of members or attributes of its own. */
export interface EditorResult {
  analyzed?: boolean; receiverType?: string; members?: Member[]; symbols?: Use[]; uses?: Use[]; tasks?: UserTask[];
  processAttributes?: Array<{ name: string; process?: string; available?: boolean }>; export?: Catalog;
  diagnostics?: Array<{ start: number; end: number; severity: string; code: string; message: string }>;
}

/** The live analysis of open Takt files, shared by all language features. */
export class TaktAnalysis implements vscode.Disposable {
  private readonly changed = new vscode.EventEmitter<void>();
  readonly onDidChange = this.changed.event;
  /** Analyses of the current generation. A change of any source starts a new one, because files depend on each other. */
  private results = new WeakMap<vscode.TextDocument, { version: number; result: Promise<EditorResult | undefined> }>();
  private generation = 0;
  private timer?: NodeJS.Timeout;
  private disposed = false;
  private readonly owned: vscode.Disposable[];

  constructor(private readonly compiler: TaktCompiler, private readonly projects: Projects, private readonly diagnostics: Diagnostics) {
    const invalidate = () => { this.generation++; this.results = new WeakMap(); this.changed.fire(); this.schedule(); };
    const isTakt = (document: vscode.TextDocument) => { if (document.languageId === LANGUAGE_TAKT) invalidate(); };
    // Closed sources have no document events, and a project may use files of another workspace folder.
    const watcher = vscode.workspace.createFileSystemWatcher("**/*.{takt,contract.json}");
    this.owned = [this.changed, watcher, watcher.onDidCreate(invalidate), watcher.onDidChange(invalidate), watcher.onDidDelete(invalidate),
      compiler.onDidChange(() => { diagnostics.clearLive(); invalidate(); }),
      vscode.workspace.onDidChangeTextDocument(({ document, contentChanges }) => { if (contentChanges.length) isTakt(document); }),
      vscode.workspace.onDidOpenTextDocument(isTakt), vscode.workspace.onDidCloseTextDocument(isTakt)];
    this.schedule();
  }

  dispose(): void {
    this.disposed = true;
    clearTimeout(this.timer);
    this.owned.forEach(item => item.dispose());
  }

  /** The analysis of the current text. A change of another source meanwhile only repeats it. */
  async of(document: vscode.TextDocument): Promise<EditorResult | undefined> {
    const { version } = document;
    for (;;) {
      let known = this.results.get(document);
      if (known?.version !== version) this.results.set(document, known = { version, result: this.query(document, undefined, "scope") });
      const result = await known.result;
      if (this.disposed || document.isClosed || document.version !== version) return undefined;
      if (this.results.get(document) === known) return result;
    }
  }

  /** Asks about one place of the text. Undefined when the text has changed meanwhile. */
  async query(document: vscode.TextDocument, offset: number | undefined, mode?: "scope", token?: vscode.CancellationToken): Promise<EditorResult | undefined> {
    const { version } = document;
    const file = document.uri.scheme === "file" ? document.uri.fsPath : undefined;
    const abort = new AbortController();
    const subscription = token?.onCancellationRequested(() => abort.abort());
    try {
      const overlays = vscode.workspace.textDocuments.filter(item => item !== document && item.languageId === LANGUAGE_TAKT && item.uri.scheme === "file")
        .map(item => ({ filePath: item.uri.fsPath, text: item.getText() }));
      const input = { filePath: file ?? null, text: document.getText(), projects: file ? this.projects.taktProjects : [], offset, ...(mode ? { mode } : {}), overlays };
      const result = await this.compiler.query<EditorResult>("editor-members", file, input, abort.signal, 15_000);
      return document.version === version ? result : undefined;
    } finally { subscription?.dispose(); }
  }

  private schedule(): void {
    clearTimeout(this.timer);
    this.timer = setTimeout(() => {
      const documents = vscode.workspace.textDocuments.filter(document => document.languageId === LANGUAGE_TAKT && document.uri.scheme === "file");
      const { generation } = this;
      const worker = async () => {
        for (let document = documents.pop(); document && !this.disposed && this.generation === generation; document = documents.pop()) {
          const { version } = document;
          const result = await this.of(document);
          if (!result || this.disposed || this.generation !== generation || document.version !== version || document.isClosed) continue;
          this.diagnostics.setLive(document.uri.fsPath, (result.diagnostics ?? []).map(item => toProblem(document, item)));
        }
      };
      for (let i = Math.min(4, documents.length); i > 0; i--) void worker();
    }, 350);
  }
}

function toProblem(document: vscode.TextDocument, item: NonNullable<EditorResult["diagnostics"]>[number]): Problem {
  const start = document.positionAt(item.start);
  const end = document.positionAt(item.end);
  return {
    file: document.uri.fsPath, line: start.line, character: start.character, endLine: end.line, endCharacter: end.character,
    severity: item.severity === "warning" ? "warning" : item.severity.startsWith("info") ? "info" : "error",
    code: item.code, message: item.message, source: "Takt",
  };
}
