import * as path from "node:path";
import * as vscode from "vscode";
import { errorText } from "./errors";
import { CATEGORY, TASK_TYPE } from "./ids";
import { samePath } from "./paths";
import { Projects, Target, targetName } from "./projects";

const t = vscode.l10n.t;
export type TaskAction = "build" | "check";
/** `project` is a .plc, .mpr, .taktproj or .takt file, relative to the workspace folder. */
interface Definition extends vscode.TaskDefinition { action: TaskAction; project: string; }
export type RunAction = (action: TaskAction, target: Target, signal: AbortSignal, write: (line: string) => void) => Promise<boolean>;

export function actionsOf(target: Target): TaskAction[] {
  if (target.kind === "takt") return /\.taktproj$/i.test(target.file) ? ["build", "check"] : ["check"];
  return target.project.takt ? ["build", "check"] : ["build"];
}

/**
 * One kind of task for every project. The command Build and Check run the same tasks as tasks.json.
 * The provider is never disposed: extensions end only with their process, and VS Code has closed the connection to the window
 * by then, so it would only write "Canceled" to its log.
 */
export class Tasks {
  constructor(private readonly projects: Projects, private readonly run: RunAction) {
    vscode.tasks.registerTaskProvider(TASK_TYPE, {
      provideTasks: async () => {
        if (!vscode.workspace.isTrusted) return [];
        if (!projects.all.length) await projects.refresh();
        return projects.all.flatMap(target => actionsOf(target).map(action => this.create(action, target)));
      },
      resolveTask: task => this.wrap(task.definition as Definition, task.scope ?? vscode.TaskScope.Workspace, task.name),
    });
  }

  create(action: TaskAction, target: Target): vscode.Task {
    const file = target.kind === "mosaic" ? target.project.plcFile : target.file;
    const folder = vscode.workspace.getWorkspaceFolder(vscode.Uri.file(file));
    const project = folder ? path.relative(folder.uri.fsPath, file).split(path.sep).join("/") : file;
    const name = action === "build" ? t("Build {0}", targetName(target)) : t("Check {0}", targetName(target));
    return this.wrap({ type: TASK_TYPE, action, project }, folder ?? vscode.TaskScope.Workspace, name, target);
  }

  private wrap(definition: Definition, scope: vscode.TaskScope | vscode.WorkspaceFolder, name: string, target?: Target): vscode.Task {
    const task = new vscode.Task(definition, scope, name, CATEGORY, new vscode.CustomExecution(async resolved => {
      const { action, project } = resolved as Definition;
      return new ActionTerminal(async (signal, write) => {
        const chosen = target ?? await this.find(project, typeof scope === "object" ? scope : undefined);
        if (!actionsOf(chosen).includes(action)) throw new Error(t("The task cannot run this action for {0}.", targetName(chosen)));
        return this.run(action, chosen, signal, write);
      });
    }));
    if (definition.action === "build") task.group = vscode.TaskGroup.Build;
    task.presentationOptions = { reveal: vscode.TaskRevealKind.Never, focus: false, showReuseMessage: false };
    return task;
  }

  private async find(project: string | undefined, folder: vscode.WorkspaceFolder | undefined): Promise<Target> {
    if (!project) throw new Error(t("Set the project of the task to a .plc, .mpr, .taktproj or .takt file."));
    if (!folder && !path.isAbsolute(project)) throw new Error(t("A task outside a workspace folder needs an absolute path of the project."));
    const file = path.resolve(folder?.uri.fsPath ?? "", project);
    await this.projects.refresh();
    if (/\.takt(proj)?$/i.test(file)) return { kind: "takt", file };
    const group = this.projects.mosaicGroups.find(item => samePath(item.groupFile, file));
    const active = group && this.projects.activeProject(group);
    if (group && active) return { kind: "mosaic", group, project: active };
    const target = this.projects.mosaic.find(item => samePath(item.project.plcFile, file));
    if (!target) throw new Error(t("The project {0} was not found.", file));
    return target;
  }
}

class ActionTerminal implements vscode.Pseudoterminal {
  private readonly written = new vscode.EventEmitter<string>();
  private readonly closed = new vscode.EventEmitter<number>();
  private readonly abort = new AbortController();
  readonly onDidWrite = this.written.event;
  readonly onDidClose = this.closed.event;

  constructor(private readonly body: (signal: AbortSignal, write: (line: string) => void) => Promise<boolean>) {}

  open(): void { void this.execute(); }
  close(): void { this.abort.abort(); }

  private async execute(): Promise<void> {
    const write = (line: string) => this.written.fire(`${line.replaceAll("\n", "\r\n")}\r\n`);
    let success = false;
    try { success = await this.body(this.abort.signal, write); }
    catch (error) { write(errorText(error)); }
    this.closed.fire(success ? 0 : 1);
  }
}
