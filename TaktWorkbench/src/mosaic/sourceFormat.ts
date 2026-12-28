import * as path from "node:path";
import { TextDecoder } from "node:util";
import * as vscode from "vscode";
import { errorText } from "../core/errors";
import { command, LANGUAGE_ST, LANGUAGE_XPRO } from "../core/ids";
import type { Projects } from "../core/projects";

const t = vscode.l10n.t;
const fixCommand = command("fixSourceFormat");
type Issue = "lineEndings" | "encoding";

/**
 * Keeps the sources of Mosaic projects readable for Mosaic. A project may mix files in Windows-1250 and in UTF-8 with
 * a byte order mark. Mosaic reads UTF-8 without the mark as Windows-1250 and an .st file with LF line endings as empty.
 */
export function registerSourceFormat(projects: Projects, output: vscode.OutputChannel): vscode.Disposable {
  const collection = vscode.languages.createDiagnosticCollection("mosaic-files");

  function languageOf(document: vscode.TextDocument): "st" | "mos" | undefined {
    if (document.uri.scheme !== "file" || !projects.mosaicOf(document.uri.fsPath).length) return undefined;
    const extension = path.extname(document.uri.fsPath).toLowerCase();
    return extension === ".st" ? "st" : extension === ".mos" || extension === ".mas" ? "mos" : undefined;
  }

  /** Other extensions may own .st files, so the language is set only in Mosaic projects. files.associations wins. */
  async function assignLanguage(document: vscode.TextDocument, language: "st" | "mos"): Promise<void> {
    const id = language === "st" ? LANGUAGE_ST : LANGUAGE_XPRO;
    if (document.languageId === id || document.languageId === LANGUAGE_ST || document.languageId === LANGUAGE_XPRO) return;
    const associations = vscode.workspace.getConfiguration("files", document.uri).get<Record<string, string>>("associations", {});
    const extension = path.extname(document.uri.fsPath).toLowerCase();
    if (Object.keys(associations).some(pattern => pattern.toLowerCase().endsWith(extension))) return;
    await vscode.languages.setTextDocumentLanguage(document, id);
  }

  /** Saving a Windows-1250 file that VS Code has read as UTF-8 would destroy its accented letters. */
  async function reopenWindows1250(document: vscode.TextDocument): Promise<boolean> {
    if (document.isDirty || document.encoding !== "utf8" || !document.getText().includes("\uFFFD")) return false;
    const bytes = await vscode.workspace.fs.readFile(document.uri);
    try { new TextDecoder("utf-8", { fatal: true }).decode(bytes); return false; } catch { /* not UTF-8 */ }
    await vscode.workspace.openTextDocument(document.uri, { encoding: "windows1250" });
    return true;
  }

  function check(document: vscode.TextDocument, language: "st" | "mos"): void {
    const problems: vscode.Diagnostic[] = [];
    const add = (issue: Issue, message: string) => {
      const diagnostic = new vscode.Diagnostic(document.lineAt(0).range, message, vscode.DiagnosticSeverity.Warning);
      diagnostic.source = "Mosaic";
      diagnostic.code = issue;
      problems.push(diagnostic);
    };
    if (language === "st" && document.eol === vscode.EndOfLine.LF && document.lineCount > 1) {
      add("lineEndings", t("The file has LF line endings. Mosaic compiles it as an empty file; it needs CRLF."));
    }
    if (document.encoding === "utf8" && /[^\x00-\x7F]/.test(document.getText())) {
      add("encoding", t("The file is in UTF-8 without a byte order mark. Mosaic reads its accented letters wrong."));
    }
    collection.set(document.uri, problems);
  }

  async function inspect(document: vscode.TextDocument): Promise<void> {
    const language = languageOf(document);
    if (!language) { collection.delete(document.uri); return; }
    try {
      if (await reopenWindows1250(document) || document.isClosed) return;
      await assignLanguage(document, language);
      if (!document.isClosed) check(document, language);
    } catch (error) { output.appendLine(`${document.uri.fsPath}: ${errorText(error)}`); }
  }
  const inspectAll = () => { for (const document of vscode.workspace.textDocuments) void inspect(document); };

  inspectAll();
  return vscode.Disposable.from(collection, projects.onDidChange(inspectAll), vscode.workspace.onDidOpenTextDocument(inspect), vscode.workspace.onDidSaveTextDocument(inspect),
    vscode.workspace.onDidChangeTextDocument(({ document }) => { const language = languageOf(document); if (language) check(document, language); }),
    vscode.workspace.onDidCloseTextDocument(document => collection.delete(document.uri)),
    vscode.commands.registerCommand(fixCommand, async (uri: vscode.Uri, issue: Issue) => {
      const document = await vscode.workspace.openTextDocument(uri);
      if (issue === "lineEndings") {
        await (await vscode.window.showTextDocument(document)).edit(edit => edit.setEndOfLine(vscode.EndOfLine.CRLF));
        return;
      }
      if (document.isDirty && !await document.save()) return;
      const bytes = await vscode.workspace.fs.readFile(uri);
      if (bytes[0] === 0xEF && bytes[1] === 0xBB && bytes[2] === 0xBF) return;
      await vscode.workspace.fs.writeFile(uri, Buffer.concat([Buffer.from([0xEF, 0xBB, 0xBF]), bytes]));
      await vscode.workspace.openTextDocument(uri, { encoding: "utf8bom" });
    }),
    vscode.languages.registerCodeActionsProvider([{ language: LANGUAGE_ST, scheme: "file" }, { language: LANGUAGE_XPRO, scheme: "file" }], {
      provideCodeActions: (document, _range, { diagnostics }) => diagnostics.filter(item => item.source === "Mosaic").flatMap(diagnostic => {
        const title = diagnostic.code === "lineEndings" ? t("Change line endings to CRLF")
          : diagnostic.code === "encoding" ? t("Save as UTF-8 with a byte order mark") : undefined;
        if (!title) return [];
        const action = new vscode.CodeAction(title, vscode.CodeActionKind.QuickFix);
        action.diagnostics = [diagnostic];
        action.isPreferred = true;
        action.command = { title, command: fixCommand, arguments: [document.uri, diagnostic.code] };
        return [action];
      }),
    }, { providedCodeActionKinds: [vscode.CodeActionKind.QuickFix] }));
}
