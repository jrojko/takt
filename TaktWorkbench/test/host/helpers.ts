import assert from "node:assert/strict";
import * as path from "node:path";
import * as vscode from "vscode";

export const extensionId = "takt-lang.takt-workbench";
export const command = (name: string) => `taktWorkbench.${name}`;
export const folder = () => vscode.workspace.workspaceFolders![0]!.uri.fsPath;

export async function waitFor<T>(what: string, read: () => T | Promise<T>, attempts = 200): Promise<NonNullable<T>> {
  for (let i = 0; i < attempts; i++) {
    const value = await read();
    if (value) return value as NonNullable<T>;
    await new Promise(resolve => setTimeout(resolve, 50));
  }
  assert.fail(`Timed out: ${what}`);
}

export async function activated(): Promise<vscode.Extension<unknown>> {
  const extension = vscode.extensions.getExtension(extensionId);
  assert.ok(extension);
  await waitFor("activation without a command", () => extension.isActive);
  return extension;
}

export const problems = (uri: vscode.Uri) => vscode.languages.getDiagnostics(uri);

export async function waitForProblems(uri: vscode.Uri, accept: (items: vscode.Diagnostic[]) => boolean): Promise<vscode.Diagnostic[]> {
  try { return (await waitFor("diagnostics", () => accept(problems(uri)) && [problems(uri)]))[0]!; }
  catch { assert.fail(`Unexpected diagnostics of ${path.basename(uri.fsPath)}: ${JSON.stringify(problems(uri))}`); }
}

/** Runs a task by a command or from the list of tasks and returns its exit code. */
export async function runTask(action: string, project: string, start?: () => Thenable<unknown>, timeout = 30_000): Promise<number | undefined> {
  const matches = (task: vscode.Task) => task.definition.type === "plc" && task.definition.action === action && String(task.definition.project).toLowerCase() === project.toLowerCase();
  let subscription: vscode.Disposable | undefined;
  let timer: NodeJS.Timeout | undefined;
  try {
    const finished = new Promise<number | undefined>((resolve, reject) => {
      timer = setTimeout(() => reject(new Error(`Task timed out: ${action} ${project}`)), timeout);
      subscription = vscode.tasks.onDidEndTaskProcess(event => { if (matches(event.execution.task)) resolve(event.exitCode); });
    });
    if (start) await start();
    else {
      const tasks = await vscode.tasks.fetchTasks({ type: "plc" });
      const task = tasks.find(matches);
      assert.ok(task, `No task ${action} ${project} among ${JSON.stringify(tasks.map(item => item.definition))}`);
      await vscode.tasks.executeTask(task);
    }
    return await finished;
  } finally { clearTimeout(timer); subscription?.dispose(); }
}

export async function replaceAll(editor: vscode.TextEditor, text: string): Promise<void> {
  const { document } = editor;
  assert.ok(await editor.edit(edit => edit.replace(new vscode.Range(new vscode.Position(0, 0), document.positionAt(document.getText().length)), text)));
}

export const position = (document: vscode.TextDocument, needle: string, offset = 0): vscode.Position => {
  const index = document.getText().indexOf(needle);
  assert.ok(index >= 0, needle);
  return document.positionAt(index + offset);
};
export const execute = <T = any>(name: string, ...args: unknown[]) => vscode.commands.executeCommand<T>(name, ...args);
