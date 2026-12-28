import * as path from "node:path";
import * as vscode from "vscode";
import type { Diagnostics } from "./core/diagnostics";
import { errorText, showError, UserError } from "./core/errors";
import { command, LANGUAGE_TAKT, PREFIX, VIEW_PROJECTS, VIEW_TOOLS } from "./core/ids";
import { samePath } from "./core/paths";
import { MosaicTarget, nearest, Projects, Target, targetName } from "./core/projects";
import { actionsOf, TaskAction, Tasks } from "./core/tasks";
import { placeOf, projectRows, Row, Rows, toolRows } from "./core/views";
import type { Restart } from "./mosaic/automation";
import { MosaicBuilder } from "./mosaic/build";
import { controlPlc, pickRestart, plcCapabilities, PlcStatus, requireUploadable, targetOf, uploadToPlc } from "./mosaic/plc";
import { resultOf } from "./mosaic/automation";
import { MosaicSession, plcControlVersion, runningOperation, Step } from "./mosaic/session";
import { controlSimulator, runInSimulator, simulatorCapabilities, simulatorState, SimulatorStatus } from "./mosaic/simulator";
import type { TaktCompiler } from "./takt/compiler";
import { GraphFeatures } from "./takt/graphFeatures";
import { TaktProjects } from "./takt/graphs";

const t = vscode.l10n.t;
/** What a command gets: a row of the tree, a file from a menu, or nothing. */
type Argument = Row | vscode.Uri | undefined;

/** Commands, the status bar and the views. Every kind of project goes through the same commands and tasks. */
export class Workbench implements vscode.Disposable {
  readonly session: MosaicSession;
  private readonly builder: MosaicBuilder;
  private readonly takt: TaktProjects;
  private readonly graph: GraphFeatures;
  private readonly tasks: Tasks;
  private readonly projectView: Rows;
  private readonly toolView: Rows;
  private readonly projectItem = vscode.window.createStatusBarItem(`${PREFIX}.project`, vscode.StatusBarAlignment.Left, 4);
  private readonly buildItem = vscode.window.createStatusBarItem(`${PREFIX}.build`, vscode.StatusBarAlignment.Left, 3);
  private readonly startItem = vscode.window.createStatusBarItem(`${PREFIX}.start`, vscode.StatusBarAlignment.Left, 2);
  private readonly compilerStatus = vscode.languages.createLanguageStatusItem(`${PREFIX}.compiler`, { language: LANGUAGE_TAKT });
  private readonly contexts = new Map<string, unknown>();
  private readonly owned: vscode.Disposable[];
  private disposed = false;

