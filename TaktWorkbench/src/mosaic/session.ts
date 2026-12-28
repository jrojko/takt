import * as path from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import * as vscode from "vscode";
import { UserError, errorText } from "../core/errors";
import { PREFIX, setting, settingId } from "../core/ids";
import { samePath } from "../core/paths";
import { chooseMosaic, Tool } from "../core/tools";
import type { MosaicTarget } from "../core/projects";
import { AutomationError, CommandOptions, instancesOf, TaktAutomationClient, resultOf } from "./automation";

const t = vscode.l10n.t;

/** The first TaktAutomation that the extension works with (plc deploy, checked options). */
const minimumVersion = [0, 8, 0];
/** The first one with plc run and plc halt. */
export const plcControlVersion = [0, 8, 4];

export function isOlder(version: string, than: readonly number[]): boolean {
  const parts = version.split(".").map(part => parseInt(part, 10) || 0);
  return (than.map((part, i) => (parts[i] ?? 0) - part).find(value => value !== 0) ?? 0) < 0;
}

export interface RemoteProject { groupPath: string; projectName: string; }
export interface Instance {
  instanceId: string;
  pid?: number;
  bridgeVersion?: string;
  capabilities?: string[];
  project?: RemoteProject | null;
}
interface InstanceStatus {
  project?: RemoteProject | null;
  activeOperationId?: string | null;
  modal?: boolean;
  interaction?: { caption?: string; windowClass?: string } | null;
}

/** What the last operation of a project left. A build is identified by `buildId`; an upload names the build it sent. */
export interface ProjectRecord { build?: { outcome: string; buildId?: string }; program?: { buildId: string; target: string; state: string }; }

/** An open project in one Mosaic instance, valid during one operation. */
export interface Connection {
  readonly client: TaktAutomationClient;
  readonly target: MosaicTarget;
  readonly options: CommandOptions;
  /** Fails when somebody has switched the project in Mosaic. Call it before every change. */
  verify(): Promise<void>;
  /** The projects open in the other running Mosaics. */
  others(): string[];
  /** Brings the editor back to the front, for a question in the middle of the operation. */
  focusEditor(): Promise<void>;
}

export type Step = (message: string) => void;

const tooOld = (version: string, minimum: readonly number[]) => t("TaktAutomation {0} is too old. Install version {1} or newer.", version, minimum.join("."));

export function matchesTarget(remote: RemoteProject | null | undefined, target: MosaicTarget): boolean {
  return matchesGroup(remote, target) && remote?.projectName?.toLowerCase() === target.project.name.toLowerCase();
}

function matchesGroup(remote: RemoteProject | null | undefined, target: MosaicTarget): boolean {
  return typeof remote?.groupPath === "string" && samePath(remote.groupPath, target.group.groupFile);
}

/**
 * The only owner of the connection to Mosaic: it finds the tools, chooses the instance, runs one operation at a time and
 * remembers which build it produced and uploaded. Everything goes through TaktAutomation.
 */
export class MosaicSession implements vscode.Disposable {
  private readonly changed = new vscode.EventEmitter<void>();
  readonly onDidChange = this.changed.event;
  readonly records = new Map<string, ProjectRecord>();

  mosaic?: Tool;
  automation?: Tool & { version?: string };
  /** MosaicL.exe of the installation, for a build without Mosaic. */
  compiler?: string;
  /** Why operations are not available. */
  problem?: string;
  instances: Instance[] = [];
  instance?: Instance;
  remote?: InstanceStatus;
  operation?: string;

  private client?: TaktAutomationClient;
  private probe = 0;
  private closed = false;

  constructor(private readonly output: vscode.OutputChannel) {}

  dispose(): void {
    this.closed = true;
    void this.client?.dispose();
    this.changed.dispose();
  }

  get available(): boolean { return !!this.client && !this.problem; }

  /** Finds the tools again and reads the state of Mosaic. It changes nothing in Mosaic. */
  async refresh(): Promise<void> {
    if (this.operation || this.closed) return;
    const probe = ++this.probe;
    const stale = () => this.closed || this.probe !== probe;
    const configuration = vscode.workspace.getConfiguration(PREFIX);
    const read = (name: keyof typeof setting) => configuration.get<string>(setting[name], "").trim();
    const windows = process.platform === "win32";
    const tools = windows ? await chooseMosaic({ mosaic: read("mosaicPath"), automation: read("automationPath") },
      path.join(process.env["ProgramFiles(x86)"] ?? "C:\\Program Files (x86)", "Teco"), process.env.PATH) : {};
    if (stale()) return;
    await this.client?.dispose();
    this.client = undefined;
    this.instances = [];
    this.remote = undefined;
    this.mosaic = tools.mosaic;
    this.automation = tools.automation;
    this.compiler = tools.compiler;
    this.problem = undefined;
    if (!windows) this.problem = t("Mosaic runs only on Windows.");
    else if (!vscode.workspace.isTrusted) this.problem = t("Trust this workspace to work with Mosaic.");
    else if (!tools.automation) this.problem = t("TaktAutomation was not found.");
    else if (!path.isAbsolute(tools.automation.path)) this.problem = t("The setting {0} must be an absolute path.", settingId("automationPath"));
    if (this.problem) { this.changed.fire(); return; }
    try {
      const client = new TaktAutomationClient({
        executable: tools.automation!.path, onStderr: text => this.output.append(text),
        env: { TAKT_AUTOMATION_LANGUAGE: vscode.env.language.startsWith("cs") ? "cs" : "en" },
      });
      this.client = client;
      const { version } = resultOf<{ version: string }>(await client.version({ timeoutMs: 8_000 }));
      if (stale()) return;
      this.automation = { ...tools.automation!, version };
      if (isOlder(version, minimumVersion)) this.problem = tooOld(version, minimumVersion);
      else await this.readInstances(client, stale);
    } catch (error) {
      if (stale()) return;
      this.problem = t("TaktAutomation cannot be used: {0}", errorText(error));
    }
    if (!stale()) this.changed.fire();
  }

