import { access, readdir, readFile } from "node:fs/promises";
import * as path from "node:path";
import { TextDecoder } from "node:util";
import { pathKey } from "../core/paths";
import { readTaktLinks, TaktLink } from "./automationConfig";

/** Where the project runs, from [PlcSelection] of the .PLC file. */
export type ProjectTarget = { kind: "simulator" } | { kind: "plc"; address: string } | { kind: "other" };

/** A file explicitly referenced by a Mosaic project's .mak file. */
export interface MosaicProjectFile {
  path: string;
  absolutePath: string;
  kind: "source" | "library" | "generated" | "configuration" | "artifact";
  language: "st" | "mos" | "takt" | "other";
  generated: boolean;
  automatic: boolean;
}

export interface MosaicLibrary {
  path: string;
  absolutePath: string;
}

export interface MosaicProject {
  name: string;
  directory: string;
  plcFile: string;
  target: ProjectTarget;
  /** The project uses Takt: a .takt file in the .mak or a taktFrontend hook. */
  usesTakt: boolean;
  /** From the taktFrontend hook in takt.automation.json. */
  takt?: TaktLink;
  /** The configuration of build hooks. Only TaktAutomation runs them. */
  hasHooks: boolean;
  makFile: string;
  active: boolean;
  /** From `#useoption CPM` in the .mak. */
  cpu?: { code: number; family: "K" | "L" | "F2" | "unknown"; label?: string };
  /** Values from [TypeOfPLC], retained as data rather than interpreted beyond Range. */
  plcType?: { range?: number; name?: string };
  files: MosaicProjectFile[];
  libraries: MosaicLibrary[];
  warnings: string[];
}

export interface MosaicProjectGroup {
  groupFile: string;
  directory: string;
  projects: MosaicProject[];
  activeProject?: MosaicProject;
}

/** Group members whose controllers belong to the folder opened in VS Code. */
export function projectsInFolder(group: MosaicProjectGroup, folder: string): MosaicProject[] {
  return group.projects.filter(project => pathKey(project.directory) === pathKey(folder));
}

/** Find groups directly beside either of the two parent folders above a project folder. */
export async function ancestorGroupFiles(folder: string): Promise<string[]> {
  const projectFiles = await readdir(folder, { withFileTypes: true }).catch(() => []);
  if (!projectFiles.some(file => file.isFile() && /\.plc$/i.test(file.name))) return [];
  const files: string[] = [];
  let directory = folder;
  for (let depth = 0; depth < 2; depth++) {
    directory = path.dirname(directory);
    if (directory === path.dirname(directory)) break;
    try {
      for (const file of await readdir(directory, { withFileTypes: true })) {
        if (file.isFile() && /\.mpr$/i.test(file.name)) files.push(path.join(directory, file.name));
      }
    } catch { /* An unreadable ancestor simply has no discoverable group. */ }
  }
  return files;
}

const cp1250 = new TextDecoder("windows-1250");

export function decodeMosaicText(bytes: Uint8Array): string {
  // Mosaic normally writes Windows-1250, but accept an explicit UTF-8 BOM for
  // hand-authored/test files without changing the default legacy decoding.
  const encoding = bytes.length >= 3 && bytes[0] === 0xef && bytes[1] === 0xbb && bytes[2] === 0xbf
    ? new TextDecoder("utf-8")
    : cp1250;
  return encoding.decode(bytes).replace(/^\uFEFF/, "");
}

async function readText(file: string): Promise<string> {
  return decodeMosaicText(await readFile(file));
}

function unquote(value: string): string {
  const trimmed = value.trim();
  return trimmed.startsWith("\"") && trimmed.endsWith("\"")
    ? trimmed.slice(1, -1).replace(/""/g, "\"")
    : trimmed;
}

function languageFor(file: string): MosaicProjectFile["language"] {
  switch (path.extname(file).toLowerCase()) {
    case ".st": return "st";
    case ".mos": return "mos";
    case ".takt": return "takt";
    default: return "other";
  }
}

function classify(file: string, automatic: boolean): MosaicProjectFile["kind"] {
  const ext = path.extname(file).toLowerCase();
  const lower = file.toLowerCase().replaceAll("\\", "/");
  if (ext === ".mlb") return "library";
  if (automatic || lower.split("/").includes("sysgen") || /\.(mas|p2x|map|pub|pux|exp)$/.test(ext)) return "generated";
  if ([".mcf", ".hwc", ".hwn", ".cfg", ".xml"].includes(ext)) return "configuration";
  if ([".prg", ".pch", ".nex", ".mwb", ".dsk"].includes(ext)) return "artifact";
  return "source";
}