  constructor(context: vscode.ExtensionContext, private readonly projects: Projects, private readonly compiler: TaktCompiler, diagnostics: Diagnostics,
    private readonly output: vscode.OutputChannel) {
    this.session = new MosaicSession(output);
    this.builder = new MosaicBuilder(this.session, diagnostics, output);
    this.takt = new TaktProjects(context, compiler, diagnostics, output);
    this.graph = new GraphFeatures(context, this.takt, async project => { await this.guard(() => this.analyze(project)); });
    this.tasks = new Tasks(projects, (action, target, signal, write) => this.execute(action, target, signal, write));
    this.projectView = new Rows(() => projectRows(projects));
    this.toolView = new Rows(async () => toolRows(this.session, projects, await compiler.find(this.activeFile()), this.taktUsed()));
    this.projectItem.name = t("PLC project");
    this.projectItem.command = command("selectProject");
    this.buildItem.name = t("Build PLC project");
    this.buildItem.text = `$(tools) ${t("Build")}`;
    this.buildItem.command = command("build");
    this.startItem.name = t("Run or upload PLC program");
    this.compilerStatus.name = t("Takt compiler");

    const register = (name: string, body: (argument: Argument) => Promise<unknown>) =>
      vscode.commands.registerCommand(command(name), (argument: Argument) => this.guard(() => body(argument)));
    const update = () => this.update();
    this.owned = [
      this.session, this.builder, this.graph, this.takt, this.projectView, this.toolView, this.projectItem, this.buildItem, this.startItem, this.compilerStatus,
      vscode.window.registerTreeDataProvider(VIEW_PROJECTS, this.projectView), vscode.window.registerTreeDataProvider(VIEW_TOOLS, this.toolView),
      this.session.onDidChange(update), projects.onDidChange(update), compiler.onDidChange(update), vscode.window.onDidChangeActiveTextEditor(update),
      vscode.workspace.onDidGrantWorkspaceTrust(() => this.session.refresh()),
      vscode.workspace.onDidChangeConfiguration(event => {
        if (event.affectsConfiguration(`${PREFIX}.mosaic`) || event.affectsConfiguration(`${PREFIX}.automation`)) void this.session.refresh();
      }),
      register("openGroup", () => this.openGroup()),
      register("selectProject", argument => this.selectProject(argument)),
      register("setActive", argument => this.selectProject(argument)),
      register("refresh", () => this.refresh()),
      register("openInMosaic", async argument => { const target = await this.mosaicTarget(argument); if (target) await this.openInMosaic(target); }),
      register("build", argument => this.start("build", argument)),
      register("check", argument => this.start("check", argument)),
      register("run", async argument => { const target = await this.mosaicTarget(argument, "simulator"); if (target) await this.run(target); }),
      register("simulatorHalt", argument => this.control(argument, "halt")),
      register("simulatorRestart", argument => this.control(argument)),
      register("plcHalt", argument => this.controlPlc(argument, "halt")),
      register("plcRestart", argument => this.controlPlc(argument)),
      register("upload", async argument => { const target = await this.mosaicTarget(argument, "plc"); if (target) await this.upload(target); }),
      register("showStatus", async argument => { const target = await this.mosaicTarget(argument); if (target) await this.showStatus(target); }),
      register("showDependencyGraph", argument => this.showGraph(argument)),
      register("showOutput", async () => this.output.show(true)),
    ];
    update();
  }

  dispose(): void { this.disposed = true; this.owned.forEach(item => item.dispose()); }

  async refresh(): Promise<void> {
    await this.projects.refresh();
    // Without a Mosaic project there is nothing to look for.
    if (this.projects.mosaic.length) await this.session.refresh();
  }

  private async guard(body: () => Promise<unknown>): Promise<void> {
    try { await body(); }
    catch (error) {
      if (error instanceof Error && error.name === "AbortError") return;
      this.output.appendLine(errorText(error));
      await showError(error);
    }
  }

  // --- the project of a command ---

  private activeFile(): string | undefined {
    const uri = vscode.window.activeTextEditor?.document.uri;
    return uri?.scheme === "file" ? uri.fsPath : undefined;
  }

  private async target(argument: Argument, accept: (target: Target) => boolean = () => true): Promise<Target | undefined> {
    if (argument && "target" in argument && argument.target) return argument.target;
    const file = argument instanceof vscode.Uri ? argument.fsPath : undefined;
    if (file) {
      const owners: Target[] = this.projects.mosaicOf(file).filter(accept);
      if (owners.length) return this.projects.pick(owners);
      if (/\.takt(proj)?$/i.test(file)) return { kind: "takt", file };
    }
    const current = this.projects.current();
    if (current && accept(current)) return current;
    return this.projects.pick(this.projects.all.filter(accept));
  }

  private async mosaicTarget(argument: Argument, place?: "simulator" | "plc"): Promise<MosaicTarget | undefined> {
    const target = await this.target(argument, item => item.kind === "mosaic" && (!place || item.project.target.kind === place));
    if (!target) return undefined;
    if (target.kind !== "mosaic" || place && target.project.target.kind !== place) {
      throw new UserError(place === "plc" ? t("The project is not set to a PLC with a fixed IP address.") : t("The project is not set to the simulator."));
    }
    return target;
  }