  private async readInstances(client: TaktAutomationClient, stale: () => boolean): Promise<void> {
    const previous = this.instance?.instanceId;
    this.instance = undefined;
    const instances = instancesOf<Instance>(await client.instances({ timeoutMs: 8_000 }));
    const instance = instances.find(item => item.instanceId === previous) ?? (instances.length === 1 ? instances[0] : undefined);
    const remote = instance && resultOf<InstanceStatus>(await client.info({ instance: instance.instanceId, timeoutMs: 8_000 }));
    if (stale()) return;
    this.instances = instances;
    this.instance = instance;
    this.remote = remote;
  }

  /** For a function that needs a newer TaktAutomation than the rest of the extension. */
  requireVersion(minimum: readonly number[]): void {
    const version = this.automation?.version;
    if (version && isOlder(version, minimum)) throw new UserError(tooOld(version, minimum));
  }

  record(target: MosaicTarget, change: ProjectRecord): void {
    const key = target.project.plcFile.toLowerCase();
    this.records.set(key, { ...this.records.get(key), ...change });
    this.changed.fire();
  }
  recordOf(target: MosaicTarget): ProjectRecord | undefined { return this.records.get(target.project.plcFile.toLowerCase()); }

  /**
   * Opens the project in Mosaic, runs `body` and returns the focus to the editor. Only one operation runs at a time.
   * `signal` ends the waiting; an operation that Mosaic has already accepted goes on.
   */
  async perform<T>(target: MosaicTarget, title: string, capabilities: string[], signal: AbortSignal, step: Step,
    body: (connection: Connection) => Promise<T>): Promise<T | undefined> {
    const client = this.lock(title);
    const report: Step = message => { this.operation = message; this.output.appendLine(message); step(message); this.changed.fire(); };
    let opened: Instance | undefined;
    const editor = await this.editorWindow(client);
    try {
      opened = await this.open(client, target, report, capabilities, signal);
      if (!opened) return undefined;
      this.instance = opened;
      const options: CommandOptions = { instance: opened.instanceId, signal };
      const verify = async () => {
        this.remote = resultOf<InstanceStatus>(await client.info(options));
        if (!matchesTarget(this.remote.project, target)) {
          throw new UserError(t("Another project has been opened in Mosaic. Run the command again."));
        }
      };
      await verify();
      const { instanceId } = opened;
      const others = () => this.instances.filter(item => item.instanceId !== instanceId).map(item => item.project?.projectName ?? t("No open project"));
      return await body({ client, target, options, verify, others, focusEditor: async () => { if (editor) await this.returnToEditor(client, editor, instanceId); } });
    } finally {
      if (editor && opened) await this.returnToEditor(client, editor, opened.instanceId);
      this.operation = undefined;
      this.changed.fire();
    }
  }

  /** Reads from a running Mosaic that has the project open. It does not start Mosaic or open anything. */
  async read<T>(target: MosaicTarget, title: string, capability: string, body: (connection: Pick<Connection, "client" | "options">) => Promise<T>): Promise<T | undefined> {
    const client = this.lock(title);
    try {
      const instances = instancesOf<Instance>(await client.instances({ timeoutMs: 8_000 }));
      const matching = instances.filter(item => matchesTarget(item.project, target) && item.capabilities?.includes(capability));
      if (!matching.length) throw new UserError(t("Open the project {0} in Mosaic first.", target.project.name));
      const instance = await this.choose(matching);
      if (!instance) return undefined;
      this.instances = instances;
      this.instance = instance;
      return await body({ client, options: { instance: instance.instanceId, timeoutMs: 30_000 } });
    } finally {
      this.operation = undefined;
      this.changed.fire();
    }
  }

  private lock(title: string): TaktAutomationClient {
    if (!this.client || this.problem) throw new UserError(this.problem ?? t("TaktAutomation is not ready yet."), "automationPath");
    if (this.operation) throw new UserError(t("Another operation is running: {0}", this.operation));
    this.operation = title;
    this.changed.fire();
    return this.client;
  }

