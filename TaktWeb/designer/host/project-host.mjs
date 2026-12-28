// File-system side of the Designer: opens a Takt/Mosaic project, finds the
// component catalog the compiler wrote, reads and writes the web project
// and the shared widget library with revision checks, and watches for
// changes made by other editors. The browser never sees absolute paths
// except the project folder name; every path is checked to stay inside.

import { createHash } from "node:crypto";
import { existsSync, watch } from "node:fs";
import { mkdir, readdir, readFile, rename, stat, unlink, writeFile } from "node:fs/promises";
import { basename, dirname, join, relative, resolve, sep } from "node:path";
import { language, tr } from "../src/i18n.js";

export function revisionOf(bytes) {
  return createHash("sha256").update(bytes).digest("hex").slice(0, 16);
}

// .taktproj is JSON with comments and trailing commas.
// Position of the root object's "{", skipping comments before it.
function parseJsoncBrace(text) {
  for (let i = 0; i < text.length; i++) {
    if (text[i] === "/" && text[i + 1] === "/") { while (i < text.length && text[i] !== "\n") i++; continue; }
    if (text[i] === "/" && text[i + 1] === "*") { i = text.indexOf("*/", i + 2); if (i < 0) return -1; i++; continue; }
    if (text[i] === "{") return i;
  }
  return -1;
}

export function parseJsonc(text) {
  let out = "";
  let inString = false;
  for (let i = 0; i < text.length; i++) {
    const c = text[i];
    if (inString) {
      out += c;
      if (c === "\\") out += text[++i] ?? "";
      else if (c === "\"") inString = false;
    } else if (c === "\"") {
      inString = true;
      out += c;
    } else if (c === "/" && text[i + 1] === "/") {
      while (i < text.length && text[i] !== "\n") i++;
      out += "\n";
    } else if (c === "/" && text[i + 1] === "*") {
      i = text.indexOf("*/", i + 2);
      if (i < 0) break;
      i++;
    } else out += c;
  }
  return JSON.parse(out.replace(/^﻿/, "").replace(/,(\s*[}\]])/g, "$1"));
}

// A file of the shared widget library: "shared:<namespace>/<file>.json".
const SHARED = /^shared:([a-z][a-z0-9-]*)\/([A-Za-z0-9_-]+\.json)$/;
const NAMESPACE = /^[a-z][a-z0-9-]*$/;
const LOCAL_FOLDER = /^(?:[A-Za-z0-9_-]+\/)*[a-z][a-z0-9-]*$/;
const LOCAL = /^(?:[A-Za-z0-9_-]+\/)*[A-Za-z0-9_-]+\.(json|svg|png|jpg|jpeg|webp)$/;

export class ProjectHost {
  constructor({ sharedLibrary }) {
    this.sharedLibrary = resolve(sharedLibrary);
    this.project = null;
    this.watchers = [];
    this.listeners = new Set();
    this.ownWrites = new Map();
  }

  // Opens a .taktproj file. A folder is accepted only when it holds exactly
  // one project (command line, older recent entries).
  async open(target) {
    let file = resolve(target);
    const info = await stat(file);
    if (info.isDirectory()) {
      const candidates = (await readdir(file)).filter(name => name.toLowerCase().endsWith(".taktproj")).sort();
      if (!candidates.length) throw Object.assign(new Error(tr("The folder contains no Takt project (.taktproj).")), { code: "no-project" });
      if (candidates.length > 1) throw Object.assign(new Error(tr("The folder contains several Takt projects ({0}). Choose the project file.", candidates.join(", "))), { code: "ambiguous" });
      file = join(file, candidates[0]);
    }
    if (!file.toLowerCase().endsWith(".taktproj")) throw Object.assign(new Error(tr("Choose a Takt project file (.taktproj).")), { code: "no-project" });
    const settings = parseJsonc(await readFile(file, "utf8"));
    const directory = dirname(file);
    const name = settings.name ?? basename(file, ".taktproj");
    const output = resolve(directory, settings.output ?? "out");
    // The web folder is the optional "web" key of the .taktproj (Takt ignores
    // it), "web" by default. With several projects in one folder and no key,
    // a "web" folder may belong to any of them, so it is not opened.
    const siblings = (await readdir(directory)).filter(item => item.toLowerCase().endsWith(".taktproj") && item.toLowerCase() !== basename(file).toLowerCase());
    const configured = typeof settings.web === "string" && settings.web.trim() !== "";
    this.close();
    this.project = {
      file, directory, name, target: settings.target ?? null,
      catalogPath: join(output, name + ".export.json"),
      webDirectory: resolve(directory, configured ? settings.web : "web"),
      // Where the compiler writes the web bindings and Mosaic sends files from.
      packDirectory: typeof settings.export?.webDirectory === "string" ? resolve(directory, settings.export.webDirectory) : null,
      ambiguous: !configured && siblings.length > 0,
      siblings
    };
    this.#watch();
    return this.describe();
  }

