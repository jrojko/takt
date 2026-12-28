import assert from "node:assert/strict";
import { readdirSync } from "node:fs";
import * as path from "node:path";
import { test } from "node:test";
import * as ts from "typescript";
import { read, root } from "./helpers";
import * as ids from "../../src/core/ids";

const manifest = JSON.parse(read("package.json"));
const { contributes } = manifest;
const sources = (readdirSync(path.join(root, "src"), { recursive: true }) as string[]).filter(file => file.endsWith(".ts")).map(file => path.join("src", file));

test("the manifest uses the names from src/core/ids.ts", () => {
  const owned = [...contributes.commands.map((item: any) => item.command), ...Object.keys(contributes.configuration.properties),
    ...contributes.views[ids.PREFIX].map((item: any) => item.id)];
  for (const name of owned) assert.ok(name.startsWith(`${ids.PREFIX}.`), name);
  assert.deepEqual(contributes.views[ids.PREFIX].map((item: any) => item.id), [ids.VIEW_PROJECTS, ids.VIEW_TOOLS]);
  assert.deepEqual(Object.keys(contributes.configuration.properties).sort(), Object.values(ids.setting).map(name => `${ids.PREFIX}.${name}`).sort());
  assert.deepEqual(contributes.languages.map((item: any) => item.id), [ids.LANGUAGE_TAKT, ids.LANGUAGE_ST, ids.LANGUAGE_XPRO]);
  assert.equal(contributes.taskDefinitions[0].type, ids.TASK_TYPE);
  assert.ok(contributes.commands.every((item: any) => item.category === ids.CATEGORY));
  const known = new Set(contributes.commands.map((item: any) => item.command));
  for (const items of Object.values<any[]>(contributes.menus)) for (const item of items) assert.ok(known.has(item.command), item.command);
  for (const [name] of JSON.stringify(manifest).matchAll(/taktWorkbench/g)) assert.equal(name, ids.PREFIX);
});

test("every command of the manifest is registered", () => {
  const text = sources.map(read).join("\n");
  for (const { command } of contributes.commands) {
    const name = command.slice(ids.PREFIX.length + 1);
    assert.match(text, new RegExp(`(register|command)\\("${name}"`), name);
  }
});

test(".st files are not claimed for every folder", () => {
  assert.deepEqual(contributes.languages.map((item: any) => item.extensions ?? []), [[".takt"], [], []]);
});

test("the manifest has English and Czech texts for every key", () => {
  const english = JSON.parse(read("package.nls.json"));
  const czech = JSON.parse(read("package.nls.cs.json"));
  const used = new Set([...JSON.stringify(manifest).matchAll(/"%([\w.]+)%"/g)].map(match => match[1]!));
  assert.deepEqual(Object.keys(english).sort(), [...used].sort());
  assert.deepEqual(Object.keys(czech).sort(), [...used].sort());
});

test("every text of the interface has a Czech translation with the same placeholders and none is left over", () => {
  const czech: Record<string, string> = JSON.parse(read("l10n/bundle.l10n.cs.json"));
  const used = new Set<string>();
  for (const file of sources) {
    const visit = (node: ts.Node): void => {
      if (ts.isCallExpression(node) && /^(t|vscode\.l10n\.t)$/.test(node.expression.getText())) {
        const [message] = node.arguments;
        assert.ok(message && ts.isStringLiteralLike(message), `${file}: ${node.getText()}`);
        used.add(message.text);
      }
      ts.forEachChild(node, visit);
    };
    visit(ts.createSourceFile(file, read(file), ts.ScriptTarget.Latest, true));
  }
  assert.deepEqual([...used].filter(message => !czech[message]), []);
  assert.deepEqual(Object.keys(czech).filter(message => !used.has(message)), []);
  const placeholders = (text: string) => [...new Set(text.match(/\{\d+\}/g) ?? [])].sort();
  for (const [message, translation] of Object.entries(czech)) assert.deepEqual(placeholders(translation), placeholders(message), message);
});
