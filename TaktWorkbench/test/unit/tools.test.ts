import assert from "node:assert/strict";
import { mkdirSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import * as path from "node:path";
import { test, TestContext } from "node:test";
import { chooseMosaic, findMosaicInstallations } from "../../src/core/tools";

function folder(t: TestContext): string {
  const root = mkdtempSync(path.join(tmpdir(), "workbench-tools-"));
  t.after(() => rmSync(root, { recursive: true, force: true }));
  return root;
}
function install(root: string, name: string, automation?: string): string {
  const directory = path.join(root, name, "Application");
  mkdirSync(directory, { recursive: true });
  writeFileSync(path.join(directory, "Mosaic.exe"), "");
  writeFileSync(path.join(directory, "MosaicL.exe"), "");
  if (automation) writeFileSync(path.join(directory, "TaktBridge.json"), JSON.stringify({ hostPath: automation }));
  return directory;
}
const none = { mosaic: "", automation: "" };

test("the newest installation with TaktBridge wins and gives TaktAutomation", async t => {
  const root = folder(t);
  const automation = path.join(root, "TaktAutomation.exe");
  writeFileSync(automation, "");
  const older = install(root, "Mosaic 2025.1", automation);
  const newer = install(root, "Mosaic 2026.1");
  install(root, "Mosaic 2024.10");
  assert.deepEqual((await findMosaicInstallations(root)).map(item => item.directory)[0], newer);
  const found = await chooseMosaic(none, root, "");
  assert.deepEqual(found, { mosaic: { path: older, origin: "installation" }, automation: { path: automation, origin: "installation" }, compiler: path.join(older, "MosaicL.exe") });
});

test("settings win over the installation, PATH is the last", async t => {
  const root = folder(t);
  const newest = install(root, "Mosaic 2026.1");
  const bin = path.join(root, "bin");
  mkdirSync(bin);
  writeFileSync(path.join(bin, "TaktAutomation.exe"), "");
  const found = await chooseMosaic(none, root, `relative${path.delimiter}"${bin}"`);
  assert.deepEqual(found.mosaic, { path: newest, origin: "installation" });
  assert.deepEqual(found.automation, { path: path.join(bin, "TaktAutomation.exe"), origin: "path" });
  const set = await chooseMosaic({ mosaic: path.join(root, "typo"), automation: "C:\\typo.exe" }, root, bin);
  assert.deepEqual([set.mosaic?.origin, set.automation], ["setting", { path: "C:\\typo.exe", origin: "setting" }], "a wrong setting is not replaced silently");
});

test("a computer without Mosaic has no tools and no error", async t => {
  assert.deepEqual(await chooseMosaic(none, path.join(folder(t), "missing"), undefined), { mosaic: undefined, automation: undefined, compiler: undefined });
});