  close() {
    for (const timer of this.timers?.values() ?? []) clearTimeout(timer);
    for (const watcher of this.watchers) watcher.close();
    this.watchers = [];
    this.project = null;
  }

  describe() {
    const p = this.project;
    if (!p) return null;
    return {
      name: p.name,
      target: p.target,
      folder: p.directory,
      path: p.file,
      projectFile: basename(p.file),
      catalog: relative(p.directory, p.catalogPath).replaceAll(sep, "/"),
      web: relative(p.directory, p.webDirectory).replaceAll(sep, "/"),
      pack: p.packDirectory && relative(p.directory, p.packDirectory).replaceAll(sep, "/"),
      hasWeb: !p.ambiguous && existsSync(join(p.webDirectory, "site.json")),
      // Several projects share the folder and the .taktproj names no web
      // folder: "foreignWeb" says a web/ folder exists that may be another's.
      sharedFolder: p.ambiguous ? p.siblings : undefined,
      foreignWeb: p.ambiguous && existsSync(join(p.webDirectory, "site.json")),
      sharedLibrary: this.sharedLibrary
    };
  }

  async catalog() {
    const p = this.require();
    try {
      const text = await readFile(p.catalogPath, "utf8");
      const info = await stat(p.catalogPath);
      return { status: "ok", text, modified: info.mtime.toISOString(), path: relative(p.directory, p.catalogPath).replaceAll(sep, "/") };
    } catch (error) {
      if (error.code !== "ENOENT") throw error;
      return { status: "missing", path: relative(p.directory, p.catalogPath).replaceAll(sep, "/") };
    }
  }

  require() {
    if (!this.project) throw Object.assign(new Error(tr("No project is open.")), { status: 409 });
    return this.project;
  }

  // Maps a model path to a file: project-relative under web/, or a file of
  // a shared library "shared:<namespace>/<file>" under the shared folder.
  resolvePath(path) {
    const shared = SHARED.exec(path);
    if (shared) return join(this.sharedLibrary, shared[1], shared[2]);
    const p = this.require();
    if (!LOCAL.test(path)) throw Object.assign(new Error(tr("Invalid path {0}", path)), { status: 400 });
    const full = resolve(p.webDirectory, path);
    if (!full.startsWith(p.webDirectory + sep)) throw Object.assign(new Error(tr("Path outside the project")), { status: 400 });
    return full;
  }

  async read(path) {
    const bytes = await readFile(this.resolvePath(path));
    return { path, text: bytes.toString("utf8").replace(/^﻿/, ""), revision: revisionOf(bytes) };
  }

  async readOptional(path) {
    try {
      return await this.read(path);
    } catch (error) {
      if (error.code === "ENOENT") return { path, text: null, revision: null };
      throw error;
    }
  }

  // The manifest, every page it lists and the files of every library
  // folder it lists. Missing pages are returned as such so the Designer
  // reports them instead of failing; a missing library has no files.
  async loadWeb() {
    const site = await this.read("site.json");
    let manifest;
    try {
      manifest = JSON.parse(site.text);
    } catch (error) {
      return { files: [site], error: tr("site.json is not valid JSON: {0}", error.message) };
    }
    const pages = (manifest.pages ?? []).filter(path => typeof path === "string");
    const libraries = await Promise.all((manifest.libraries ?? []).filter(path => typeof path === "string").map(path => this.libraryFiles(path)));
    const files = [site, ...await Promise.all(pages.map(path => this.readOptional(path))), ...libraries.flat()];
    return { files };
  }

  // The JSON files of a library folder: widgets and library.json.
  async libraryFiles(path) {
    let folder;
    if (path.startsWith("shared:")) {
      if (!NAMESPACE.test(path.slice(7))) return [];
      folder = join(this.sharedLibrary, path.slice(7));
    } else {
      if (!LOCAL_FOLDER.test(path)) return [];
      folder = resolve(this.require().webDirectory, path);
    }
    let names;
    try {
      names = (await readdir(folder)).filter(name => /^[A-Za-z0-9_-]+\.json$/.test(name)).sort();
    } catch (error) {
      if (error.code === "ENOENT" || error.code === "ENOTDIR") return [];
      throw error;
    }
    return Promise.all(names.map(name => this.read(path + "/" + name)));
  }

  // Write only if the file still has the revision the Designer last saw;
  // otherwise report the newer revision so nothing is silently overwritten.
  async write(path, text, base) {
    const full = this.resolvePath(path);
    let current = null;
    try {
      current = revisionOf(await readFile(full));
    } catch (error) {
      if (error.code !== "ENOENT") throw error;
    }
    if (current !== base) return { conflict: true, revision: current };
    await mkdir(dirname(full), { recursive: true });
    const bytes = Buffer.from(text, "utf8");
    const temporary = full + ".tmp-" + process.pid;
    await writeFile(temporary, bytes);
    await rename(temporary, full);
    const revision = revisionOf(bytes);
    this.ownWrites.set(full, revision);
    return { revision };
  }

