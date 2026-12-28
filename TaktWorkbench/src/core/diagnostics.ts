import * as vscode from "vscode";
import { Problem, ProblemStore } from "./problems";

const severities = {
  error: vscode.DiagnosticSeverity.Error, warning: vscode.DiagnosticSeverity.Warning, info: vscode.DiagnosticSeverity.Information,
};

/** Shows the ProblemStore in VS Code. No other module of the extension publishes compiler messages. */
export class Diagnostics implements vscode.Disposable {
  private readonly collection = vscode.languages.createDiagnosticCollection("plc");
  private readonly store = new ProblemStore();
  private readonly owned: vscode.Disposable[];

  constructor() {
    const file = (document: vscode.TextDocument) => document.uri.scheme === "file" ? document.uri.fsPath : undefined;
    this.owned = [
      this.collection,
      vscode.workspace.onDidChangeTextDocument(({ document, contentChanges }) => {
        const name = file(document);
        if (!name || !contentChanges.length) return;
        this.store.edit(name, contentChanges.map(({ range, text }) => ({
          startLine: range.start.line, startCharacter: range.start.character,
          endLine: range.end.line, endCharacter: range.end.character, text,
        })));
        this.publish();
      }),
      vscode.workspace.onDidSaveTextDocument(document => {
        const name = file(document);
        if (name) { this.store.saved(name); this.publish(); }
      }),
      vscode.workspace.onDidCloseTextDocument(document => {
        const name = file(document);
        if (name) { this.store.closed(name); this.publish(); }
      }),
    ];
  }

  dispose(): void { this.owned.forEach(item => item.dispose()); }

  setRun(owner: string, problems: readonly Problem[], takt?: Iterable<string>): void { this.store.setRun(owner, problems, takt); this.publish(); }
  setGraph(owner: string, problems: readonly Problem[]): void { this.store.setGraph(owner, problems); this.publish(); }
  setLive(file: string, problems: readonly Problem[]): void { this.store.setLive(file, problems); this.publish(); }
  clearLive(): void { this.store.clearLive(); this.publish(); }

  private readonly shown = new Map<string, { uri: vscode.Uri; content: string }>();

  private publish(): void {
    const visible = this.store.visible();
    for (const [key, { uri }] of this.shown) {
      if (visible.has(key)) continue;
      this.collection.delete(uri);
      this.shown.delete(key);
    }
    for (const [key, { file, problems }] of visible) {
      const content = JSON.stringify(problems);
      const previous = this.shown.get(key);
      if (previous?.content === content) continue; // typing must not flicker the list
      const uri = previous?.uri ?? vscode.Uri.file(file);
      this.shown.set(key, { uri, content });
      this.collection.set(uri, problems.map(toDiagnostic));
    }
  }
}

function toDiagnostic(item: Problem): vscode.Diagnostic {
  const range = new vscode.Range(item.line, item.character, item.endLine ?? item.line, item.endCharacter ?? item.character + 1);
  const diagnostic = new vscode.Diagnostic(range, item.message, severities[item.severity]);
  diagnostic.source = item.source;
  diagnostic.code = item.code;
  diagnostic.relatedInformation = item.related?.map(place => new vscode.DiagnosticRelatedInformation(
    new vscode.Location(vscode.Uri.file(place.file), new vscode.Range(place.line, place.character, place.endLine, place.endCharacter)), place.message));
  return diagnostic;
}
