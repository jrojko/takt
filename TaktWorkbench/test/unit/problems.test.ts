import assert from "node:assert/strict";
import * as path from "node:path";
import { test } from "node:test";
import { Problem, ProblemStore } from "../../src/core/problems";

const file = path.resolve("Main.takt");
const other = path.resolve("Other.takt");
const problem = (change: Partial<Problem> = {}): Problem =>
  ({ file, line: 4, character: 2, severity: "error", code: "TK1002", message: "unknown name", source: "Takt", ...change });
const shown = (store: ProblemStore) => [...store.visible().values()].flatMap(entry => entry.problems.map(item => `${path.basename(item.file)}:${item.line}:${item.code}`));
const insertLine = (line: number) => ({ startLine: line, startCharacter: 0, endLine: line, endCharacter: 0, text: "new\n" });
const type = (line: number) => ({ startLine: line, startCharacter: 3, endLine: line, endCharacter: 3, text: "x" });

test("one error from a build, a check, the graph and the live analysis is one message", () => {
  const store = new ProblemStore();
  store.setLive(file, [problem({ endLine: 4, endCharacter: 9 })]);
  store.setRun("mosaic", [problem()]);
  store.setRun("takt", [problem()]);
  store.setGraph("graph", [problem({ related: [] })]);
  assert.deepEqual(shown(store), ["Main.takt:4:TK1002"]);
});

test("Windows paths in another letter case are the same file", { skip: process.platform !== "win32" && "Windows only" }, () => {
  const store = new ProblemStore();
  store.setLive(file, [problem()]);
  store.setRun("mosaic", [problem({ file: file.toUpperCase() })]);
  assert.equal(shown(store).length, 1);
});

test("an error of the last build ends when the live analysis stops reporting it", () => {
  const store = new ProblemStore();
  store.setRun("mosaic", [problem()]);
  store.setLive(file, [problem()]);
  store.edit(file, [type(1)]);
  store.setLive(file, []);
  assert.deepEqual(shown(store), []);
  store.setLive(file, [problem()]);
  assert.equal(shown(store).length, 1, "it comes back with the mistake");
});

test("an error only a build can find stays until its line is edited and follows the lines above it", () => {
  const store = new ProblemStore();
  store.setRun("mosaic", [problem({ code: "ST:1" })]);
  store.setLive(file, []);
  store.edit(file, [insertLine(0), type(0)]);
  assert.deepEqual(shown(store), ["Main.takt:5:ST:1"]);
  store.edit(file, [insertLine(5)]);
  assert.deepEqual(shown(store), ["Main.takt:6:ST:1"], "a line inserted just above");
  store.edit(file, [type(7)]);
  assert.equal(shown(store).length, 1, "an edit below");
  store.edit(file, [type(6)]);
  assert.deepEqual(shown(store), []);
});

test("closing without saving returns the message of the file on the disk; saving drops it", () => {
  const closed = new ProblemStore();
  closed.setRun("mosaic", [problem({ code: "ST:1" })]);
  closed.edit(file, [insertLine(0)]);
  closed.edit(file, [type(5)]);
  closed.closed(file);
  assert.deepEqual(shown(closed), ["Main.takt:4:ST:1"]);
  const saved = new ProblemStore();
  saved.setRun("mosaic", [problem({ code: "ST:1" })]);
  saved.edit(file, [type(4)]);
  saved.saved(file);
  saved.closed(file);
  assert.deepEqual(shown(saved), []);
});

test("a closed file shows the last run and a newer Takt run replaces older Takt messages of its files", () => {
  const store = new ProblemStore();
  store.setRun("mosaic", [problem({ file: other }), problem({ file: other, line: 9, code: "ST:1" }), problem()]);
  store.setRun("takt", [], [other]);
  assert.deepEqual(shown(store).sort(), ["Main.takt:4:TK1002", "Other.takt:9:ST:1"]);
  store.setRun("mosaic", []);
  assert.deepEqual(shown(store), []);
});

test("messages of two projects do not replace each other", () => {
  const store = new ProblemStore();
  store.setRun("a", [problem()]);
  store.setRun("b", [problem({ file: other })]);
  store.setRun("a", []);
  assert.deepEqual(shown(store), ["Other.takt:4:TK1002"]);
});
