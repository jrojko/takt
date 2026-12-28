import assert from "node:assert/strict";
import * as path from "node:path";
import * as vscode from "vscode";
import { activated, command, execute, folder } from "./helpers";
import { Projects } from "../../src/core/projects";
import { projectRows } from "../../src/core/views";

/** Only the folder of one project is open; its group lies above it and has another active project. */
export async function run(): Promise<void> {
  await activated();
  assert.equal(vscode.workspace.workspaceFile, undefined);
  const projects = new Projects();
  try {
    await projects.refresh();
    const target = projects.current();
    assert.ok(target?.kind === "mosaic");
    assert.equal(target.project.name, "K_E1_CAI");
    assert.equal(target.project.directory.toLowerCase(), folder().toLowerCase());
    assert.equal(target.group.activeProject!.name, "K_C1_MIX");
    assert.equal(path.basename(target.group.groupFile), "FolderGroup.mpr");
    const [row] = projectRows(projects);
    assert.match(row!.children!.find(item => item.label === "K_E1_CAI")!.description!, /active/);
  } finally { projects.dispose(); }

  const source = vscode.Uri.file(path.join(folder(), "Folder.takt"));
  await vscode.window.showTextDocument(source);
  await execute(command("showDependencyGraph"));
  const lenses = await execute<vscode.CodeLens[]>("vscode.executeCodeLensProvider", source);
  assert.ok(lenses.some(lens => lens.command?.title === "Show graph"));
}
