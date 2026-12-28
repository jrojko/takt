import { execFile } from "node:child_process";
import { access } from "node:fs/promises";
import * as path from "node:path";
import * as vscode from "vscode";
import { PREFIX, setting, settingId } from "../core/ids";
import type { Projects } from "../core/projects";
import { findOnPath, Tool } from "../core/tools";

const executable = process.platform === "win32" ? "takt.exe" : "takt";
const exists = (file: string) => access(file).then(() => true, () => false);

/**
 * Finds the Takt compiler for a file. The setting wins; then the compiler that the build of the Mosaic project uses, so
 * that the editor and the build agree; then PATH. Without a compiler the Takt features are quiet.
 */
export class TaktCompiler implements vscode.Disposable {
  private readonly changed = new vscode.EventEmitter<void>();
  /** The compiler may be another one, so every result has to be computed again. */
  readonly onDidChange = this.changed.event;
  private known = new Map<string, Promise<boolean>>();
  private onPath?: Promise<string | undefined>;
  private readonly owned: vscode.Disposable[];

  constructor(private readonly context: vscode.ExtensionContext, private readonly projects: Projects) {
    const reset = () => { this.known = new Map(); this.onPath = undefined; this.changed.fire(); };
    this.owned = [this.changed, projects.onDidChange(reset), vscode.workspace.onDidGrantWorkspaceTrust(reset),
      vscode.workspace.onDidChangeConfiguration(event => { if (event.affectsConfiguration(settingId("compilerPath"))) reset(); })];
  }

  dispose(): void { this.owned.forEach(item => item.dispose()); }

  async find(file?: string): Promise<Tool | undefined> {
    if (!vscode.workspace.isTrusted) return undefined;
    const configured = vscode.workspace.getConfiguration(PREFIX).get<string>(setting.compilerPath, "").trim();
    if (configured) return path.isAbsolute(configured) && await this.exists(configured) ? { path: configured, origin: "setting" } : undefined;
    const owners = file ? this.projects.mosaicOf(file) : [];
    for (const { project } of [...owners, ...this.projects.mosaic]) {
      if (project.takt && await this.exists(project.takt.compiler)) return { path: project.takt.compiler, origin: "project" };
    }
    const onPath = await (this.onPath ??= findOnPath(executable, process.env.PATH));
    if (onPath) return { path: onPath, origin: "path" };
    if (this.context.extensionMode === vscode.ExtensionMode.Production) return undefined;
    const local = path.resolve(this.context.extensionPath, "../TaktCompiler/src/Takt.Cli/bin/Debug/net10.0", executable);
    return await this.exists(local) ? { path: local, origin: "development" } : undefined;
  }

  private exists(file: string): Promise<boolean> {
    let result = this.known.get(file);
    if (!result) this.known.set(file, result = exists(file));
    return result;
  }

  /** Sends JSON to an `editor-…` command and reads its JSON answer. Undefined when there is no compiler or no answer. */
  async query<T>(command: string, file: string | undefined, input: unknown, signal: AbortSignal, timeout = 10_000): Promise<T | undefined> {
    const compiler = await this.find(file);
    if (!compiler || signal.aborted) return undefined;
    return new Promise(resolve => {
      const child = execFile(compiler.path, [command], { signal, timeout, maxBuffer: 8 * 1024 * 1024, windowsHide: true }, (error, output) => {
        if (error) return resolve(undefined);
        try { resolve(JSON.parse(output) as T); } catch { resolve(undefined); }
      });
      child.stdin?.on("error", () => {}); // the compiler may end before it reads everything
      child.stdin?.end(JSON.stringify(input), "utf8");
    });
  }
}
