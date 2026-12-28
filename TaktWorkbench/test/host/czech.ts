import assert from "node:assert/strict";
import * as path from "node:path";
import * as vscode from "vscode";
import { activated, folder, waitForProblems } from "./helpers";
import * as fs from "node:fs/promises";

export async function run(): Promise<void> {
  const extension = await activated();
  assert.equal(vscode.env.language, "cs");
  const { commands } = extension.packageJSON.contributes;
  assert.ok(commands.some((item: { title: unknown }) => JSON.stringify(item.title).includes("Sestavit")), JSON.stringify(commands[5]));
  const file = vscode.Uri.file(path.join(folder(), "K_C1_MIX", "unix.st"));
  await fs.writeFile(file.fsPath, "PROGRAM Unix\nEND_PROGRAM\n");
  await vscode.window.showTextDocument(await vscode.workspace.openTextDocument(file));
  const [problem] = await waitForProblems(file, items => items.length === 1);
  assert.match(problem!.message, /Soubor má konce řádků LF/);
  assert.ok((await vscode.tasks.fetchTasks({ type: "plc" })).some(task => task.name.startsWith("Sestavit ")));
}
