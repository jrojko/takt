import assert from "node:assert/strict";
import * as fs from "node:fs/promises";
import * as path from "node:path";
import * as vscode from "vscode";
import { activated, command, execute, folder, position, problems, replaceAll, waitFor, waitForProblems } from "./helpers";

/** A Mosaic project on a computer without Takt and without TaktAutomation. */
export async function run(): Promise<void> {
  await activated();
  const project = path.join(folder(), "K_C1_MIX");
  const file = vscode.Uri.file(path.join(project, "lib.ST"));
  const document = await vscode.workspace.openTextDocument(file);
  const editor = await vscode.window.showTextDocument(document);
  await waitFor("the language of an .ST file in a Mosaic project", () => vscode.window.activeTextEditor!.document.languageId === "mosaic-st");

  const symbols = await waitFor("Outline", async () => (await execute<vscode.DocumentSymbol[]>("vscode.executeDocumentSymbolProvider", file))?.length ? execute<vscode.DocumentSymbol[]>("vscode.executeDocumentSymbolProvider", file) : undefined);
  assert.ok(symbols.some(symbol => symbol.kind === vscode.SymbolKind.Module), JSON.stringify(symbols.map(symbol => symbol.name)));

  // definitions, hover and completion across the sources of the project
  const text = "FUNCTION_BLOCK Pump\r\nVAR_INPUT\r\n  run : BOOL; // starts the pump\r\nEND_VAR\r\nEND_FUNCTION_BLOCK\r\n\r\nPROGRAM Test\r\nVAR\r\n  first : Pump;\r\nEND_VAR\r\n  first(run := true);\r\n  first.run := false;\r\nend_program\r\n";
  await replaceAll(editor, text);
  const current = vscode.window.activeTextEditor!.document;
  const [definition] = await execute<vscode.Location[]>("vscode.executeDefinitionProvider", file, position(current, "first.run", 7));
  assert.equal(definition!.range.start.line, 2);
  const [parameter] = await execute<vscode.Location[]>("vscode.executeDefinitionProvider", file, position(current, "run := true", 1));
  assert.equal(parameter!.range.start.line, 2);
  const hovers = await execute<vscode.Hover[]>("vscode.executeHoverProvider", file, position(current, "first.run", 7));
  assert.ok(JSON.stringify(hovers.map(hover => hover.contents.map(item => (item as vscode.MarkdownString).value))).includes("VAR_INPUT run : BOOL"));
  const members = await execute<vscode.CompletionList>("vscode.executeCompletionItemProvider", file, position(current, "first.run", 6));
  assert.deepEqual(members.items.filter(item => item.kind === vscode.CompletionItemKind.Variable).map(item => item.label), ["run"]);
  const names = (await execute<vscode.CompletionList>("vscode.executeCompletionItemProvider", file, position(current, "  first(", 2))).items.map(item => item.label);
  for (const name of ["first", "Pump", "END_IF"]) assert.ok(names.includes(name), name);
  await execute("editor.action.formatDocument");
  assert.equal(current.getText().replaceAll("\r", ""), text.replaceAll("\r", "").replace("true", "TRUE").replace("false", "FALSE").replace("end_program", "END_PROGRAM"));
  await execute("workbench.action.files.revert");

  // files that Mosaic would read wrong
  const lf = vscode.Uri.file(path.join(project, "unix.st"));
  await fs.writeFile(lf.fsPath, "PROGRAM Unix\nEND_PROGRAM\n");
  const unix = await vscode.workspace.openTextDocument(lf);
  await vscode.window.showTextDocument(unix);
  const [endings] = await waitForProblems(lf, items => items.length === 1);
  const [fix] = await execute<vscode.CodeAction[]>("vscode.executeCodeActionProvider", lf, endings!.range, "quickfix");
  await execute(fix!.command!.command, ...fix!.command!.arguments!);
  await waitForProblems(lf, items => items.length === 0);
  assert.ok(await unix.save());
  assert.ok((await fs.readFile(lf.fsPath, "latin1")).includes("\r\n"));

  const utf8 = vscode.Uri.file(path.join(project, "utf8.st"));
  await fs.writeFile(utf8.fsPath, "// \u010Derpadlo\r\nPROGRAM U\r\nEND_PROGRAM\r\n");
  await vscode.window.showTextDocument(await vscode.workspace.openTextDocument(utf8));
  const [encoding] = await waitForProblems(utf8, items => items.length === 1);
  const [mark] = await execute<vscode.CodeAction[]>("vscode.executeCodeActionProvider", utf8, encoding!.range, "quickfix");
  await execute(mark!.command!.command, ...mark!.command!.arguments!);
  assert.deepEqual([...(await fs.readFile(utf8.fsPath)).subarray(0, 3)], [0xEF, 0xBB, 0xBF]);
  await waitForProblems(utf8, items => items.length === 0);

  const ansi = vscode.Uri.file(path.join(project, "ansi.st"));
  await fs.writeFile(ansi.fsPath, Buffer.from([0x2F, 0x2F, 0x20, 0xE8, 0x9A, 0x0D, 0x0A])); // "// čš" in Windows-1250
  await vscode.window.showTextDocument(await vscode.workspace.openTextDocument(ansi));
  await waitFor("Windows-1250", () => vscode.window.activeTextEditor!.document.getText().startsWith("// \u010D\u0161"));
  assert.equal(vscode.window.activeTextEditor!.document.encoding, "windows1250");
  assert.equal(problems(ansi).length, 0);

  // Takt is not mentioned anywhere and nothing asks for its compiler
  const tasks = await vscode.tasks.fetchTasks({ type: "plc" });
  assert.deepEqual([...new Set(tasks.map(task => task.definition.action))], ["build"]);
  assert.equal(tasks.length, 3);
  await execute(command("projects.focus"));
  await execute(command("tools.focus"));
}
