import * as path from "node:path";
import * as vscode from "vscode";
import type { Diagnostics } from "../core/diagnostics";
import { UserError } from "../core/errors";
import { isInside, pathKey } from "../core/paths";
import { runTool } from "../core/process";
import { isTaktCode } from "../core/problems";
import type { MosaicTarget } from "../core/projects";
import { AutomationError, PendingBuildSources } from "./automation";
import { BuildMessage, formatMessage, parseMosaicL, toProblems } from "./messages";
import { Connection, matchesTarget, MosaicSession, RemoteProject, Step } from "./session";

const t = vscode.l10n.t;

interface BuildResult {
  buildId?: string;
  operationId?: string;
  outcome?: string;
  reason?: string;
  project?: RemoteProject;
  diagnostics?: { items: BuildMessage[] };
}

/** Builds Mosaic projects and gives their messages to the shared diagnostics. */
export class MosaicBuilder implements vscode.Disposable {
  private readonly saved = new PendingBuildSources();
  private readonly subscription = vscode.workspace.onDidSaveTextDocument(({ uri }) => {
    if (uri.scheme === "file") this.saved.save(pathKey(uri.fsPath), uri.fsPath);
  });

  constructor(private readonly session: MosaicSession, private readonly diagnostics: Diagnostics, private readonly output: vscode.OutputChannel) {}
  dispose(): void { this.subscription.dispose(); }

  /** Mosaic is needed for the K and L series and for build hooks. MosaicL compiles only Foxtrot 2. */
  usesMosaicL(target: MosaicTarget): boolean {
    return !this.session.available && vscode.workspace.isTrusted && !!this.session.compiler && target.project.cpu?.family === "F2" &&
      !target.project.hasHooks && !target.project.usesTakt;
  }

  /** Returns true after a successful build. */
  async build(target: MosaicTarget, signal: AbortSignal, step: Step, write: Step): Promise<boolean> {
    if (this.usesMosaicL(target)) return this.buildWithMosaicL(target, signal, write);
    return await this.session.perform(target, t("Building {0}", target.project.name), ["build"], signal, step,
      async connection => (await this.buildInMosaic(connection, write)).outcome === "succeeded") ?? false;
  }

  /** The build inside an operation that goes on with an upload. */
  async buildForUpload(connection: Connection, step: Step): Promise<string> {
    step(t("Building {0}", connection.target.project.name));
    const { outcome, buildId } = await this.buildInMosaic(connection, () => {});
    if (outcome !== "succeeded" || !buildId) throw new UserError(t("The build failed. See the Problems panel. Nothing was uploaded."));
    return buildId;
  }

  private async buildInMosaic({ client, target, options, verify }: Connection, write: Step): Promise<BuildResult> {
    const { project, group } = target;
    await this.save(target, options.signal);
    await verify();
    const sources = new Set(project.files.map(file => pathKey(file.absolutePath)));
    const changed = this.saved.capture(sources);
    const show = (line: string) => { this.output.appendLine(line); write(line); };
    this.output.appendLine(`\n${t("Building {0}", project.name)} · ${group.groupFile}`);
    const envelope = await client.build({
      ...options, expected: { groupPath: group.groupFile, projectName: project.name }, changedFiles: changed.changedFiles,
      cliTimeoutMs: 300_000, timeoutMs: 310_000,
    });
    const result = envelope.result as BuildResult | null;
    if (result?.project && !matchesTarget(result.project, target)) throw new AutomationError(t("The result belongs to another Mosaic project."), envelope);
    const messages = Array.isArray(result?.diagnostics?.items) ? result.diagnostics.items : [];
    messages.forEach(item => show(formatMessage(item)));
    if (envelope.error?.name === "Timeout" && result?.buildId) {
      throw new AutomationError(t("The build {0} is still running in Mosaic. It was not started again.", result.buildId), envelope);
    }
    if (!result?.outcome || result.outcome === "running" || (result.outcome === "succeeded" && !envelope.ok)) {
      throw new AutomationError(envelope.error?.message ?? t("Mosaic did not report the result of the build."), envelope);
    }
    const takt = project.files.filter(file => file.language === "takt").map(file => file.absolutePath);
    // Without a Takt message a failed build does not prove that the Takt compiler ran.
    const compiled = result.outcome === "succeeded" || messages.some(item => isTaktCode(String(item.code)));
    this.publish(target, messages, compiled ? takt : []);
    changed.finish(result.outcome);
    this.session.record(target, { build: { outcome: result.outcome, buildId: result.buildId } });
    if (result.outcome === "succeeded") show(t("Build succeeded: {0}", `${project.name} · ${result.buildId}`));
    else show(envelope.error?.message ?? [result.outcome, result.reason].filter(Boolean).join(" · "));
    return result;
  }

  private async buildWithMosaicL(target: MosaicTarget, signal: AbortSignal, write: Step): Promise<boolean> {
    const { project } = target;
    await this.save(target, signal);
    const files = project.files.map(file => file.absolutePath);
    const messages: BuildMessage[] = [];
    const args = ["-sl", "-ttr", "-epub", "-pub", path.basename(project.makFile)];
    write(`MosaicL ${args.join(" ")}`);
    const code = await runTool(this.session.compiler!, args, {
      cwd: project.directory, signal, encoding: "windows-1250", timeoutMs: 300_000,
      onLine: line => {
        write(line);
        const message = parseMosaicL(line, files);
        if (message) messages.push(message);
      },
    });
    this.publish(target, messages, []);
    this.session.record(target, { build: { outcome: code === 0 ? "succeeded" : "compileFailed" } });
    return code === 0;
  }

  private publish(target: MosaicTarget, messages: readonly BuildMessage[], takt: readonly string[]): void {
    const { project } = target;
    this.diagnostics.setRun(pathKey(project.plcFile), toProblems(project.directory, project.files.map(file => file.absolutePath), messages), takt);
  }

  private async save({ project }: MosaicTarget, signal?: AbortSignal): Promise<void> {
    if (project.warnings.length) throw new UserError(project.warnings.join("\n"));
    const sources = new Set(project.files.map(file => pathKey(file.absolutePath)));
    const dirty = () => vscode.workspace.textDocuments.filter(document => document.isDirty && document.uri.scheme === "file" &&
      (sources.has(pathKey(document.uri.fsPath)) || isInside(document.uri.fsPath, project.directory)));
    for (const document of dirty()) {
      signal?.throwIfAborted();
      if (!await document.save()) throw new UserError(t("{0} could not be saved.", path.basename(document.uri.fsPath)));
    }
    if (dirty().length) throw new UserError(t("A source has changed while the build was starting. Build again."));
    signal?.throwIfAborted();
  }
}
