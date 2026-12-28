import * as vscode from "vscode";
import { LANGUAGE_TAKT } from "../core/ids";
import type { Projects } from "../core/projects";
import type { TaktCompiler } from "./compiler";

/** Dims the branches of #if that the compiler skips. */
export function registerInactiveBranches(compiler: TaktCompiler, projects: Projects): vscode.Disposable {
  const decoration = vscode.window.createTextEditorDecorationType({ opacity: "0.55", rangeBehavior: vscode.DecorationRangeBehavior.ClosedClosed });
  let timer: NodeJS.Timeout | undefined;
  let pending: AbortController | undefined;

  async function refresh(editors: readonly vscode.TextEditor[], signal: AbortSignal): Promise<void> {
    const documents = new Set(editors.map(editor => editor.document));
    await Promise.all([...documents].map(async document => {
      const views = editors.filter(editor => editor.document === document);
      const text = document.getText();
      const version = document.version;
      const filePath = document.uri.scheme === "file" ? document.uri.fsPath : undefined;
      let ranges: vscode.Range[] = [];
      if (text.includes("#") && (filePath || document.isUntitled)) {
        const input = { filePath: filePath ?? null, text, projects: filePath ? projects.taktProjects : [] };
        const result = await compiler.query<Array<{ start: number; end: number }>>("editor-inactive", filePath, input, signal);
        if (Array.isArray(result) && document.version === version) {
          ranges = result.map(({ start, end }) => new vscode.Range(document.positionAt(start), document.positionAt(end)));
        }
      }
      if (signal.aborted || document.version !== version || document.isClosed) return;
      for (const editor of views) editor.setDecorations(decoration, ranges);
    }));
  }

  function schedule(): void {
    clearTimeout(timer);
    pending?.abort();
    const editors = vscode.window.visibleTextEditors.filter(editor => editor.document.languageId === LANGUAGE_TAKT);
    if (!editors.length) return;
    const { signal } = pending = new AbortController();
    timer = setTimeout(() => void refresh(editors, signal), 250);
  }

  schedule();
  return vscode.Disposable.from(decoration, compiler.onDidChange(schedule), vscode.window.onDidChangeVisibleTextEditors(schedule),
    vscode.workspace.onDidChangeTextDocument(({ document, contentChanges }) => {
      if (contentChanges.length && vscode.window.visibleTextEditors.some(editor => editor.document === document && document.languageId === LANGUAGE_TAKT)) schedule();
    }), { dispose() { clearTimeout(timer); pending?.abort(); } });
}
