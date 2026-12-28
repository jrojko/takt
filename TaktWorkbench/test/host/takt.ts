import assert from "node:assert/strict";
import * as fs from "node:fs/promises";
import * as path from "node:path";
import * as vscode from "vscode";
import { activated, command, execute, folder, replaceAll, runTask, waitFor, waitForProblems } from "./helpers";

/** Takt projects without Mosaic and TaktAutomation. */
export async function run(): Promise<void> {
  await activated();
  const root = folder();
  const lexical = await vscode.workspace.openTextDocument(vscode.Uri.file(process.env.WORKBENCH_LEXICAL!));
  assert.equal(lexical.languageId, "takt");

  await fs.writeFile(path.join(root, "Other.takt"), "program Other { void Takt() {} }");
  await fs.writeFile(path.join(root, "Other.taktproj"), '{"sources":["Other.takt"]}');
  const sample = vscode.Uri.file(path.join(root, "TaktToggle", "TaktToggle", "TaktToggle.takt"));
  await vscode.window.showTextDocument(sample);
  await execute(command("showDependencyGraph"));
  const sampleLenses = await execute<vscode.CodeLens[]>("vscode.executeCodeLensProvider", sample);
  assert.ok(sampleLenses.some(lens => lens.command?.title === "Show graph"));
  await vscode.window.showTextDocument(sample);
  assert.equal(await runTask("check", "TaktToggle.taktproj", () => execute(command("check"))), 0);
  const output = path.join(root, "TaktToggle", "TaktToggle", "out");
  await assert.rejects(fs.stat(output), { code: "ENOENT" });

  const standalone = vscode.Uri.file(path.join(path.dirname(root), "Standalone.takt"));
  await fs.writeFile(standalone.fsPath, "program Main { void Takt() { invalid = 0; } }");
  await vscode.window.showTextDocument(standalone);
  assert.equal(await runTask("check", standalone.fsPath, () => execute(command("check"))), 1);
  await waitForProblems(standalone, items => items.length > 0);
  await new Promise(resolve => setTimeout(resolve, 1_500)); // the live analysis and the task both have reported by now
  await waitForProblems(standalone, items => items.length === 1);
  // a fix in the editor takes the message of the last check away, without a new check
  const standaloneEditor = await vscode.window.showTextDocument(standalone);
  await replaceAll(standaloneEditor, "program Main { void Takt() { } }");
  await waitForProblems(standalone, items => items.length === 0);
  await execute("workbench.action.files.revert");

  const regions = await vscode.workspace.openTextDocument({ language: "takt", content: "#region outer\n#region inner\nglobal int x;\n#endregion\n#endregion" });
  await vscode.window.showTextDocument(regions);
  const folds = await execute<vscode.FoldingRange[]>("vscode.executeFoldingRangeProvider", regions.uri);
  assert.deepEqual(folds.map(({ start, end }) => [start, end]), [[0, 4], [1, 3]]);

  // tasks.json can also translate a Takt project that belongs to a Mosaic project, without Mosaic
  const tasks = { version: "2.0.0", tasks: [{ type: "plc", action: "build", project: "TaktToggle.taktproj", label: "xPRO only" }] };
  await fs.mkdir(path.join(root, ".vscode"), { recursive: true });
  await fs.writeFile(path.join(root, ".vscode", "tasks.json"), JSON.stringify(tasks));
  await waitFor("tasks.json", async () => (await vscode.tasks.fetchTasks({ type: "plc" })).some(task => task.name === "xPRO only"));
  assert.equal(await runTask("build", "TaktToggle.taktproj"), 0);
  assert.deepEqual((await fs.readFile(path.join(output, "TaktToggle.files"), "utf8")).trim().split(/\r?\n/), ["TaktToggle.mos"]);
  assert.ok((await fs.stat(path.join(output, "TaktToggle.mos"))).size > 0);

  const nested = path.join(root, "Nested (test)");
  await fs.mkdir(nested);
  const project = "Nested (test)/Broken.taktproj";
  await fs.writeFile(path.join(root, project), '{"sources":["bad file.takt"]}');
  const source = vscode.Uri.file(path.join(nested, "bad file.takt"));
  await fs.writeFile(source.fsPath, "program Main { void Takt() { missing = 0; } }");
  await vscode.window.showTextDocument(vscode.Uri.file(path.join(root, project)));
  assert.equal(await runTask("check", project, () => execute(command("check"))), 1);
  const [error] = await waitForProblems(source, items => items.length > 0);
  assert.equal(error!.severity, vscode.DiagnosticSeverity.Error);
  assert.match(String(error!.code), /^TK\d+$/);
  assert.deepEqual([error!.range.start.line, error!.range.start.character], [0, 29]);

  await fs.writeFile(source.fsPath, "program Main { void Takt() {} }");
  assert.equal(await runTask("check", project), 0);
  await waitForProblems(source, items => items.length === 0);

  await fs.writeFile(source.fsPath, "program Main { void Takt() { Loop(); } void Loop() { Loop(); } }");
  assert.equal(await runTask("check", project), 1);
  const [recursion] = await waitForProblems(source, items => items.length === 1 && items[0]!.code === "TK4009");
  assert.equal(recursion!.relatedInformation!.length, 1);
  assert.equal(recursion!.relatedInformation![0]!.location.uri.fsPath, source.fsPath);
  assert.equal(recursion!.relatedInformation![0]!.location.range.start.character, 53);
  const document = await vscode.workspace.openTextDocument(source);
  const actions = await execute<vscode.CodeAction[]>("vscode.executeCodeActionProvider", source, recursion!.range, "quickfix");
  const action = actions.find(item => item.title === "Show synchronous cycle");
  assert.ok(action);
  const lenses = await execute<vscode.CodeLens[]>("vscode.executeCodeLensProvider", source);
  assert.ok(lenses.some(lens => lens.command?.title === "Show graph"));
  const at = new vscode.Position(0, 44);
  assert.equal(document.getText(new vscode.Range(at, at.translate(0, 4))), "Loop");
  const [item] = await execute<vscode.CallHierarchyItem[]>("vscode.prepareCallHierarchy", source, at);
  assert.equal(item!.name, "Loop");
  const [outgoing] = await execute<vscode.CallHierarchyOutgoingCall[]>("vscode.provideOutgoingCalls", item);
  assert.equal(outgoing!.to.name, "Loop");
  assert.equal(outgoing!.fromRanges[0]!.start.character, 53);
  const [definition] = await execute<vscode.Location[]>("vscode.executeDefinitionProvider", source, new vscode.Position(0, 53));
  assert.equal(definition!.range.start.character, 44);
  await execute(action.command!.command, ...action.command!.arguments!);
}
