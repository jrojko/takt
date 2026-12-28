import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import * as fs from "node:fs";
import * as path from "node:path";
import * as vscode from "vscode";
import { Diagnostics } from "../../src/core/diagnostics";
import { MosaicTarget, Projects } from "../../src/core/projects";
import { AutomationError, resultOf } from "../../src/mosaic/automation";
import { MosaicBuilder } from "../../src/mosaic/build";
import { controlPlc, PlcStatus, requireUploadable, Upload, uploadToPlc } from "../../src/mosaic/plc";
import { controlSimulator } from "../../src/mosaic/simulator";
import { MosaicSession } from "../../src/mosaic/session";
import { activated, command, execute, folder, replaceAll, runTask, waitFor, waitForProblems } from "./helpers";

/** Runs with a real Mosaic: the project of the opened folder is built, run in the simulator and, when asked for, uploaded to a PLC. */
export async function run(): Promise<void> {
  await activated();
  const automation: string = process.env.TAKT_TEST_AUTOMATION ?? JSON.parse(fs.readFileSync(path.join(process.env.TAKT_TEST_MOSAIC!, "TaktBridge.json"), "utf8").replace(/^\uFEFF/, "")).hostPath;
  const cli = (...args: string[]) => {
    const envelope = JSON.parse(execFileSync(automation, ["--json", ...args, "--group", projects.mosaic[0]!.group.groupFile], { encoding: "utf8", stdio: ["ignore", "pipe", "pipe"], maxBuffer: 1 << 24 }));
    assert.equal(envelope.ok, true, JSON.stringify(envelope));
    return envelope.result;
  };
  const step = (text: string) => console.log(`LIVE ${process.env.WORKBENCH_CASE}: ${text}`);
  const projects = new Projects();
  try {
    await projects.refresh();
    const target = projects.mosaic[0]!;
    const { project } = target;
    const plc = path.relative(folder(), project.plcFile).split(path.sep).join("/");
    const source = vscode.Uri.file(project.files.find(file => file.kind === "source" && /(lib\.st|\.takt)$/i.test(file.path))!.absolutePath);
    await vscode.window.showTextDocument(source);
    const build = () => runTask("build", plc, () => execute(command("build")), 240_000);

    assert.equal(await build(), 0);
    step("the build passed");

    const editor = await vscode.window.showTextDocument(source);
    const original = editor.document.getText();
    const [from, to] = process.env.WORKBENCH_BREAK!.split("=>") as [string, string];
    assert.ok(original.includes(from));
    await replaceAll(editor, original.replace(from, to));
    assert.equal(await build(), 1); // the task saves the change first
    const errors = await waitForProblems(source, items => items.length > 0);
    assert.equal(errors.length, 1, JSON.stringify(errors));
    const line = original.slice(0, original.indexOf(from)).split("\n").length - 1;
    assert.equal(errors[0]!.range.start.line, line, JSON.stringify(errors));
    step(`the error is on its line: ${errors[0]!.message}`);
    await replaceAll(await vscode.window.showTextDocument(source), original);
    await waitForProblems(source, items => items.length === 0);
    step("the error went away with the fix in the editor");

    if (project.cpu?.family === "F2") return; // MosaicL only builds
    if (project.target.kind === "plc") await upload(target, step, () => cli("quit"));
    else {
      await execute(command("run"));
      const { run: running, lastDeploy } = cli("simulator", "status");
      assert.equal(running, true);
      assert.ok(lastDeploy.buildId);
      step("the program runs in the simulator");
      const counter = process.env.WORKBENCH_COUNTER;
      if (counter) {
        const value = () => Number(cli("simulator", "read", counter).values[counter]);
        const first = value();
        await waitFor("a growing counter", () => value() > first);
        step(`${counter} grows`);
      }
      await execute(command("simulatorHalt"));
      assert.equal(cli("simulator", "status").run, false);
      step("HALT");
      const restarted = execute(command("simulatorRestart"));
      await new Promise(resolve => setTimeout(resolve, 1_500));
      await execute("workbench.action.acceptSelectedQuickOpenItem");
      await restarted;
      assert.equal(cli("simulator", "status").run, true);
      step("RUN again");
      if (counter) {
        const session = new MosaicSession(vscode.window.createOutputChannel("simulator"));
        await session.refresh();
        await new Promise(resolve => setTimeout(resolve, 3_000));
        const before = Number(cli("simulator", "read", counter).values[counter]);
        await session.read(projects.mosaic[0]!, "test", "simulator", connection => controlSimulator(connection, "cold"));
        const after = Number(cli("simulator", "read", counter).values[counter]);
        step(`a cold restart in RUN: ${before} -> ${after}`);
        assert.ok(after < before);
        session.dispose();
      }
      await execute(command("showStatus"));
    }
  } finally {
    projects.dispose();
    // The next case starts its own Mosaic, because this one keeps the communication on.
    if (projects.mosaic[0]?.project.cpu?.family !== "F2") try { cli("quit"); } catch (error) { step(String((error as { stdout?: string }).stdout ?? error)); }
  }
}