  /** The Takt project to analyze: the linked one, the owners of the source, or the source alone. */
  private async taktInput(argument: Argument): Promise<string | undefined> {
    if (argument && "target" in argument && argument.target) return argument.target.kind === "takt" ? argument.target.file : argument.target.project.takt?.project;
    const document = vscode.window.activeTextEditor?.document;
    const file = argument instanceof vscode.Uri ? argument.fsPath : this.activeFile();
    if (file && /\.taktproj$/i.test(file)) return file;
    const known = this.projects.taktProjects;
    if (file && (/\.takt$/i.test(file) || !argument && document?.languageId === LANGUAGE_TAKT)) {
      const owners = await this.compiler.query<string[]>("editor-projects", file, { filePath: file, projects: known }, new AbortController().signal);
      const linked = this.projects.mosaicOf(file).flatMap(({ project }) => project.takt ? [project.takt.project] : []);
      const candidates = owners?.length ? owners : owners ? [] : nearest(known, file);
      if (!candidates.length) return file;
      return candidates.length > 1 ? candidates.find(item => linked.some(other => samePath(item, other))) ?? await this.pickTakt(candidates) : candidates[0];
    }
    const current = this.projects.current();
    if (current?.kind === "takt") return current.file;
    if (current?.project.takt) return current.project.takt.project;
    if (!known.length) throw new UserError(t("Open a Takt source or a folder with a .taktproj file."));
    return this.pickTakt(known);
  }

  private async pickTakt(files: readonly string[]): Promise<string | undefined> {
    if (files.length === 1) return files[0];
    const items = files.map(file => ({ label: path.basename(file), description: vscode.workspace.asRelativePath(file, true), file }));
    return (await vscode.window.showQuickPick(items, { placeHolder: t("Select the Takt project") }))?.file;
  }

  // --- build and check ---

  private async start(action: TaskAction, argument: Argument): Promise<void> {
    let target: Target | undefined;
    if (action === "check") {
      const file = await this.taktInput(argument);
      target = file ? { kind: "takt", file } : undefined;
    } else target = await this.target(argument, item => actionsOf(item).includes("build"));
    if (!target) return;
    if (this.session.operation && target.kind === "mosaic") throw new UserError(t("Another operation is running: {0}", this.session.operation));
    await vscode.tasks.executeTask(this.tasks.create(action, target));
  }

  /** The body of every task. */
  private async execute(action: TaskAction, target: Target, signal: AbortSignal, write: (line: string) => void): Promise<boolean> {
    try {
      let success: boolean;
      if (target.kind === "mosaic" && action === "build") success = await this.builder.build(target, signal, write, write);
      else {
        const file = target.kind === "takt" ? target.file : target.project.takt!.project;
        success = await this.takt.run(action, file, signal, write);
      }
      if (!success && !signal.aborted) await vscode.commands.executeCommand("workbench.panel.markers.view.focus");
      return success;
    } catch (error) {
      if (signal.aborted) {
        this.output.appendLine(target.kind === "mosaic" ? t("The waiting has ended. An operation that Mosaic has accepted goes on.") : t("The task was cancelled."));
        return false;
      }
      void showError(error);
      throw error;
    }
  }

  private async analyze(project: string): Promise<void> {
    await vscode.window.withProgress({ location: vscode.ProgressLocation.Window, title: t("Checking {0}", path.basename(project)) },
      () => this.takt.run("check", project, new AbortController().signal, () => {}));
  }

  private async showGraph(argument: Argument): Promise<void> {
    const editor = argument ? undefined : vscode.window.activeTextEditor;
    const declaration = editor && this.graph.selectionAt(editor.document, editor.selection.active);
    const project = declaration?.project ?? await this.taktInput(argument);
    if (!project) return;
    this.graph.show(project, { nodes: declaration?.nodes });
    const state = this.takt.state(project);
    if (!state.running && (!state.graph || state.stale)) await this.analyze(project);
  }

  // --- Mosaic ---

  private async openGroup(): Promise<void> {
    const files = await vscode.window.showOpenDialog({ canSelectMany: false, filters: { [t("Mosaic project group")]: ["mpr"] }, title: t("Open Project Group") });
    if (!files?.[0]) return;
    await this.projects.openGroup(files[0].fsPath);
    await this.session.refresh();
  }

  private async selectProject(argument: Argument): Promise<void> {
    const target = argument && "target" in argument && argument.target ? argument.target : await this.projects.pick();
    if (target) this.projects.select(target);
  }

  /** An operation with a notification. Cancelling ends only the waiting. */
  private async withProgress<T>(target: MosaicTarget, body: (signal: AbortSignal, step: Step) => Promise<T>): Promise<T | undefined> {
    return vscode.window.withProgress({ location: vscode.ProgressLocation.Notification, title: target.project.name, cancellable: true }, async (progress, token) => {
      const abort = new AbortController();
      token.onCancellationRequested(() => abort.abort());
      try { return await body(abort.signal, message => progress.report({ message })); }
      catch (error) {
        if (!abort.signal.aborted) {
          const operation = runningOperation(error);
          if (operation) throw new UserError(t("Mosaic is still working on the operation {0}. It was not started again.", operation));
          throw error;
        }
        this.output.appendLine(t("The waiting has ended. An operation that Mosaic has accepted goes on."));
        return undefined;
      }
    });
  }

