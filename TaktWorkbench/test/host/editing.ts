import assert from "node:assert/strict";
import * as fs from "node:fs/promises";
import * as path from "node:path";
import * as vscode from "vscode";
import { activated, execute, folder, position, replaceAll, waitForProblems } from "./helpers";

/** Language features over the unsaved text of two files. */
export async function run(): Promise<void> {
  await activated();
  const root = folder();
  const project = "Editing.taktproj";
  const source = vscode.Uri.file(path.join(root, "Main.takt"));
  await fs.writeFile(source.fsPath, "program Main { void Takt() {} }");
  const document = await vscode.workspace.openTextDocument(source);
  const supportUri = vscode.Uri.file(path.join(root, "Types.takt"));
  await fs.writeFile(supportUri.fsPath, "type Device { int OldLevel; }");
  await fs.writeFile(path.join(root, project), '{"sources":["Main.takt","Types.takt"]}');
  const support = await vscode.workspace.openTextDocument(supportUri);
  await replaceAll(await vscode.window.showTextDocument(support), "type Device { int Level; void Set(int value, bool enabled) {} }");
  assert.ok(support.isDirty);
  const valid = "program Main {\n    Device device;\n    void Takt() {\n        int requested = device.Level;\n        device.Set(requested, true);\n    }\n    void Apply(int level) {}\n}";
  const editor = await vscode.window.showTextDocument(document);
  await replaceAll(editor, valid);
  await waitForProblems(source, items => items.length === 0);

  const complete = async (place: vscode.Position) => (await execute<vscode.CompletionList>("vscode.executeCompletionItemProvider", source, place)).items.map(candidate => candidate.label);
  const members = await complete(position(document, "device.Level", "device.".length));
  assert.ok(members.includes("Level") && members.includes("Set") && !members.includes("OldLevel"), JSON.stringify(members));
  assert.ok((await complete(position(document, "requested,"))).includes("requested"));
  const field = position(document, "device.Level", "device.L".length);
  const fields = await execute<vscode.Location[]>("vscode.executeDefinitionProvider", source, field);
  assert.ok(fields.some(location => location.uri.fsPath === supportUri.fsPath && location.range.start.character === support.getText().indexOf("Level")));
  const hovers = await execute<vscode.Hover[]>("vscode.executeHoverProvider", source, field);
  assert.ok(hovers.some(hover => hover.contents.some(content => (content as vscode.MarkdownString).value.includes("int Level"))));
  const signature = await execute<vscode.SignatureHelp>("vscode.executeSignatureHelpProvider", source, position(document, "true"));
  assert.ok(signature.signatures.some(candidate => candidate.label.includes("Set(int value, bool enabled)")));
  assert.equal(signature.activeParameter, 1);
  await replaceAll(editor, valid.replace("device.Set(requested, true);", "Apply("));
  const incomplete = await execute<vscode.SignatureHelp>("vscode.executeSignatureHelpProvider", source, position(document, "Apply(", "Apply(".length));
  assert.ok(incomplete.signatures.some(candidate => candidate.label.includes("Apply(int level)")));

  await replaceAll(editor, valid.replace("device.Level", "device.Unknown"));
  await waitForProblems(source, items => items.some(candidate => candidate.message.includes("Unknown") && candidate.range.start.line === 3));

  const trailing = valid.replace("device.Set(requested, true);", "device.Set(enabled: true, value: requested, // trailing argument comma\n        );")
    .replace("void Apply(int level)", "[Cycle, // trailing attribute comma\n    ] void Extra() {}\n    void Apply(int level,)");
  await replaceAll(editor, trailing.replace("value: requested,", "value: requested,,"));
  await waitForProblems(source, items => items.some(candidate => candidate.code === "TK0001"));
  await replaceAll(editor, trailing);
  await waitForProblems(source, items => items.length === 0);
  const named = await execute<vscode.SignatureHelp>("vscode.executeSignatureHelpProvider", source, position(document, "requested, //", "requested,".length));
  assert.deepEqual(named.signatures[0]!.parameters.map(parameter => parameter.label), ["int value", "bool enabled"]);
  assert.equal(named.activeParameter, 0);
  assert.ok((await complete(position(document, "] void Extra"))).includes("WarmRestart"));
}
