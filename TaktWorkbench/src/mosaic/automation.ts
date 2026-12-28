import { spawn, ChildProcess } from "node:child_process";
import * as path from "node:path";

export interface V1Error { code?: number; name?: string; message: string; }
export interface V1Envelope<T = unknown> {
  schemaVersion: 1;
  ok: boolean;
  command: string;
  result: T | null;
  error: V1Error | null;
}

export interface AutomationOptions {
  /** Absolute path to TaktAutomation.exe. No PATH lookup is performed. */
  executable: string;
  cwd?: string;
  timeoutMs?: number;
  /** Optional timeout passed to the CLI; unlike timeoutMs this may leave a native operation running. */
  cliTimeoutMs?: number;
  env?: NodeJS.ProcessEnv;
  onStderr?: (text: string) => void;
}

/** cold clears all variables, warm keeps RETAIN, none clears nothing. */
export type Restart = "cold" | "warm" | "none";

export interface Selector { instance?: string; group?: string; }
export interface CommandOptions extends Selector { timeoutMs?: number; cliTimeoutMs?: number; signal?: AbortSignal; quiet?: boolean; }
export interface StartOptions extends CommandOptions { mosaic: string; project?: string; dismissStartupDialogs?: boolean; monitor?: string; }
export interface BuildOptions extends CommandOptions {
  expected?: { groupPath: string; projectName: string };
  changedFiles?: string[];
}

/** Keep saved sources pending until a successful build of their project acknowledges that exact save. */
export class PendingBuildSources {
  private readonly saved = new Map<string, { file: string }>();

  save(key: string, file: string): void {
    this.saved.set(key, { file });
  }

  capture(sources: ReadonlySet<string>) {
    const changed = [...this.saved].filter(([key]) => sources.has(key));
    return {
      changedFiles: changed.map(([, entry]) => entry.file),
      finish: (outcome: string) => {
        if (outcome !== "succeeded") return;
        // A newer save of the same path while Mosaic was compiling belongs to the next build.
        for (const [key, entry] of changed) if (this.saved.get(key) === entry) this.saved.delete(key);
      },
    };
  }
}

export class AutomationError extends Error {
  constructor(message: string, readonly envelope?: V1Envelope, readonly exitCode?: number, readonly kind: "process" | "timeout" | "aborted" = "process") { super(message); this.name = "AutomationError"; }
}

/** Instances from `TaktAutomation --json instances`. */
export function instancesOf<T extends { instanceId: string }>(envelope: V1Envelope): T[] {
  if (!envelope.ok) throw new AutomationError(envelope.error?.message ?? envelope.command, envelope);
  const list = (envelope.result as { instances?: unknown } | null)?.instances;
  if (!Array.isArray(list) || list.some(item => typeof item?.instanceId !== "string")) {
    throw new Error("Unexpected TaktAutomation instances response.");
  }
  return list as T[];
}

/**
 * The result of a successful command. A failure keeps the message of TaktAutomation, which is already in the language
 * of the user, and adds how to follow an operation that is still running.
 */
export function resultOf<T>(envelope: V1Envelope): T {
  if (envelope.ok && envelope.result) return envelope.result as T;
  throw new AutomationError(envelope.error?.message ?? `${envelope.command}: ${envelope.error?.name ?? "no result"}`, envelope);
}

/** Small, VS Code independent adapter for the TaktAutomation v1 CLI. */
export class TaktAutomationClient {
  private readonly children = new Set<ChildProcess>();
  private readonly defaults: AutomationOptions;

  constructor(options: AutomationOptions) {
    if (!path.isAbsolute(options.executable)) throw new TypeError("automationPath must be an absolute path");
    this.defaults = { ...options, timeoutMs: options.timeoutMs ?? 300_000 };
  }

  async dispose(): Promise<void> {
    for (const child of this.children) child.kill();
  }

  async version(options: CommandOptions = {}): Promise<V1Envelope> { return this.run(["version"], { ...options, quiet: true }); }

  async instances(options: CommandOptions = {}): Promise<V1Envelope> {
    return this.run(["instances"], { ...options, quiet: true });
  }

  async info(options: CommandOptions = {}): Promise<V1Envelope> { return this.call(["info"], { ...options, quiet: true }); }
  async editorWindow(options: CommandOptions = {}): Promise<V1Envelope> { return this.call(["editor", "current"], { ...options, quiet: true }); }
  async returnToEditor(editor: { window: string; pid: number }, options: CommandOptions): Promise<V1Envelope> {
    return this.call(["editor", "restore", "--editor-window", editor.window, "--editor-pid", String(editor.pid)], { ...options, quiet: true });
  }
  async start(options: StartOptions): Promise<V1Envelope> {
    const args = ["start", "--mosaic", options.mosaic];
    if (options.project) args.push("--project", options.project);
    if (options.dismissStartupDialogs) args.push("--dismiss-startup-dialogs");
    if (options.monitor) args.push("--monitor", options.monitor);
    return this.call(args, options);
  }
  async projectOpen(groupPath: string, projectName?: string, options: CommandOptions = {}): Promise<V1Envelope> {
    const args = ["project", "open", groupPath];
    if (projectName) args.push("--project", projectName);
    return this.call(args, options);
  }
  async build(options: BuildOptions = {}): Promise<V1Envelope> {
    const args = ["build"];
    if (options.expected) args.push("for", options.expected.groupPath, options.expected.projectName);
    for (const file of options.changedFiles ?? []) args.push("--changed", file);
    return this.call(args, { ...options, quiet: true });
  }