  private async openInMosaic(target: MosaicTarget): Promise<void> {
    await this.withProgress(target, (signal, step) => this.session.perform(target, t("Opening {0} in Mosaic", target.project.name), [], signal, step, async () => {}));
    this.projects.select(target);
  }

  private async run(target: MosaicTarget): Promise<void> {
    this.projects.select(target);
    const buildId = await this.withProgress(target, (signal, step) => this.session.perform(target, t("Preparing the simulator"), simulatorCapabilities, signal, step,
      connection => runInSimulator(connection, () => this.builder.buildForUpload(connection, step), step)));
    if (!buildId) return;
    this.session.record(target, { program: { buildId, target: t("simulator"), state: "RUN" } });
    this.report(t("{0} runs in the simulator.", target.project.name));
  }

  private async control(argument: Argument, action?: "halt"): Promise<void> {
    const target = await this.mosaicTarget(argument, "simulator");
    if (!target) return;
    const chosen: Restart | "halt" | undefined = action ?? await pickRestart(t("Start the program in the simulator"), true);
    if (!chosen) return;
    await this.session.read(target, chosen === "halt" ? t("Stopping the simulator") : t("Starting the simulator"), "simulator", connection => controlSimulator(connection, chosen));
    this.recordState(target, chosen === "halt" ? "HALT" : "RUN");
    this.report(chosen === "halt" ? t("The simulator is in HALT.") : t("The simulator is in RUN."));
  }

  private async controlPlc(argument: Argument, action?: "halt"): Promise<void> {
    const target = await this.mosaicTarget(argument, "plc");
    if (!target) return;
    this.session.requireVersion(plcControlVersion);
    const done = await this.session.read(target, action ? t("Stopping the PLC") : t("Starting the program in the PLC"), "plc.deploy", connection =>
      controlPlc(connection, target.group.groupFile, async address => action ?? await pickRestart(t("Start the program in the PLC {0}", address), true)));
    if (!done) return;
    this.recordState(target, done.state);
    this.report(t("The PLC {0} is in {1}.", done.target, done.state));
  }

  /** The program that this window uploaded stays the same, only its mode has changed. */
  private recordState(target: MosaicTarget, state: string): void {
    const program = this.session.recordOf(target)?.program;
    if (program) this.session.record(target, { program: { ...program, state } });
  }

  private async upload(target: MosaicTarget): Promise<void> {
    this.projects.select(target);
    const { project, group } = target;
    const done = await this.withProgress(target, (signal, step) => this.session.perform(target, t("Preparing the upload to the PLC"), plcCapabilities, signal, step, async connection => {
      step(t("Checking the PLC"));
      const plc = requireUploadable(resultOf<PlcStatus>(await connection.client.plcStatus({ ...connection.options, timeoutMs: 60_000 })));
      const buildId = await this.builder.buildForUpload(connection, step);
      await connection.focusEditor();
      const restart = await pickRestart(t("Upload to PLC {0}", plc.target), false);
      if (!restart) return undefined;
      const result = await uploadToPlc(connection, { buildId, program: project.name, group: group.groupFile, ...plc, restart }, step);
      return result && { ...result, buildId, address: plc.target };
    }));
    if (!done) return;
    this.session.record(target, { program: { buildId: done.buildId, target: done.address, state: done.state } });
    this.report(t("{0} was uploaded to the PLC {1}. State: {2}.", project.name, done.address, done.state));
  }

