import assert from "node:assert/strict";
import * as path from "node:path";
import * as vscode from "vscode";
import { activated, command, execute, runTask, waitFor } from "./helpers";
import { Projects } from "../../src/core/projects";
import { projectRows } from "../../src/core/views";

/** One workspace with a plain Mosaic group, a Takt project in Mosaic and a Takt project alone. */
export async function run(): Promise<void> {
  await activated();
  const [mosaic, takt, alone] = vscode.workspace.workspaceFolders!.map(item => item.uri.fsPath);
  const projects = new Projects();
  try {
    await projects.refresh();
    const rows = projectRows(projects);
    assert.deepEqual(rows.map(row => row.label).sort(), ["Alone.taktproj", "K_group.mpr", "TaktToggle.mpr"], "a Takt project of a Mosaic project is not listed twice");
    const active = rows.find(row => row.label === "K_group.mpr")!.children!.find(row => row.label === "K_C1_MIX")!;
    assert.ok(active.children!.find(row => row.label === "Sources")!.children!.some(row => row.label === "lib.ST"));

    const current = async (file: string) => {
      await vscode.window.showTextDocument(vscode.Uri.file(file));
      const target = await waitFor("target", () => projects.current());
      return target.kind === "mosaic" ? target.project.name : path.basename(target.file);
    };
    assert.equal(await current(path.join(mosaic!, "K_C1_MIX", "lib.ST")), "K_C1_MIX");
    assert.equal(await current(path.join(takt!, "TaktToggle", "TaktToggle", "Toggle.takt")), "TaktToggle");
    assert.equal(await current(path.join(alone!, "Alone.takt")), "Alone.taktproj");
  } finally { projects.dispose(); }

  const tasks = (await vscode.tasks.fetchTasks({ type: "plc" })).map(task => `${task.definition.action} ${path.posix.basename(task.definition.project).toLowerCase()}`).sort();
  assert.deepEqual(tasks.filter(name => !name.includes("k_")), ["build alone.taktproj", "build takttoggle.plc", "check alone.taktproj", "check takttoggle.plc"]);
  await vscode.window.showTextDocument(vscode.Uri.file(path.join(alone!, "Alone.takt")));
  assert.equal(await runTask("build", "Alone.taktproj", () => execute(command("build"))), 0);
  await vscode.window.showTextDocument(vscode.Uri.file(path.join(takt!, "TaktToggle", "TaktToggle", "Toggle.takt")));
  assert.equal(await runTask("check", "TaktToggle.taktproj", () => execute(command("check"))), 0);
}