  simulatorStatus(options: CommandOptions): Promise<V1Envelope> { return this.call(["simulator", "status"], { ...options, quiet: true }); }
  simulatorConnect(options: CommandOptions): Promise<V1Envelope> {
    return this.call(["simulator", "connect"], options);
  }
  /** The simulator serves one project after another, so a program with another name is replaced. */
  simulatorDeploy(buildId: string, options: CommandOptions): Promise<V1Envelope> {
    return this.call(["simulator", "deploy", buildId, "--restart", "cold", "--method", "standard", "--if-program-name-differs", "replace"], options);
  }
  simulatorRun(restart: Restart, options: CommandOptions): Promise<V1Envelope> { return this.call(["simulator", "run", "--restart", restart], options); }
  simulatorHalt(options: CommandOptions): Promise<V1Envelope> { return this.call(["simulator", "halt"], options); }

  /** Reads the target of the open project. TaktAutomation contacts the PLC only when the user has allowed its address. */
  plcStatus(options: CommandOptions): Promise<V1Envelope> { return this.call(["plc", "status"], { ...options, quiet: true }); }
  plcDeploy(buildId: string, target: string, restart: Restart, replaceProgram: boolean, options: CommandOptions): Promise<V1Envelope> {
    return this.call(["plc", "deploy", buildId, "--target-address", target, "--restart", restart, "--method", "standard",
      ...(replaceProgram ? ["--if-program-name-differs", "replace"] : [])], options);
  }
  plcRun(target: string, restart: Restart, options: CommandOptions): Promise<V1Envelope> {
    return this.call(["plc", "run", "--target-address", target, "--restart", restart], options);
  }
  plcHalt(target: string, options: CommandOptions): Promise<V1Envelope> { return this.call(["plc", "halt", "--target-address", target], options); }

  private call(args: string[], options: CommandOptions): Promise<V1Envelope> {
    return this.run(this.withSelectors(args, options), options);
  }

  private withSelectors(args: string[], options: CommandOptions): string[] {
    const out = [...args];
    if (options.instance) out.push("--instance", options.instance);
    if (options.group) out.push("--group", options.group);
    const cliTimeout = options.cliTimeoutMs ?? this.defaults.cliTimeoutMs;
    if (cliTimeout !== undefined) out.push("--timeout", `${Math.max(1, Math.ceil(cliTimeout / 1000))}s`);
    return ["--json", ...out];
  }

  private run(args: string[], options: CommandOptions): Promise<V1Envelope> {
    const allArgs = args[0] === "--json" ? args : ["--json", ...args];
    const timeout = options.timeoutMs ?? this.defaults.timeoutMs!;
    return new Promise((resolve, reject) => {
      if (options.signal?.aborted) { reject(new AutomationError("TaktAutomation request aborted before start.", undefined, undefined, "aborted")); return; }
      const child = spawn(this.defaults.executable, allArgs, {
        cwd: this.defaults.cwd,
        env: { ...process.env, ...this.defaults.env },
        shell: false,
        windowsHide: true,
        stdio: ["ignore", "pipe", "pipe"],
      });
      this.children.add(child);
      let stdout = ""; let stderr = ""; let settled = false;
      child.stdout?.setEncoding("utf8");
      child.stderr?.setEncoding("utf8");
      let timer: NodeJS.Timeout;
      let removeAbort = () => {};
      const finish = (fn: () => void) => { if (settled) return; settled = true; clearTimeout(timer); removeAbort(); fn(); };
      const abort = () => { child.kill(); finish(() => reject(new AutomationError("Stopped waiting for TaktAutomation. Check Mosaic for the operation state.", undefined, undefined, "aborted"))); };
      timer = setTimeout(() => { child.kill(); finish(() => reject(new AutomationError("Waiting for TaktAutomation timed out. Check Mosaic for the operation state.", undefined, undefined, "timeout"))); }, timeout);
      child.stdout?.on("data", b => { stdout += String(b); });
      child.stderr?.on("data", b => {
        const text = String(b);
        stderr += text;
        if (!options.quiet) this.defaults.onStderr?.(text);
      });
      child.on("error", e => finish(() => reject(new AutomationError(e.message))));
      child.on("close", code => {
        this.children.delete(child);
        finish(() => {
          let envelope: V1Envelope;
          try { envelope = JSON.parse(stdout.trim()) as V1Envelope; }
          catch {
            reject(new AutomationError(`TaktAutomation returned invalid JSON${stderr ? `: ${stderr.trim()}` : ""}`, undefined, code ?? undefined));
            return;
          }
          if (!envelope || typeof envelope !== "object" || envelope.schemaVersion !== 1 || typeof envelope.ok !== "boolean" ||
              typeof envelope.command !== "string" || !("result" in envelope) || !("error" in envelope)) {
            reject(new AutomationError("TaktAutomation returned an invalid v1 envelope", envelope, code ?? undefined));
            return;
          }
          resolve(envelope);
        });
      });
      if (options.signal) {
        options.signal.addEventListener("abort", abort, { once: true });
        removeAbort = () => options.signal?.removeEventListener("abort", abort);
      }
    });
  }
}