/** The counter of the program in the PLC, read by the tool of Mosaic at the address from the map of the build. */
function counter(target: MosaicTarget): number {
  const map = path.join(path.dirname(target.project.plcFile), "Sysgen", `${target.project.name}.map`);
  const offset = /^RL\s+(\d+)\s*:\s*\d+\s*= UDINT G_DEMOCYCLES/m.exec(fs.readFileSync(map, "latin1"))![1]!;
  const bytes: string[] = JSON.parse(execFileSync(path.join(process.env.TAKT_TEST_MOSAIC!, "plc.exe"),
    ["--json", "local", "--timeout", "3", `${process.env.TAKT_TEST_PLC}:61682`, "readn", "R", offset, "4"], { encoding: "utf8" }));
  return Buffer.from(bytes.map(byte => parseInt(byte, 16))).readUInt32LE();
}

/** The command stops at its questions; the test answers them itself, so everything except the windows is the same. */
async function upload(target: MosaicTarget, step: (text: string) => void, quit: () => void): Promise<void> {
  const output = vscode.window.createOutputChannel("test");
  const session = new MosaicSession(output);
  const diagnostics = new Diagnostics();
  const builder = new MosaicBuilder(session, diagnostics, output);
  try {
    await session.refresh();
    assert.equal(session.problem, undefined);
    const questions: Upload[] = [];
    const attempt = (accept: boolean) => session.perform(target, "test", ["build", "plc.deploy"], new AbortController().signal, step, async connection => {
      const plc = requireUploadable(resultOf<PlcStatus>(await connection.client.plcStatus(connection.options)));
      assert.equal(plc.ident, "CP1001L");
      assert.equal(plc.target.split(":")[0], process.env.TAKT_TEST_PLC);
      const buildId = await builder.buildForUpload(connection, step);
      return uploadToPlc(connection, { buildId, program: target.project.name, group: target.group.groupFile, ...plc, restart: "cold" }, step, async question => {
        questions.push(question);
        step(`question: ${JSON.stringify(question)}`);
        return accept;
      });
    });
    assert.equal(await attempt(false), undefined);
    step("nothing was uploaded without a confirmation");
    const result = await attempt(true);
    assert.equal(result!.state, "RUN");
    step(`uploaded, the PLC is in RUN, questions: ${questions.length}`);
    await session.refresh();
    const state = await session.read(target, "test", "plc.deploy", async ({ client, options }) => resultOf<PlcStatus>(await client.plcStatus(options)));
    assert.equal(String(state!.state).toUpperCase(), "RUN");
    const control = (action: "halt" | "warm" | "cold" | "none", accept = true) =>
      session.read(target, "test", "plc.deploy", connection => controlPlc(connection, target.group.groupFile, async () => action, async question => {
        step(`question: ${JSON.stringify(question)}`);
        return accept;
      }));
    assert.equal(await control("halt", false), undefined);
    await assert.rejects(control("halt"), error => (error as AutomationError).envelope?.result !== null && ((error as AutomationError).envelope!.result as { reason?: string }).reason === "plcChannelHeld");
    step("HALT is refused while Mosaic communicates with the PLC");
    quit();
    // Mosaic remembers in the .PLC that the communication was on, and turns it on again with the project.
    const file = target.project.plcFile;
    fs.writeFileSync(file, fs.readFileSync(file, "latin1").replace(/^openchannel=1/m, "openchannel=0"), "latin1");
    await session.refresh();
    await session.perform(target, "test", [], new AbortController().signal, step, async () => {});
    const cycles = () => counter(target);
    let stopped = 0;
    for (const action of ["halt", "none", "cold", "halt", "warm", "cold"] as const) {
      assert.equal((await control(action))!.state, action === "halt" ? "HALT" : "RUN");
      step(`PLC: ${action}`);
      // DemoCycles grows by one in every cycle; only a real restart clears it.
      if (action === "halt") stopped = cycles();
      else assert.equal(cycles() < stopped, action !== "none", action);
    }
  } finally { builder.dispose(); diagnostics.dispose(); session.dispose(); output.dispose(); }
}
