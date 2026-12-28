import assert from "node:assert/strict";
import { cpSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import * as path from "node:path";
import { test } from "node:test";
import { fixtures, repository } from "./helpers";
import { formatMessage, parseMosaicL, toProblems } from "../../src/mosaic/messages";
import { Control, controlPlc, requireUploadable, Upload, uploadToPlc } from "../../src/mosaic/plc";
import { ancestorGroupFiles, loadMosaicGroup, projectsInFolder } from "../../src/mosaic/project";
import { isOlder, matchesTarget, runningOperation } from "../../src/mosaic/session";
import { controlSimulator, runInSimulator } from "../../src/mosaic/simulator";
import { AutomationError } from "../../src/mosaic/automation";

const examples = path.join(repository, "examples");
const same = (a: string, b: string) => assert.equal(path.resolve(a).toLowerCase(), path.resolve(b).toLowerCase());

test("loads real group layout, active CPU, sources and libraries", async () => {
  const model = await loadMosaicGroup(path.join(fixtures, "K_group.mpr"));
  assert.deepEqual(model.projects.map(project => project.name), ["K_D2_TON", "K_E1_CAI", "K_C1_MIX"]);
  const active = model.activeProject!;
  assert.deepEqual([active.name, active.cpu?.family, active.plcType?.name], ["K_C1_MIX", "K", "FOXTROT"]);
  assert.equal(active.files.find(file => file.path === "lib.ST")?.kind, "source");
  assert.equal(active.files.find(file => file.path === "Sysgen/HWConfig.ST")?.generated, true);
  assert.equal(active.libraries[0]?.path, "LocalLib/StdLib_V23_20261021.mlb");
  assert.deepEqual([active.usesTakt, active.takt, active.hasHooks], [false, undefined, false]);
});

test("accepts Windows separators and UTF-8 BOM text", async () => {
  const model = await loadMosaicGroup(path.join(fixtures, "K_group_bom.mpr"));
  assert.equal(model.activeProject?.name, "K_C1_MIX");
  assert.ok(model.activeProject?.files.some(file => file.path === "lib.ST"));
});

test("matches a directly opened project folder to its parent group and prefers that controller", async () => {
  const folder = path.join(fixtures, "K_E1_CAI");
  const model = await loadMosaicGroup(path.join(fixtures, "K_group.mpr"));
  assert.deepEqual(projectsInFolder(model, folder).map(project => project.name), ["K_E1_CAI"]);
  assert.deepEqual(projectsInFolder(model, fixtures), []);
});

test("loads the CP1001Projects group two levels above its project folder", async () => {
  const folder = path.join(examples, "CP1001Projects", "Project1Takt");
  const group = path.join(examples, "CP1001Projects.mpr");
  assert.ok((await ancestorGroupFiles(folder)).some(file => path.resolve(file) === path.resolve(group)));
  const model = await loadMosaicGroup(group);
  assert.deepEqual(projectsInFolder(model, folder).map(project => project.name), ["Project1Takt"]);
  assert.ok(model.projects.every(project => project.cpu?.family === "L"));
});

test("the hook of a project gives its Takt project and compiler", async () => {
  const project = (await loadMosaicGroup(path.join(examples, "vscode", "TaktToggle", "TaktToggle.mpr"))).activeProject!;
  assert.deepEqual([project.name, project.target.kind, project.warnings], ["TaktToggle", "simulator", []]);
  assert.deepEqual(project.files.filter(file => file.kind === "source" && file.language === "takt").map(file => file.path), ["TaktToggle.takt", "Toggle.takt"]);
  assert.ok(!project.files.some(file => file.path.startsWith("out/")));
  assert.equal(project.usesTakt, true);
  same(project.takt!.project, path.join(examples, "vscode", "TaktToggle", "TaktToggle.taktproj"));
  assert.match(project.takt!.compiler, /takt\.exe$/i);
});

test("the plain example runs in the simulator and does not use Takt", async () => {
  const project = (await loadMosaicGroup(path.join(examples, "vscode", "Simulation", "Simulation.mpr"))).activeProject!;
  assert.deepEqual([project.target.kind, project.usesTakt, project.hasHooks, project.warnings], ["simulator", false, false, []]);
});

test("the .PLC file decides between the simulator and a real PLC", async t => {
  const copy = mkdtempSync(path.join(tmpdir(), "workbench-plc-"));
  t.after(() => rmSync(copy, { recursive: true, force: true }));
  cpSync(path.join(examples, "vscode", "Simulation"), copy, { recursive: true });
  const group = path.join(copy, "Simulation.mpr");
  const { plcFile } = (await loadMosaicGroup(group)).activeProject!;
  const original = readFileSync(plcFile, "latin1");
  const target = async (selection: string) => {
    writeFileSync(plcFile, original.replace(/\[PlcSelection\][^[]*/i, `[PlcSelection]\r\n${selection}\r\n`), "latin1");
    return (await loadMosaicGroup(group)).activeProject!.target;
  };
  assert.deepEqual(await target("connection=2\r\nmosaicplc=0\r\nipaddr=192.0.2.22\r\naltport=1\r\nudpport=61682"), { kind: "plc", address: "192.0.2.22" });
  assert.deepEqual(await target("connection=2\r\nmosaicplc=0\r\nipaddr=192.0.2.22\r\naltport=1\r\nudpport=61690"), { kind: "plc", address: "192.0.2.22:61690" });
  assert.deepEqual(await target("connection=2\r\nmosaicplc=0\r\nisdyn=1\r\nipaddr=192.0.2.22"), { kind: "other" });
  assert.deepEqual(await target("connection=0"), { kind: "other" });
});

test("diagnostic lines match the human output of TaktAutomation", () => {
  assert.equal(formatMessage({ source: "compiler", severity: "error", file: "W:\\w\\lib.ST", line: 11, code: "ST:Chyba", message: "Nedovolený symbol" }), "[compiler] W:\\w\\lib.ST(11): error ST:Chyba: Nedovolený symbol");
  assert.equal(formatMessage({ source: "hook", severity: "warning", file: "P\\lib.ST", line: 3, column: 7, message: "m" }), "[hook] P\\lib.ST(3,7): warning: m");
  assert.equal(formatMessage({ severity: "info", message: "no location" }), "info: no location");
  assert.equal(formatMessage({ source: "bridge", severity: "error", file: "a.ST", line: 0, column: 4, code: 12, message: "m" }), "[bridge] a.ST: error 12: m");
});

test("a build message uses the file name of the project; a message without a place is only in the output", () => {
  const directory = path.resolve("P");
  const file = path.join(directory, "lib.ST");
  const [first, ...rest] = toProblems(directory, [file], [
    { severity: "error", file: process.platform === "win32" ? file.toUpperCase() : file, line: 11, code: "ST:1", message: "m" }, { severity: "error", message: "no place" }]);
  assert.deepEqual(first, { file, line: 10, character: 0, severity: "error", code: "ST:1", message: "m", source: "Mosaic" });
  assert.equal(rest.length, 0);
  assert.equal(toProblems(directory, [], [{ severity: "error", file: "X.takt", line: 1, column: 3, code: "TK1002", message: "m" }])[0]!.source, "Takt");
});

test("MosaicL gives the column before the line and only the file name", () => {
  const files = [path.resolve("P", "src", "a.st")];
  assert.deepEqual(parseMosaicL("[ST Error] A.ST(29, 5): Unknown symbol", files), { source: "ST", severity: "error", message: "Unknown symbol", file: files[0], line: 5, column: 29 });
  assert.deepEqual(parseMosaicL("[Xpro Error] 'P 0' process not created", files), { source: "Xpro", severity: "error", message: "'P 0' process not created" });
  assert.equal(parseMosaicL("Compilation completed with 2 errors", files), undefined);
});

const ok = (result: unknown): any => ({ ok: true, result });
const step = () => {};

function simulator({ plcFile = { connection: 3, mosaicplc: 1 }, deploy = ok({ verification: { statusWord: 160 } }), connect = ok({}), others = [] }: any = {}) {
  const calls: string[] = [];
  const client = {
    async simulatorStatus() { calls.push("status"); return ok({ plcFile }); },
    async simulatorConnect() { calls.push("connect"); return connect; },
    async simulatorDeploy(id: string) { calls.push(`deploy ${id}`); return deploy; },
  };
  const connection: any = { client, options: { instance: "i" }, verify: async () => { calls.push("verify"); }, others: () => others };
  return { calls, run: (build = async () => { calls.push("build"); return "b1"; }) => runInSimulator(connection, build, step) };
}

test("the simulator runs the build just made and must confirm RUN", async () => {
  const { calls, run } = simulator();
  assert.equal(await run(), "b1");
  assert.deepEqual(calls, ["status", "build", "verify", "connect", "verify", "deploy b1"]);
  await assert.rejects(simulator({ deploy: ok({ verification: { statusWord: 96 } }) }).run(), /did not confirm RUN/);
  assert.equal(await simulator({ deploy: ok({ verification: { statusWord: 162, expected: 160, modeVerified: true } }) }).run(), "b1");
  await assert.rejects(simulator({ deploy: ok({ verification: { statusWord: 162 } }) }).run(), /did not confirm RUN/);
});

test("the simulator command never connects or uploads for a real PLC or after a failed build", async () => {
  const physical = simulator({ plcFile: { connection: 2, mosaicplc: 0 } });
  await assert.rejects(physical.run(), /not set to the simulator/);
  assert.deepEqual(physical.calls, ["status"]);
  const failed = simulator();
  await assert.rejects(failed.run(async () => { throw new Error("failed"); }), /failed/);
  assert.deepEqual(failed.calls, ["status"]);
});

test("a simulator held by another Mosaic is explained by the project that holds it", async () => {
  const connect = { ok: false, result: { reason: "simulatorNotVerified" }, error: { message: "raw" } };
  const { calls, run } = simulator({ connect, others: ["House"] });
  await assert.rejects(run(), /one Mosaic at a time.*House/);
  assert.ok(!calls.some(call => call.startsWith("deploy")));
  await assert.rejects(simulator({ connect }).run(), /raw/);
});

test("a timed-out upload is reported with its operation and is not repeated", async () => {
  const { calls, run } = simulator({ deploy: { ok: false, result: { operationId: "op-1" }, error: { name: "Timeout", message: "t" } } });
  const error = await run().then(() => undefined, reason => reason);
  assert.equal(runningOperation(error), "op-1");
  assert.equal(calls.filter(call => call.startsWith("deploy")).length, 1);
  assert.equal(runningOperation(new AutomationError("x")), undefined);
});

const plc = { target: { address: "192.0.2.22", port: 61682 }, targetAllowed: true, expectedIdent: "CP1001L", ident: "CP1001L", state: "run" };

test("a PLC that is not allowed, silent or of another type is refused before the build", () => {
  assert.deepEqual(requireUploadable(plc), { target: "192.0.2.22:61682", ident: "CP1001L", state: "RUN" });
  assert.equal(requireUploadable({ ...plc, plcFile: { onlinechngs: 0 } }).state, "RUN");
  assert.throws(() => requireUploadable({ ...plc, plcFile: { onlinechngs: 1 } }), /online changes/);
  assert.throws(() => requireUploadable({ ...plc, targetAllowed: false }), /192\.0\.2\.22:61682 is not allowed.*plc\.allowedTargets/);
  assert.throws(() => requireUploadable({ ...plc, ident: null }), /does not answer/);
  assert.throws(() => requireUploadable({ ...plc, ident: "CP1000K" }), /CP1000K.*CP1001L/);
  assert.throws(() => requireUploadable({ target: null, targetProblem: "no address" }), /no address/);
  assert.throws(() => requireUploadable({ ...plc, expectedIdent: undefined }), /not supported/);
});

function upload(responses: any[], answers: boolean[]) {
  const sent: unknown[][] = [];
  const asked: Upload[] = [];
  const connection: any = {
    options: { instance: "i", signal: new AbortController().signal }, verify: async () => {},
    client: { async plcDeploy(...args: unknown[]) { sent.push(args); return responses.shift(); } },
  };
  const request = { buildId: "b1", program: "P", group: "G.mpr", target: "192.0.2.22:61682", ident: "CP1001L", state: "RUN", restart: "warm" as const };
  return { sent, asked, run: () => uploadToPlc(connection, request, step, async item => { asked.push(item); return answers.shift()!; }) };
}

test("nothing is sent to a PLC without a confirmation", async () => {
  const refused = upload([], [false]);
  assert.equal(await refused.run(), undefined);
  assert.equal(refused.sent.length, 0);
  const accepted = upload([ok({ verification: { state: "run", modeVerified: true } })], [true]);
  assert.deepEqual(await accepted.run(), { state: "RUN" });
  assert.deepEqual(accepted.sent[0]!.slice(0, 4), ["b1", "192.0.2.22:61682", "warm", false]);
  assert.equal((accepted.sent[0]![4] as any).signal, undefined, "an upload that has started is not interrupted");
  assert.equal(accepted.asked[0]!.target, "192.0.2.22:61682");
});

test("another program in the PLC needs a second confirmation", async () => {
  const mismatch = { ok: false, result: null, error: { name: "ProgramNameMismatch", message: "m" } };
  const refused = upload([mismatch], [true, false]);
  assert.equal(await refused.run(), undefined);
  assert.equal(refused.sent.length, 1);
  const accepted = upload([mismatch, ok({ verification: { state: "run", modeVerified: true } })], [true, true]);
  assert.deepEqual(await accepted.run(), { state: "RUN" });
  assert.deepEqual(accepted.asked.map(item => item.replace), [false, true]);
  assert.equal(accepted.sent[1]![3], true);
});

test("an upload whose state was not verified is an error", async () => {
  await assert.rejects(upload([ok({ verification: { state: "halt", modeVerified: false } })], [true]).run(), /not verified/);
});

function control(answer: boolean, action: "halt" | "cold" | undefined, status: object = plc, verification = { state: "halt", modeVerified: true }) {
  const sent: unknown[][] = [];
  const asked: Control[] = [];
  const send = (name: string) => async (...args: unknown[]) => { sent.push([name, ...args.slice(0, -1)]); return ok({ verification }); };
  const connection: any = { options: { instance: "i" }, client: { plcStatus: async () => ok(status), plcHalt: send("halt"), plcRun: send("run") } };
  return { sent, asked, run: () => controlPlc(connection, "G.mpr", async () => action, async item => { asked.push(item); return answer; }) };
}

test("a restart of a running simulator stops it first, because a restart in RUN does nothing", async () => {
  const sent = async (run: boolean, action: "halt" | "none" | "warm") => {
    const calls: string[] = [];
    const client: any = {
      simulatorStatus: async () => ok({ run }), simulatorHalt: async () => { calls.push("halt"); return ok({}); }, simulatorRun: async (restart: string) => { calls.push(restart); return ok({}); },
    };
    await controlSimulator({ client, options: {} }, action);
    return calls;
  };
  assert.deepEqual(await sent(true, "warm"), ["halt", "warm"]);
  assert.deepEqual(await sent(false, "warm"), ["warm"]);
  assert.deepEqual(await sent(true, "none"), ["none"]);
  assert.deepEqual(await sent(true, "halt"), ["halt"]);
});

test("a real PLC is stopped or started once and only after a confirmation of its address", async () => {
  const refused = control(false, "halt");
  assert.equal(await refused.run(), undefined);
  assert.deepEqual(refused.asked, [{ action: "halt", project: "G.mpr", target: "192.0.2.22:61682", ident: "CP1001L", state: "RUN" }]);
  assert.equal(refused.sent.length, 0);
  const cancelled = control(true, undefined);
  assert.equal(await cancelled.run(), undefined);
  assert.equal(cancelled.asked.length + cancelled.sent.length, 0);
  const halted = control(true, "halt");
  assert.deepEqual(await halted.run(), { target: "192.0.2.22:61682", state: "HALT" });
  assert.deepEqual(halted.sent, [["halt", "192.0.2.22:61682"]]);
  const started = control(true, "cold", plc, { state: "run", modeVerified: true });
  assert.equal((await started.run())!.state, "RUN");
  assert.deepEqual(started.sent, [["run", "192.0.2.22:61682", "cold"]]);
});

test("a PLC that is not allowed or of another type is neither asked about nor stopped", async () => {
  for (const status of [{ ...plc, targetAllowed: false }, { ...plc, ident: "CP1000K" }, { ...plc, expectedIdent: undefined }]) {
    const { asked, sent, run } = control(true, "halt", status);
    await assert.rejects(run());
    assert.equal(asked.length + sent.length, 0);
  }
  await assert.rejects(control(true, "halt", plc, { state: "run", modeVerified: false }).run(), /not verified/);
});

test("versions are compared by numbers", () => {
  assert.equal(isOlder("0.8.3", [0, 8, 4]), true);
  assert.equal(isOlder("0.8.4", [0, 8, 4]), false);
  assert.equal(isOlder("0.10.0-dev", [0, 8, 4]), false);
});

test("the remote project must be the same project of the same group", async () => {
  const group = await loadMosaicGroup(path.join(fixtures, "K_group.mpr"));
  const target: any = { kind: "mosaic", group, project: group.projects[0] };
  assert.equal(matchesTarget({ groupPath: group.groupFile, projectName: "k_d2_ton" }, target), true);
  assert.equal(matchesTarget({ groupPath: group.groupFile, projectName: "K_C1_MIX" }, target), false);
  assert.equal(matchesTarget({ groupPath: path.join(fixtures, "K_group_bom.mpr"), projectName: "K_D2_TON" }, target), false);
  assert.equal(matchesTarget(null, target), false);
});
