import * as path from "node:path";
import * as vscode from "vscode";
import { ancestorGroupFiles, loadMosaicGroup, MosaicProject, MosaicProjectGroup, projectsInFolder } from "../mosaic/project";
import { errorText } from "./errors";
import { LANGUAGE_TAKT } from "./ids";
import { isInside, pathKey, samePath } from "./paths";

export interface MosaicTarget { kind: "mosaic"; group: MosaicProjectGroup; project: MosaicProject; }
/** A .taktproj that no Mosaic project in the workspace compiles, or a single .takt file. */
export interface TaktTarget { kind: "takt"; file: string; }
export type Target = MosaicTarget | TaktTarget;

export const targetName = (target: Target): string => target.kind === "mosaic" ? target.project.name : path.basename(target.file);
export const targetKey = (target: Target): string => target.kind === "mosaic"
  ? `${pathKey(target.group.groupFile)}|${target.project.name.toLowerCase()}` : pathKey(target.file);

/**
 * All projects of the workspace. What a project can do follows from its own files: the .mpr group and its .plc and .mak
 * files, the taktFrontend hook, or a .taktproj on its own. No setting says that a workspace "is" one or the other.
 */
export class Projects implements vscode.Disposable {
  private readonly changed = new vscode.EventEmitter<void>();
  readonly onDidChange = this.changed.event;
  private groups = new Map<string, MosaicProjectGroup>();
  private taktFiles: string[] = [];
  readonly errors = new Map<string, string>();
  private readonly opened = new Set<string>();
  private readonly selectedInGroup = new Map<string, string>();
  private readonly folderProjects = new Map<string, string>();
  private recent?: string;
  private refreshId = 0;
  private timer?: NodeJS.Timeout;
  private readonly owned: vscode.Disposable[];

  constructor() {
    const watchers = ["**/*.{mpr,plc,mak,MPR,PLC,MAK}", "**/takt.automation.json", "**/*.taktproj"].map(glob => vscode.workspace.createFileSystemWatcher(glob));
    const queue = () => { clearTimeout(this.timer); this.timer = setTimeout(() => void this.refresh(), 250); };
    this.owned = [this.changed, vscode.workspace.onDidChangeWorkspaceFolders(queue),
      ...watchers.flatMap(watcher => [watcher, watcher.onDidCreate(queue), watcher.onDidChange(queue), watcher.onDidDelete(queue)])];
  }

  dispose(): void { clearTimeout(this.timer); this.owned.forEach(item => item.dispose()); }

  async refresh(): Promise<void> {
    const id = ++this.refreshId;
    const folders = (vscode.workspace.workspaceFolders ?? []).filter(folder => folder.uri.scheme === "file");
    const files = async (glob: string) => (await vscode.workspace.findFiles(glob)).filter(uri => uri.scheme === "file").map(uri => uri.fsPath);
    const [found, takt, ...ancestors] = await Promise.all([files("**/*.[mM][pP][rR]"), files("**/*.taktproj"), ...folders.map(folder => ancestorGroupFiles(folder.uri.fsPath))]);
    const direct = new Set([...found, ...this.opened].map(pathKey));
    const candidates = new Map([...ancestors.flat(), ...found, ...this.opened].map(file => [pathKey(file), file]));
    const loaded = await Promise.all([...candidates].map(async ([key, file]) => {
      try { return { key, file, group: await loadMosaicGroup(file) }; }
      catch (error) { return { key, file, error: errorText(error) }; }
    }));
    if (this.refreshId !== id) return;
    this.groups = new Map();
    this.errors.clear();
    this.folderProjects.clear();
    this.taktFiles = takt.sort((a, b) => a.localeCompare(b));
    for (const { key, file, group, error } of loaded) {
      if (error && direct.has(key)) this.errors.set(file, error);
      if (!group) continue;
      const members = [...new Set(folders.flatMap(folder => projectsInFolder(group, folder.uri.fsPath)))];
      if (direct.has(key) || members.length) this.groups.set(key, group);
      if (members.length === 1) this.folderProjects.set(key, members[0]!.name);
    }
    this.changed.fire();
  }

  async openGroup(file: string): Promise<void> {
    this.opened.add(file);
    await this.refresh();
    const group = this.groups.get(pathKey(file));
    const project = group && this.activeProject(group);
    if (group && project) this.select({ kind: "mosaic", group, project });
  }

