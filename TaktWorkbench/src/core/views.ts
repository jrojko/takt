import * as path from "node:path";
import * as vscode from "vscode";
import type { MosaicSession } from "../mosaic/session";
import { settingId } from "./ids";
import { Projects, Target, targetKey } from "./projects";
import type { Origin, Tool } from "./tools";

const t = vscode.l10n.t;

export interface Row {
  label: string;
  children?: Row[];
  expanded?: boolean;
  description?: string;
  tooltip?: string;
  icon?: string;
  uri?: vscode.Uri;
  target?: Target;
  command?: vscode.Command;
}

export class Rows implements vscode.TreeDataProvider<Row>, vscode.Disposable {
  private readonly emitter = new vscode.EventEmitter<void>();
  readonly onDidChangeTreeData = this.emitter.event;
  constructor(private readonly roots: () => Row[] | Promise<Row[]>) {}
  refresh(): void { this.emitter.fire(); }
  dispose(): void { this.emitter.dispose(); }
  getChildren(row?: Row): Row[] | Promise<Row[]> { return row ? row.children ?? [] : this.roots(); }
  getTreeItem(row: Row): vscode.TreeItem {
    const state = !row.children?.length ? vscode.TreeItemCollapsibleState.None
      : row.expanded ? vscode.TreeItemCollapsibleState.Expanded : vscode.TreeItemCollapsibleState.Collapsed;
    const item = new vscode.TreeItem(row.label, state);
    item.description = row.description;
    item.contextValue = row.target && contextOf(row.target);
    item.command = row.command;
    item.tooltip = row.tooltip;
    if (row.uri) {
      item.resourceUri = row.uri;
      item.tooltip = row.uri.fsPath;
      item.command = { command: "vscode.open", title: "", arguments: [row.uri] };
    }
    if (row.icon) item.iconPath = new vscode.ThemeIcon(row.icon);
    return item;
  }
}

/** The menus in package.json decide by these words. */
export function contextOf(target: Target): string {
  if (target.kind === "takt") return "project takt";
  return `project mosaic ${target.project.target.kind}${target.project.takt ? " takt" : ""}`;
}

export function placeOf(target: Target): string | undefined {
  if (target.kind === "takt") return undefined;
  const place = target.project.target;
  return place.kind === "simulator" ? t("simulator") : place.kind === "plc" ? t("PLC {0}", place.address) : undefined;
}

const fileRow = (file: string, label = path.basename(file)): Row => ({ label, uri: vscode.Uri.file(file) });

export function projectRows(projects: Projects): Row[] {
  const current = projects.current();
  const isCurrent = (target: Target) => !!current && targetKey(target) === targetKey(current);
  const describe = (target: Target) => [placeOf(target), isCurrent(target) ? t("active") : undefined].filter(Boolean).join(" · ") || undefined;
  const rows = projects.mosaicGroups.map((group): Row => ({
    label: path.basename(group.groupFile), icon: "folder-library", expanded: true,
    description: vscode.workspace.asRelativePath(path.dirname(group.groupFile), true),
    children: group.projects.map((project): Row => {
      const target: Target = { kind: "mosaic", group, project };
      const files = (kind: string) => project.files.filter(file => file.kind === kind).map(file => fileRow(file.absolutePath, file.path));
      const section = (label: string, icon: string, children: Row[]): Row[] => children.length ? [{ label, icon, children }] : [];
      return {
        label: project.name, target, description: describe(target), icon: isCurrent(target) ? "pass-filled" : "project",
        children: [
          ...project.warnings.map((label): Row => ({ label, icon: "warning" })),
          { label: project.cpu?.label || project.plcType?.name || t("Unknown central unit"), icon: "circuit-board", children: [fileRow(project.plcFile)] },
          ...section(t("Sources"), "files", files("source")),
          ...section(t("Takt project"), "symbol-event", project.takt ? [fileRow(project.takt.project)] : []),
          ...section(t("Configuration"), "gear", [fileRow(project.makFile), ...files("configuration")]),
          ...section(t("Libraries"), "library", [...project.libraries.map(file => fileRow(file.absolutePath, file.path)), ...files("library")]),
          ...section(t("Generated"), "file-code", files("generated")),
          ...section(t("Build outputs"), "file-binary", files("artifact")),
        ],
      };
    }),
  }));
  rows.push(...projects.takt.map((target): Row => ({
    label: path.basename(target.file), target, description: [vscode.workspace.asRelativePath(path.dirname(target.file), true), describe(target)].filter(Boolean).join(" · "),
    icon: isCurrent(target) ? "pass-filled" : "symbol-event", children: [fileRow(target.file)],
  })));
  rows.push(...[...projects.errors].map(([file, error]): Row => ({ label: path.basename(file), icon: "error", description: error, uri: vscode.Uri.file(file) })));
  return rows;
}

export function toolRows(session: MosaicSession, projects: Projects, compiler: Tool | undefined, taktUsed: boolean): Row[] {
  const origins: Record<Origin, string> = {
    setting: t("from settings"), installation: t("from the Mosaic installation"), project: t("from the project"), path: t("from PATH"), development: t("development build"),
  };
  const row = (label: string, tool: Tool & { version?: string } | undefined, name: Parameters<typeof settingId>[0]): Row => ({
    label, icon: tool ? "tools" : "circle-slash", tooltip: tool?.path ?? t("Click to set the path."),
    description: tool ? [tool.version, origins[tool.origin]].filter(Boolean).join(" · ") : t("not found"),
    command: { command: "workbench.action.openSettings", title: "", arguments: [settingId(name)] },
  });
  const rows: Row[] = [];
  if (projects.mosaic.length) {
    rows.push(row("Mosaic", session.mosaic, "mosaicPath"), row("TaktAutomation", session.automation, "automationPath"));
    if (session.problem) rows.push({ label: session.problem, icon: "info" });
    else {
      const instance = session.instance;
      rows.push({
        label: "TaktBridge", icon: session.instances.length ? "plug" : "debug-disconnect",
        description: instance ? [instance.bridgeVersion, session.remote?.project?.projectName ?? t("No open project")].filter(Boolean).join(" · ")
          : session.instances.length ? t("{0} running Mosaics", session.instances.length) : t("Mosaic is not running"),
      });
    }
    const target = projects.current();
    const record = target?.kind === "mosaic" ? session.recordOf(target) : undefined;
    if (record?.build) rows.push({ label: t("Last build"), icon: record.build.outcome === "succeeded" ? "pass" : "error", description: record.build.buildId ?? record.build.outcome });
    if (record?.program) rows.push({ label: t("Uploaded program"), icon: "circuit-board", description: `${record.program.target} · ${record.program.state} · ${record.program.buildId}` });
  }
  if (taktUsed) rows.push(row(t("Takt compiler"), compiler, "compilerPath"));
  if (session.operation) rows.unshift({ label: session.operation, icon: "sync~spin" });
  return rows;
}
