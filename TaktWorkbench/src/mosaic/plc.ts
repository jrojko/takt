import * as vscode from "vscode";
import { UserError } from "../core/errors";
import { AutomationError, resultOf, Restart } from "./automation";
import type { Connection, Step } from "./session";

const t = vscode.l10n.t;

export const plcCapabilities = ["build", "plc.deploy"];
const waiting = { cliTimeoutMs: 900_000, timeoutMs: 910_000 };

export interface PlcStatus {
  target?: { address: string; port: number } | null;
  targetProblem?: string;
  plcFile?: { onlinechngs?: number } | null;
  targetAllowed?: boolean;
  expectedIdent?: string;
  ident?: string | null;
  state?: string | null;
}

export interface Upload { buildId: string; program: string; group: string; target: string; ident: string; state: string; restart: Restart; replace: boolean; }

interface Verified { verification?: { state?: string | null; modeVerified?: boolean } | null; }
export interface Control { action: Restart | "halt"; project: string; target: string; ident: string; state: string; }

export const targetOf = (status: PlcStatus): string | undefined => status.target ? `${status.target.address}:${status.target.port}` : undefined;

/** Rejects a target that must not be changed, before the user is asked anything. TaktAutomation checks everything again. */
export function requireTarget(status: PlcStatus): { target: string; ident: string; state: string } {
  const target = targetOf(status);
  if (!target) throw new UserError(status.targetProblem ?? t("The project has no PLC address."));
  if (!status.targetAllowed) {
    throw new UserError(t("The PLC {0} is not allowed. Only you can allow it: add its address to plc.allowedTargets in {1}. Nothing was sent.",
      target, "%LOCALAPPDATA%\\TaktAutomation\\settings.json"));
  }
  if (!status.expectedIdent) throw new UserError(t("The central unit of this project is not supported yet. Use Mosaic to upload, start or stop its program."));
  if (!status.ident) throw new UserError(t("The PLC {0} does not answer.", target));
  if (status.ident !== status.expectedIdent) {
    throw new UserError(t("The PLC {0} is {1}, but the project is for {2}. Nothing was sent.", target, status.ident, status.expectedIdent));
  }
  return { target, ident: status.ident, state: (status.state ?? "?").toUpperCase() };
}

/** The same for an upload, before the build starts. */
export function requireUploadable(status: PlcStatus): ReturnType<typeof requireTarget> {
  const plc = requireTarget(status);
  if (status.plcFile?.onlinechngs) {
    throw new UserError(t("The project has online changes enabled, so Mosaic would not send the whole program. Turn them off in the project in Mosaic. Nothing was uploaded."));
  }
  return plc;
}

/** `keep` offers to go on without a restart, which makes sense only for the program that is already loaded. */
export async function pickRestart(title: string, keep: boolean): Promise<Restart | undefined> {
  const items: Array<vscode.QuickPickItem & { restart: Restart }> = [
    { restart: "warm", label: t("Warm restart"), detail: t("Keeps the RETAIN variables, clears the others.") },
    { restart: "cold", label: t("Cold restart"), detail: t("Clears all variables including RETAIN.") },
  ];
  if (keep) items.push({ restart: "none", label: t("Continue without a restart"), detail: t("Keeps all variables.") });
  return (await vscode.window.showQuickPick(items, { title, placeHolder: t("Select the restart"), ignoreFocusOut: true }))?.restart;
}

export async function confirmControl({ action, project, target, ident, state }: Control): Promise<boolean> {
  const halt = action === "halt";
  const effect = {
    halt: t("The program stops and controls nothing until it is started again."),
    warm: t("The program starts with a warm restart: RETAIN variables are kept, the others are cleared."),
    cold: t("The program starts with a cold restart: all variables are cleared including RETAIN."),
    none: t("The program goes on without a restart: all variables are kept."),
  }[action];
  const detail = [
    t("PLC: {0} ({1}, now {2})", target, ident, state),
    t("Address from the project: {0}", project),
    "",
    effect,
    ...((action === "warm" || action === "cold") && state !== "HALT" ? [t("The running program is stopped first, for about 5 seconds.")] : []),
    t("It is the program that is now in the PLC, not the sources in the editor. The outputs can change."),
  ].join("\n");
  const confirm = halt ? t("Stop the PLC") : t("Start the PLC");
  return await vscode.window.showWarningMessage(halt ? t("Stop the real PLC {0}?", target) : t("Start the program in the real PLC {0}?", target), { modal: true, detail }, confirm) === confirm;
}

/** Stops the program in the PLC or starts it. The command is sent once and only after the confirmation. */
export async function controlPlc({ client, options }: Pick<Connection, "client" | "options">, project: string, choose: (target: string) => Promise<Restart | "halt" | undefined>,
  confirm: (control: Control) => Promise<boolean> = confirmControl): Promise<{ target: string; state: string } | undefined> {
  const plc = requireTarget(resultOf<PlcStatus>(await client.plcStatus(options)));
  const action = await choose(plc.target);
  if (!action || !await confirm({ action, project, ...plc })) return undefined;
  const limit = { ...options, timeoutMs: 90_000 };
  const envelope = await (action === "halt" ? client.plcHalt(plc.target, limit) : client.plcRun(plc.target, action, limit));
  const { verification } = resultOf<Verified>(envelope);
  if (!verification?.modeVerified) throw new AutomationError(t("The state of the PLC was not verified. Check it in Mosaic."), envelope);
  return { target: plc.target, state: (verification.state ?? "").toUpperCase() };
}

export async function confirmUpload(upload: Upload): Promise<boolean> {
  const restart = upload.restart === "cold" ? t("cold, clears all variables including RETAIN") : t("warm, keeps RETAIN variables");
  const lines = [
    t("PLC: {0} ({1}, now {2})", upload.target, upload.ident, upload.state),
    t("Program: {0}, build {1}", upload.program, upload.buildId),
    t("Project group: {0}", upload.group),
    t("Restart: {0}", restart),
    "",
    t("The PLC stops during the upload. Its outputs can change."),
  ];
  const question = upload.replace ? t("The PLC runs another program. Replace it with {0}?", upload.program) : t("Upload {0} to the real PLC {1}?", upload.program, upload.target);
  const confirm = upload.replace ? t("Replace the Program") : t("Upload to PLC");
  return await vscode.window.showWarningMessage(question, { modal: true, detail: lines.join("\n") }, confirm) === confirm;
}

/** Sends the confirmed build once. A program with another name needs a second confirmation. */
export async function uploadToPlc(connection: Connection, upload: Omit<Upload, "replace">, step: Step,
  confirm: (upload: Upload) => Promise<boolean> = confirmUpload): Promise<{ state: string } | undefined> {
  for (const replace of [false, true]) {
    if (!await confirm({ ...upload, replace })) return undefined;
    await connection.verify();
    step(t("Uploading {0} to PLC {1}", upload.program, upload.target));
    const envelope = await connection.client.plcDeploy(upload.buildId, upload.target, upload.restart, replace, { ...connection.options, signal: undefined, ...waiting });
    if (!envelope.ok && envelope.error?.name === "ProgramNameMismatch" && !replace) continue;
    const { verification } = resultOf<Verified>(envelope);
    if (!verification?.modeVerified) throw new AutomationError(t("The state of the PLC after the upload was not verified. Check it in Mosaic."), envelope);
    return { state: (verification.state ?? "").toUpperCase() };
  }
  return undefined;
}