  private async showStatus(target: MosaicTarget): Promise<void> {
    const { project } = target;
    const text = await this.session.read(target, t("Reading the state"), project.target.kind === "plc" ? "plc.deploy" : "simulator", async ({ client, options }) => {
      if (project.target.kind === "plc") {
        const status = resultOf<PlcStatus>(await client.plcStatus(options));
        const address = targetOf(status) ?? project.target.address;
        if (!status.targetAllowed) return t("PLC {0}: not allowed in TaktAutomation, so it was not contacted.", address);
        return t("PLC {0}: {1}, {2}", address, status.ident ?? t("does not answer"), (status.state ?? "?").toUpperCase());
      }
      const status = resultOf<SimulatorStatus>(await client.simulatorStatus(options));
      return [t("Simulator: {0}", simulatorState(status)), status.lastDeploy?.buildId].filter(Boolean).join(" · ");
    });
    if (text) this.report(`${project.name} · ${text}`);
  }

  private report(message: string): void {
    this.output.appendLine(message);
    void vscode.window.showInformationMessage(message);
  }

  // --- what the user sees ---

  private taktUsed(): boolean {
    return this.projects.taktProjects.length > 0 || this.projects.mosaic.some(target => target.project.usesTakt) ||
      vscode.workspace.textDocuments.some(document => document.languageId === LANGUAGE_TAKT);
  }

  private setContext(name: string, value: unknown): void {
    if (this.contexts.get(name) === value) return;
    this.contexts.set(name, value);
    void vscode.commands.executeCommand("setContext", command(name), value);
  }

  private update(): void {
    if (this.disposed) return;
    const trusted = vscode.workspace.isTrusted;
    const targets = this.projects.all;
    const target = this.projects.current();
    const mosaic = target?.kind === "mosaic" ? target.project : undefined;
    const { operation } = this.session;
    this.setContext("hasMosaic", trusted && targets.some(item => item.kind === "mosaic"));
    this.setContext("hasSimulator", trusted && targets.some(item => item.kind === "mosaic" && item.project.target.kind === "simulator"));
    this.setContext("hasPlc", trusted && targets.some(item => item.kind === "mosaic" && item.project.target.kind === "plc"));
    this.setContext("hasTakt", trusted && this.taktUsed());
    this.setContext("canBuild", trusted && targets.some(item => actionsOf(item).includes("build")));
    this.setContext("hasProjects", targets.length > 0 || this.projects.errors.size > 0);

    if (operation) this.projectItem.text = `$(sync~spin) ${operation}`;
    else this.projectItem.text = `$(circuit-board) ${target ? [targetName(target), placeOf(target)].filter(Boolean).join(" · ") : t("Select PLC project")}`;
    this.projectItem.tooltip = target ? [target.kind === "mosaic" ? target.group.groupFile : target.file, t("Click to select another project.")].join("\n") : undefined;
    visible(this.projectItem, targets.length > 0 || !!target);
    this.buildItem.tooltip = target && t("Build {0}", targetName(target));
    visible(this.buildItem, trusted && !operation && !!target && actionsOf(target).includes("build"));
    if (mosaic?.target.kind === "plc") {
      this.startItem.text = `$(cloud-upload) ${t("Upload to PLC…")}`;
      this.startItem.tooltip = t("Upload {0} to the real PLC {1}. You confirm it first.", mosaic.name, mosaic.target.address);
      this.startItem.command = command("upload");
    } else {
      this.startItem.text = `$(play) ${t("Run in Simulator")}`;
      this.startItem.tooltip = mosaic && t("Build {0}, upload it to the simulator and run it", mosaic.name);
      this.startItem.command = command("run");
    }
    visible(this.startItem, trusted && !operation && !!mosaic && mosaic.target.kind !== "other");
    this.projectView.refresh();
    this.toolView.refresh();
    void this.updateCompilerStatus();
  }

  /** A missing compiler is only shown beside the language of a Takt file; it never opens a message by itself. */
  private async updateCompilerStatus(): Promise<void> {
    const tool = await this.compiler.find(this.activeFile());
    if (this.disposed) return;
    this.compilerStatus.text = tool ? t("Takt compiler") : t("Takt compiler not found");
    this.compilerStatus.detail = tool?.path ?? t("Editing works. Checks, completion and builds need the compiler.");
    this.compilerStatus.severity = tool ? vscode.LanguageStatusSeverity.Information : vscode.LanguageStatusSeverity.Warning;
    this.compilerStatus.command = tool ? undefined : { command: "workbench.action.openSettings", title: t("Set the Path"), arguments: [`${PREFIX}.takt.compilerPath`] };
  }
}

function visible(item: vscode.StatusBarItem, show: boolean): void { if (show) item.show(); else item.hide(); }