function makeFile(root: string, file: string, automatic = false): MosaicProjectFile {
  const normalized = file.replaceAll("\\", "/");
  const kind = classify(normalized, automatic);
  return {
    path: normalized,
    absolutePath: path.resolve(root, normalized),
    kind,
    language: languageFor(normalized),
    generated: kind === "generated",
    automatic,
  };
}

function dedupeFiles(files: MosaicProjectFile[]): MosaicProjectFile[] {
  const seen = new Set<string>();
  return files.filter(file => {
    const key = file.path.toLowerCase();
    if (seen.has(key)) return false;
    seen.add(key);
    return true;
  });
}

async function resolveExistingPath(file: string): Promise<string> {
  try {
    await access(file);
    return file;
  } catch {
    const directory = path.dirname(file);
    const wanted = path.basename(file).toLowerCase();
    try {
      const match = (await readdir(directory)).find(name => name.toLowerCase() === wanted);
      return match ? path.join(directory, match) : file;
    } catch {
      return file;
    }
  }
}

function parseIni(textValue: string): Map<string, Map<string, string>> {
  const sections = new Map<string, Map<string, string>>();
  let section = new Map<string, string>();
  sections.set("", section);
  for (const raw of textValue.split(/\r?\n/)) {
    const line = raw.trim();
    if (!line || line.startsWith(";") || line.startsWith("#")) continue;
    const sectionMatch = /^\[([^\]]+)\]$/.exec(line);
    if (sectionMatch) {
      section = new Map<string, string>();
      sections.set(sectionMatch[1].toLowerCase(), section);
      continue;
    }
    const eq = line.indexOf("=");
    if (eq > 0) section.set(line.slice(0, eq).trim().toLowerCase(), unquote(line.slice(eq + 1)));
  }
  return sections;
}

