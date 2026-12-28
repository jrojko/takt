import * as vscode from "vscode";
import { UserError } from "../core/errors";
import { AutomationError, resultOf, Restart } from "./automation";
import type { Connection, Step } from "./session";

const t = vscode.l10n.t;

export const simulatorCapabilities = ["build", "simulator", "simulator.deployMethod", "simulator.programNameCheck"];
/** The upload has the longest limit; when it runs out, Mosaic goes on. */
const waiting = { cliTimeoutMs: 900_000, timeoutMs: 910_000 };

export interface SimulatorStatus {
  communication?: string;
  run?: boolean | null;
  simulatorVerified?: boolean;
  plcFile?: { connection?: number; mosaicplc?: number } | null;
  lastDeploy?: { buildId: string } | null;
}
interface SimulatorOperation { verification?: { statusWord?: number; expected?: number; modeVerified?: boolean }; }

/** Builds, uploads to the simulator and starts. TaktAutomation verifies the simulator and the exact build before the upload. */
export async function runInSimulator(connection: Connection, build: () => Promise<string>, step: Step): Promise<string> {
  const { client, options, verify, others } = connection;
  const status = resultOf<SimulatorStatus>(await client.simulatorStatus(options));
  if (status.plcFile?.connection !== 3 || status.plcFile.mosaicplc !== 1) {
    throw new UserError(t("The project open in Mosaic is not set to the simulator."));
  }
  const buildId = await build();
  await verify();
  step(t("Connecting to the simulator"));
  const connected = await client.simulatorConnect({ ...options, ...waiting });
  const blocking = others();
  if (blocking.length && (connected.result as { reason?: string } | null)?.reason === "simulatorNotVerified") {
    throw new UserError(t("The simulator serves one Mosaic at a time. Close the other running Mosaic or turn off its communication: {0}.", blocking.join(", ")));
  }
  resultOf(connected);
  await verify();
  step(t("Uploading to the simulator (cold restart)"));
  const { verification } = resultOf<SimulatorOperation>(await client.simulatorDeploy(buildId, { ...options, ...waiting }));
  const running = verification?.modeVerified === undefined ? verification?.statusWord === 160
    : verification.modeVerified && verification.expected === 160;
  if (!running) throw new AutomationError(t("The simulator did not confirm RUN after the upload."));
  return buildId;
}

/** Restarts the program that is already in the simulator, or stops it. */
export async function controlSimulator(connection: Pick<Connection, "client" | "options">, action: Restart | "halt"): Promise<void> {
  const options = { ...connection.options, ...waiting };
  const { client } = connection;
  // A restart sent in RUN ends with success but restarts nothing.
  const stopFirst = (action === "warm" || action === "cold") && resultOf<SimulatorStatus>(await client.simulatorStatus(connection.options)).run !== false;
  if (action === "halt" || stopFirst) resultOf(await client.simulatorHalt(options));
  if (action !== "halt") resultOf(await client.simulatorRun(action, options));
}

export function simulatorState(status: SimulatorStatus): string {
  if (!status.simulatorVerified || typeof status.run !== "boolean") return t("not connected");
  return status.run ? "RUN" : "HALT";
}