  async remove(path, base) {
    const full = this.resolvePath(path);
    const current = revisionOf(await readFile(full));
    if (current !== base) return { conflict: true, revision: current };
    await unlink(full);
    this.ownWrites.set(full, null);
    return { removed: true };
  }

  async writeAsset(path, bytes) {
    const full = this.resolvePath(path);
    await mkdir(dirname(full), { recursive: true });
    await writeFile(full, bytes);
    return { path };
  }

  // Another folder for the shared widget library: watched from now on.
  setSharedLibrary(folder) {
    this.sharedLibrary = resolve(folder);
    if (this.project) {
      for (const watcher of this.watchers) watcher.close();
      this.watchers = [];
      this.#watch();
    }
  }

  // Files of every library in the shared folder (one folder per namespace).
  async listShared() {
    await mkdir(this.sharedLibrary, { recursive: true });
    const folders = (await readdir(this.sharedLibrary, { withFileTypes: true })).filter(entry => entry.isDirectory() && NAMESPACE.test(entry.name));
    return (await Promise.all(folders.map(entry => this.libraryFiles("shared:" + entry.name)))).flat();
  }

  subscribe(listener) {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  #watch() {
    const p = this.project;
    const emit = async (kind, full) => {
      clearTimeout(this.timers?.get(full));
      this.timers ??= new Map();
      // Editors write in several steps; settle before reading.
      this.timers.set(full, setTimeout(async () => {
        if (!this.project) return;
        let revision = null;
        try {
          revision = revisionOf(await readFile(full));
        } catch {
          revision = null;
        }
        if (this.ownWrites.has(full) && this.ownWrites.get(full) === revision) {
          this.ownWrites.delete(full);
          return;
        }
        const path = this.#modelPath(full);
        for (const listener of this.listeners) listener({ kind, path, revision });
      }, 150));
    };
    const add = (directory, kind) => {
      try {
        this.watchers.push(watch(directory, { recursive: true }, (event, name) => {
          if (name && !name.includes(".tmp-")) emit(kind, join(directory, name.toString()));
        }));
      } catch {
        // A folder that does not exist yet is watched after it is created.
      }
    };
    add(p.webDirectory, "file");
    add(this.sharedLibrary, "file");
    add(dirname(p.catalogPath), "catalog");
  }

  #modelPath(full) {
    if (dirname(full) === this.sharedLibrary) return "shared:" + basename(full);
    if (dirname(dirname(full)) === this.sharedLibrary) return "shared:" + basename(dirname(full)) + "/" + basename(full);
    if (full === this.project.catalogPath) return "#catalog";
    return relative(this.project.webDirectory, full).replaceAll(sep, "/");
  }

  // New web project inside the Takt project: manifest and an empty page.
  // Writes the "web" key into the .taktproj, keeping its comments, BOM and
  // line endings: replaces an existing key or adds one after the opening brace.
  async setWebFolder(folder) {
    const p = this.require();
    const text = await readFile(p.file, "utf8");
    const value = JSON.stringify(folder);
    const existing = /("web"\s*:\s*)"(?:[^"\\]|\\.)*"/;
    let updated;
    if (existing.test(text)) updated = text.replace(existing, (_, key) => key + value);
    else {
      const eol = text.includes("\r\n") ? "\r\n" : "\n";
      const brace = parseJsoncBrace(text);
      if (brace < 0) throw new Error(tr("The project file has no root object."));
      updated = text.slice(0, brace + 1) + eol + "  \"web\": " + value + "," + text.slice(brace + 1);
    }
    parseJsonc(updated);
    await writeFile(p.file, updated);
    return this.open(p.file);
  }

  async createWeb(title) {
    let p = this.require();
    // A project sharing its folder gets a web folder of its own.
    if (p.ambiguous) {
      await this.setWebFolder("web-" + p.name.replace(/[^A-Za-z0-9_-]+/g, "_"));
      p = this.require();
    }
    if (existsSync(join(p.webDirectory, "site.json"))) throw Object.assign(new Error(tr("The project already contains a web.")), { status: 409 });
    const home = language() === "cs" ? "prehled" : "overview";
    const site = {
      schemaVersion: 1, id: "web", language: language(), title, defaultPage: home,
      frame: { brand: title, caption: "Takt", providerBadge: tr("Simulation") },
      pages: ["pages/" + home + ".json"],
      navigation: [{ page: home, label: tr("Overview"), icon: "overview" }],
      libraries: [], assets: {}, theme: { accent: "#426656", canvas: "#f2f3ed" }, components: {}, state: {}
    };
    const page = { id: home, title: tr("Overview"), description: "", body: { type: "column", children: [] } };
    await this.write("site.json", JSON.stringify(site, null, 2) + "\n", null);
    await this.write("pages/" + home + ".json", JSON.stringify(page, null, 2) + "\n", null);
    this.close();
    return this.open(p.file);
  }
}