function parseMak(root: string, makText: string): { files: MosaicProjectFile[]; libraries: MosaicLibrary[]; cpu?: MosaicProject["cpu"] } {
  const files: MosaicProjectFile[] = [];
  const libraries: MosaicLibrary[] = [];
  let cpu: MosaicProject["cpu"];
  for (const raw of makText.split(/\r?\n/)) {
    const line = raw.trim();
    const cpuMatch = /^#useoption\s+CPM\s*=\s*(\d+)\s*(?:;\s*(.*))?$/i.exec(line);
    if (cpuMatch) {
      const code = Number(cpuMatch[1]);
      const label = cpuMatch[2]?.trim();
      cpu = { code, label, family: code === 9 ? "K" : code === 10 ? "L" : code === 11 ? "F2" : "unknown" };
      continue;
    }
    if (/^#endlibs\b/i.test(line)) continue;
    const libraryMatch = /^#uselib\s+(.+?)(?:\s*;.*)?$/i.exec(line);
    if (libraryMatch) {
      const libraryPath = unquote(libraryMatch[1]).replaceAll("\\", "/");
      libraries.push({ path: libraryPath, absolutePath: path.resolve(root, libraryPath) });
      continue;
    }
    const sourceMatch = /^#usefile\s+(?:"([^"]+)"|'([^']+)'|(\S+))(?:\s*,\s*([^;]+?))?\s*(?:;.*)?$/i.exec(line);
    if (sourceMatch) {
      const automatic = sourceMatch[4]?.trim().replace(/^['"]|['"]$/g, "").toLowerCase() === "auto";
      files.push(makeFile(root, sourceMatch[1] ?? sourceMatch[2] ?? sourceMatch[3], automatic));
      continue;
    }
    // Do not infer semantics from arbitrary directives or comments.
  }
  return { files: dedupeFiles(files), libraries, cpu };
}

/**
 * TaktAutomation decides again before every operation from its own reading of the file and from the memory of Mosaic.
 * This is only for showing the target and choosing the command.
 */
function targetOf(selection: Map<string, string> | undefined): ProjectTarget {
  const value = (name: string) => selection?.get(name);
  if (value("connection") === "3" && value("mosaicplc") === "1") return { kind: "simulator" };
  if (value("connection") === "2" && value("mosaicplc") !== "1" && value("isdyn") !== "1") {
    const address = value("ipaddr");
    if (address && /^\d{1,3}(\.\d{1,3}){3}$/.test(address)) {
      const port = value("altport") === "1" ? value("udpport") : undefined;
      return { kind: "plc", address: port && port !== "61682" ? `${address}:${port}` : address };
    }
  }
  return { kind: "other" };
}

async function parseProject(root: string, groupFile: string, projectName: string, plcRelative: string, active: boolean): Promise<MosaicProject> {
  const warnings: string[] = [];
  const readMetadata = async (file: string): Promise<string> => {
    try { return await readText(file); }
    catch (error) {
      warnings.push(`Cannot read ${path.basename(file)} (${(error as NodeJS.ErrnoException).code ?? "error"})`);
      return "";
    }
  };
  const directory = path.resolve(root, path.dirname(plcRelative));
  const plcFile = await resolveExistingPath(path.resolve(root, plcRelative));
  const makFile = await resolveExistingPath(path.join(directory, `${projectName}.mak`));
  const [plcText, makText] = await Promise.all([readMetadata(plcFile), readMetadata(makFile)]);
  const ini = parseIni(plcText);
  const type = ini.get("typeofplc");
  const rangeValue = type?.get("range");
  const range = rangeValue ? /^\s*(\d+)/.exec(rangeValue) : undefined;
  const mak = parseMak(directory, makText);
  const files = [...mak.files];
  // Linker/generator outputs are not #usefile inputs. Include only the well-known
  // output area and project artefacts, never arbitrary files in the project tree.
  const sysgen = path.join(directory, "Sysgen");
  try {
    for (const entry of await readdir(sysgen, { withFileTypes: true })) {
      if (entry.isFile()) files.push(makeFile(directory, path.join("Sysgen", entry.name), true));
    }
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code !== "ENOENT") warnings.push(`Cannot read ${sysgen}`);
  }
  const siblings = await readdir(directory).catch(() => [] as string[]);
  for (const name of siblings) {
    if (path.parse(name).name.toLowerCase() !== projectName.toLowerCase()) continue;
    if ([".prg", ".pch", ".nex", ".mwb", ".dsk"].includes(path.extname(name).toLowerCase())) {
      files.push(makeFile(directory, name));
    }
    if ([".pub", ".pux", ".exp"].includes(path.extname(name).toLowerCase())) files.push(makeFile(directory, name));
  }
  const hooks = await readTaktLinks({ groupFile, groupDirectory: root, projectDirectory: directory, projectName });
  return {
    name: projectName,
    directory,
    plcFile,
    target: targetOf(ini.get("plcselection")),
    usesTakt: !!hooks.takt || files.some(file => file.language === "takt"),
    takt: hooks.takt,
    hasHooks: hooks.found,
    makFile,
    active,
    cpu: mak.cpu,
    plcType: type && (range || type.get("range")) ? { range: range ? Number(range[1]) : undefined, name: rangeValue?.match(/,\s*"([^"]+)"/)?.[1] } : undefined,
    files: dedupeFiles(files),
    libraries: mak.libraries,
    warnings,
  };
}

/** Read a Mosaic group (.mpr) without running Mosaic or modifying project files. */
export async function loadMosaicGroup(groupFile: string): Promise<MosaicProjectGroup> {
  const absoluteGroup = path.resolve(groupFile);
  const root = path.dirname(absoluteGroup);
  const lines = (await readText(absoluteGroup)).split(/\r?\n/);
  let section = "";
  const groupBase = path.join(root, path.basename(absoluteGroup, path.extname(absoluteGroup)));
  const hasGroupBase = await readdir(groupBase).then(() => true, () => false);
  const projects: MosaicProject[] = [];
  for (const raw of lines) {
    const line = raw.trim();
    if (line.startsWith("[") && line.endsWith("]")) {
      section = line.slice(1, -1).toLowerCase();
      continue;
    }
    if (section !== "projectgroup" || !line || line.startsWith(";")) continue;
    const active = line.startsWith("*");
    const relativePlc = unquote(active ? line.slice(1) : line).replaceAll("\\", "/");
    if (!/\.plc$/i.test(relativePlc)) continue;
    if (path.posix.isAbsolute(relativePlc) || path.win32.isAbsolute(relativePlc) || relativePlc.split("/").includes("..")) continue;
    const projectName = path.basename(relativePlc, path.extname(relativePlc));
    const base = hasGroupBase ? groupBase : root;
    projects.push(await parseProject(base, absoluteGroup, projectName, relativePlc, active));
  }
  return { groupFile: absoluteGroup, directory: root, projects, activeProject: projects.find(p => p.active) };
}