  private async choose(instances: Instance[]): Promise<Instance | undefined> {
    if (instances.length === 1) return instances[0];
    const items = instances.map(instance => ({
      label: instance.project?.projectName ?? t("No open project"), description: instance.pid ? `PID ${instance.pid}` : undefined, instance,
    }));
    return (await vscode.window.showQuickPick(items, { placeHolder: t("Select the running Mosaic") }))?.instance;
  }

  private async open(client: TaktAutomationClient, target: MosaicTarget, report: Step, required: string[], signal: AbortSignal): Promise<Instance | undefined> {
    const discovered = instancesOf<Instance>(await client.instances({ signal, timeoutMs: 8_000 }));
    this.instances = discovered;
    const suitable = (instance: Instance) => ["project", ...required].every(capability => instance.capabilities?.includes(capability));
    const outdated = () => new UserError(t("TaktBridge in the running Mosaic does not support this command. Update it with {0}.", "TaktAutomation bridge install"));
    const group = discovered.filter(instance => matchesGroup(instance.project, target));
    const matching = group.filter(suitable);
    const exact = matching.filter(instance => matchesTarget(instance.project, target));
    const free = discovered.filter(instance => instance.project === null && suitable(instance));
    if (group.length && !matching.length) throw outdated();
    if (matching.length || free.length) {
      const instance = await this.choose(exact.length ? exact : matching.length ? matching : free);
      if (!instance) return undefined;
      const options = { instance: instance.instanceId, signal };
      const status = await this.waitForDialog(client, options, report);
      if (!matchesTarget(status.project, target)) {
        report(t("Opening {0} in Mosaic", target.project.name));
        resultOf(await client.projectOpen(target.group.groupFile, target.project.name, options));
      }
      return instance;
    }
    if (!this.mosaic) throw new UserError(t("Mosaic was not found."), "mosaicPath");
    if (!path.isAbsolute(this.mosaic.path)) throw new UserError(t("The setting {0} must be an absolute path.", settingId("mosaicPath")), "mosaicPath");
    const monitor = String(vscode.workspace.getConfiguration(PREFIX).get<string | number>(setting.startupMonitor, "")).trim();
    report(t("Starting Mosaic with the project {0}", target.project.name));
    const started = resultOf<{ instance: Instance }>(await client.start({
      mosaic: this.mosaic.path, group: target.group.groupFile, project: target.project.name, dismissStartupDialogs: true,
      monitor: monitor || undefined, signal, cliTimeoutMs: 90_000, timeoutMs: 250_000,
    }));
    if (!started.instance?.instanceId || !suitable(started.instance)) throw outdated();
    this.instances = [...discovered, started.instance];
    return started.instance;
  }

  /** A dialog in Mosaic blocks every operation and only the user can answer it. */
  private async waitForDialog(client: TaktAutomationClient, options: CommandOptions, report: Step): Promise<InstanceStatus> {
    const deadline = Date.now() + 90_000;
    let shown: string | undefined;
    for (;;) {
      const status = resultOf<InstanceStatus>(await client.info({ ...options, timeoutMs: 8_000 }));
      if (!status.modal) return status;
      const caption = status.interaction?.caption;
      const message = caption ? t("Switch to Mosaic and close the window “{0}”.", caption) : t("Switch to Mosaic and close the open window.");
      if (Date.now() > deadline) throw new UserError(message);
      if (message !== shown) report(shown = message);
      await delay(750, undefined, { signal: options.signal });
    }
  }

  private async editorWindow(client: TaktAutomationClient): Promise<{ window: string; pid: number } | undefined> {
    try {
      const editor = resultOf<{ window?: string; pid?: number }>(await client.editorWindow({ timeoutMs: 10_000 }));
      if (editor.window && editor.pid) return { window: editor.window, pid: editor.pid };
    } catch (error) { this.output.appendLine(errorText(error)); }
    return undefined;
  }

  private async returnToEditor(client: TaktAutomationClient, editor: { window: string; pid: number }, instance: string): Promise<void> {
    try {
      const { restored } = resultOf<{ restored?: boolean }>(await client.returnToEditor(editor, { instance, timeoutMs: 15_000 }));
      if (restored !== false) return;
      // Windows did not allow the change of the foreground window; opening the same workspace again does it.
      const folders = vscode.workspace.workspaceFolders;
      const workspace = vscode.workspace.workspaceFile ?? (folders?.length === 1 ? folders[0]!.uri : undefined);
      if (workspace?.scheme === "file") await vscode.commands.executeCommand("vscode.openFolder", workspace, { forceReuseWindow: true });
    } catch (error) { this.output.appendLine(errorText(error)); }
  }
}

/** Set when the failure says that Mosaic goes on with the operation. */
export function runningOperation(error: unknown): string | undefined {
  if (!(error instanceof AutomationError)) return undefined;
  const id = (error.envelope?.result as { operationId?: unknown } | null | undefined)?.operationId;
  return error.envelope?.error?.name === "Timeout" && typeof id === "string" ? id : undefined;
}