  get mosaicGroups(): MosaicProjectGroup[] { return [...this.groups.values()]; }
  get mosaic(): MosaicTarget[] {
    return this.mosaicGroups.flatMap(group => group.projects.map(project => ({ kind: "mosaic" as const, group, project })));
  }
  /** Every .taktproj of the workspace, also those that a Mosaic project compiles. */
  get taktProjects(): readonly string[] { return this.taktFiles; }
  get takt(): TaktTarget[] {
    const mosaic = this.mosaic;
    return this.taktFiles.filter(file => !mosaic.some(target => ownsTaktProject(target.project, file))).map(file => ({ kind: "takt", file }));
  }
  get all(): Target[] { return [...this.mosaic, ...this.takt]; }

  select(target: Target): void {
    if (target.kind === "mosaic") this.selectedInGroup.set(pathKey(target.group.groupFile), target.project.name);
    this.recent = targetKey(target);
    this.changed.fire();
  }

  /** The chosen project of a group: by the user, by the opened folder, or the active one in Mosaic. */
  activeProject(group: MosaicProjectGroup): MosaicProject | undefined {
    const key = pathKey(group.groupFile);
    const named = (name: string | undefined) => name === undefined ? undefined : group.projects.find(project => project.name === name);
    return named(this.selectedInGroup.get(key)) ?? named(this.folderProjects.get(key)) ?? group.activeProject ?? (group.projects.length === 1 ? group.projects[0] : undefined);
  }

  /** Mosaic projects that compile this source, either listed in the .mak or lying in the project folder. */
  mosaicOf(file: string): MosaicTarget[] {
    const all = this.mosaic;
    const listed = all.filter(target => target.project.files.some(item => samePath(item.absolutePath, file)) ||
      (target.project.takt && samePath(target.project.takt.project, file)));
    return listed.length ? listed : all.filter(target => isInside(file, target.project.directory));
  }

  /** The project of the active editor for buttons and the status bar; undefined when it is not clear. */
  current(): Target | undefined {
    const recent = this.all.find(target => targetKey(target) === this.recent);
    const active: Target[] = [...this.mosaicGroups.flatMap(group => {
      const project = this.activeProject(group);
      return project ? [{ kind: "mosaic" as const, group, project }] : [];
    }), ...this.takt];
    const only = (targets: Target[]) => targets.length === 1 ? targets[0] : targets.find(target => recent && targetKey(target) === targetKey(recent));
    const document = vscode.window.activeTextEditor?.document;
    if (document?.uri.scheme !== "file") return recent ?? only(active);
    const file = document.uri.fsPath;
    const mosaic = this.mosaicOf(file);
    if (mosaic.length) return only(mosaic);
    const takt = this.takt;
    const exact = takt.find(target => samePath(target.file, file));
    if (exact) return exact;
    const near = nearest(takt.map(target => target.file), file);
    if (near.length) return only(near.map(name => ({ kind: "takt", file: name })));
    if (document.languageId === LANGUAGE_TAKT && !takt.length) return { kind: "takt", file };
    const folder = vscode.workspace.getWorkspaceFolder(document.uri);
    const inFolder = active.filter(target => folder && isInside(target.kind === "mosaic" ? target.group.groupFile : target.file, folder.uri.fsPath) ||
      folder && target.kind === "mosaic" && samePath(target.project.directory, folder.uri.fsPath));
    return only(inFolder.length ? inFolder : active);
  }

  async pick(targets: readonly Target[] = this.all): Promise<Target | undefined> {
    if (targets.length === 1) return targets[0];
    if (!targets.length) {
      void vscode.window.showInformationMessage(vscode.l10n.t("The workspace has no PLC project. Open a folder with a .mpr or .taktproj file."));
      return undefined;
    }
    const items = targets.map(target => ({
      label: targetName(target), target,
      description: vscode.workspace.asRelativePath(target.kind === "mosaic" ? target.group.groupFile : target.file, true),
    }));
    return (await vscode.window.showQuickPick(items, { placeHolder: vscode.l10n.t("Select a project"), matchOnDescription: true }))?.target;
  }
}

export function ownsTaktProject(project: MosaicProject, file: string): boolean {
  return project.takt ? samePath(project.takt.project, file) : isInside(file, project.directory);
}

/** The files whose folder is the closest one above `file`. */
export function nearest(candidates: readonly string[], file: string): string[] {
  const above = candidates.filter(item => isInside(file, path.dirname(item)));
  const longest = Math.max(...above.map(item => path.dirname(item).length));
  return above.filter(item => path.dirname(item).length === longest);
}
