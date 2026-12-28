// Designer application controller: project lifecycle, document state,
// selection, saving and keyboard shortcuts. UI parts (ribbon, panes,
// surface, inspector) render from this state and call its methods.

import { Workspace } from "../core/workspace.js";
import { ProjectIndex, SITE, contentOf, walk } from "../core/project.js";
import { Contracts } from "../core/contracts.js";
import { Catalog } from "../core/catalog.js";
import { Commands } from "../core/commands.js";
import { validateProject } from "../core/validate.js";
import { diff } from "../core/diff.js";
import { displaySize, viewportOf } from "../core/displays.js";
import { clone, get, isPrefix, parentOf } from "../core/json.js";
import { groupLibraries, libraryFile, libraryNamespace } from "../core/libraries.js";
import { HttpHost, offlineMessage } from "./host.js";
import { dialog, h, notify } from "./dom.js";
import { language, tr, webContent, webText } from "../i18n.js";
import { Ribbon } from "./ribbon.js";
import { LeftPane } from "./panels.js";
import { SurfaceView } from "./surface-view.js";
import { Inspector } from "./inspector.js";
import { BottomPane, StatusBar } from "./bottom.js";

export class Designer {
  constructor(root, schema) {
    this.root = root;
    this.host = new HttpHost();
    this.contracts = new Contracts(schema);
    this.workspace = new Workspace();
    this.env = { workspace: this.workspace, contracts: this.contracts, index: new ProjectIndex(this.workspace), catalog: new Catalog([]) };
    this.commands = new Commands(() => this.env);
    this.project = null;
    this.catalogState = { status: "none" };
    this.catalogJson = null;
    this.sharedFiles = [];
    this.documents = [];
    this.active = null;
    this.selection = [];
    this.mode = "design";
    this.zoom = 1;
    this.fit = true;
    this.simulation = "normal";
    this.diagnostics = [];
    this.clipboard = null;
    this.appearance = null;
    this.listeners = new Set();
    this.settings = JSON.parse(localStorage.getItem("takt-designer") ?? "{}");
    this.theme = this.settings.theme ?? (matchMedia("(prefers-color-scheme: dark)").matches ? "dark" : "light");
    document.documentElement.dataset.theme = this.theme;
    this.view = { id: this.settings.display }; // see viewportOf
    // Colour scheme of the rendered page (runtime theme.js), apart from the Designer's own theme.
    this.pageScheme = this.settings.pageScheme ?? "light";
    this.workspace.subscribe(event => this.#documentChanged(event));
  }

  // ------------------------------------------------------------ layout

  mount() {
    this.ribbon = new Ribbon(this);
    this.left = new LeftPane(this);
    this.surface = new SurfaceView(this);
    this.inspector = new Inspector(this);
    this.bottom = new BottomPane(this);
    this.status = new StatusBar(this);
    const main = h("div", { class: "main" },
      this.left.element,
      this.#splitter("--left", 1),
      h("div", { class: "center" }, this.surface.tabs, this.surface.element, this.bottom.element),
      this.#splitter("--right", -1),
      this.inspector.element);
    this.root.replaceChildren(h("div", { class: "app" }, this.ribbon.titlebar, this.ribbon.element, main, this.status.element));
    for (const [key, value] of Object.entries(this.settings.layout ?? {})) main.style.setProperty(key, value);
    this.main = main;
    document.addEventListener("keydown", event => this.#keydown(event));
    addEventListener("beforeunload", event => {
      if (!this.reloading && (this.saving || this.workspace.dirtyFiles().length)) event.preventDefault();
    });
    this.host.events(event => this.#hostEvent(event));
    this.render();
    this.#start();
  }

  #splitter(variable, direction) {
    const splitter = h("div", { class: "splitter", role: "separator", "aria-orientation": "vertical" });
    splitter.addEventListener("pointerdown", event => {
      const start = event.clientX;
      const initial = parseFloat(getComputedStyle(this.main).getPropertyValue(variable)) || (variable === "--left" ? 280 : 320);
      splitter.setPointerCapture(event.pointerId);
      splitter.classList.add("dragging");
      const move = moveEvent => {
        const width = Math.max(200, Math.min(560, initial + (moveEvent.clientX - start) * direction));
        this.main.style.setProperty(variable, width + "px");
        this.surface.layout();
      };
      const up = () => {
        splitter.classList.remove("dragging");
        splitter.removeEventListener("pointermove", move);
        this.saveSetting("layout", { ...(this.settings.layout ?? {}), [variable]: this.main.style.getPropertyValue(variable) });
      };
      splitter.addEventListener("pointermove", move);
      splitter.addEventListener("pointerup", up, { once: true });
    });
    return splitter;
  }

  saveSetting(key, value) {
    this.settings[key] = value;
    localStorage.setItem("takt-designer", JSON.stringify(this.settings));
  }

  setTheme(theme) {
    this.theme = theme;
    document.documentElement.dataset.theme = theme;
    this.saveSetting("theme", theme);
    this.render();
  }

  // Texts are fixed while the modules load, so another language needs a reload.
  // The server keeps the project open.
  async setLanguage(next) {
    if (next === language() || !await this.confirmDiscard()) return;
    this.saveSetting("language", next);
    this.reloading = true;
    location.replace(location.pathname);
  }

  setPageScheme(scheme) {
    if (scheme !== this.pageScheme) {
      this.pageScheme = scheme;
      this.saveSetting("pageScheme", scheme);
    }
    this.surface.setScheme(scheme);
    this.render();
  }

  subscribe(listener) {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  // Batched re-render of all parts after any state change.
  render() {
    if (this.frame) return;
    this.frame = requestAnimationFrame(() => {
      this.frame = null;
      this.#updateTitle();
      this.ribbon.render();
      this.left.render();
      this.surface.render();
      this.inspector.render();
      this.bottom.render();
      this.status.render();
      for (const listener of this.listeners) listener();
    });
  }

  #updateTitle() {
    const dirty = this.workspace.dirtyFiles().length > 0;
    const name = this.project ? this.project.name : tr("No project");
    document.title = (dirty ? "● " : "") + name + " – Takt Web Designer";
  }

  // ------------------------------------------------------------ project lifecycle

  async #start() {
    try {
      const state = await this.host.state();
      this.recent = state.recent;
      this.sharedLibraryFolder = state.sharedLibrary;
      this.sampleLibraries = state.samples ?? [];
      this.canBuild = state.takt;
      if (state.project) await this.#load(state.project);
      else this.render();
    } catch (error) {
      notify(error.message, "error");
    }
  }

  async confirmDiscard() {
    if (this.saving) return false;
    if (!this.workspace.dirtyFiles().length) return true;
    const { id } = await dialog({
      title: "Takt Web Designer",
      body: h("p", {}, tr("Do you want to save the changes to the project {0}?", this.project.name)),
      buttons: [{ id: "save", label: tr("Save"), primary: true }, { id: "discard", label: tr("Don't save") }, { id: "cancel", label: tr("Cancel") }]
    });
    if (id === "save") return this.save();
    return id === "discard";
  }

  async openDialog() {
    if (!await this.confirmDiscard()) return;
    try {
      this.setStatus(tr("Choose the project file…"));
      const result = await this.host.openDialog();
      if (result.cancelled) return this.setStatus(tr("Ready"));
      await this.#load(result.project);
    } catch (error) {
      this.#openError(error);
    }
  }

  async openPath(path) {
    if (!await this.confirmDiscard()) return;
    try {
      await this.#load((await this.host.open(path)).project);
    } catch (error) {
      this.#openError(error);
    }
  }

  #openError(error) {
    this.setStatus(tr("Ready"));
    dialog({ title: tr("The project cannot be opened"), body: h("p", {}, error.message), buttons: [{ id: "ok", label: "OK", primary: true }] });
  }

  async closeProject() {
    if (!await this.confirmDiscard()) return;
    await this.host.close();
    this.project = null;
    this.workspace.load([]);
    this.documents = [];
    this.active = null;
    this.selection = [];
    this.catalogState = { status: "none" };
    this.render();
  }

  async #load(project) {
    this.project = project;
    this.selection = [];
    this.documents = [];
    this.active = null;
    await this.reloadCatalog(false);
    await this.reloadShared();
    if (project.hasWeb) {
      const web = await this.host.web();
      this.workspace.load(web.files.filter(file => file.text !== null));
      const missing = web.files.filter(file => file.text === null).map(file => file.path);
      if (missing.length) notify(tr("Missing files: {0}", missing.join(", ")), "warning");
      const first = this.env.index.site?.defaultPage;
      if (first && this.env.index.page(first)) this.openDocument({ kind: "page", id: first });
    } else {
      this.workspace.load([]);
    }
    this.setStatus(this.catalogState.status === "ok" ? tr("Project opened") : tr("Project opened without a component catalog"));
    this.render();
  }

  async reloadCatalog(announce = true) {
    const status = await this.host.catalogStatus();
    if (status.status === "ok") {
      try {
        this.catalogJson = await this.host.catalog();
        Catalog.fromExport(this.catalogJson, {});
        this.catalogState = { status: "ok", path: status.path, modified: status.modified, revision: this.catalogJson.revision, project: this.catalogJson.project };
      } catch (error) {
        this.catalogJson = null;
        this.catalogState = { status: "invalid", path: status.path, message: error.message };
      }
    } else {
      this.catalogJson = null;
      this.catalogState = { status: "missing", path: status.path };
    }
    this.#rebuild();
    if (announce) notify(this.catalogState.status === "ok" ? tr("The component catalog was updated (revision {0}).", this.catalogState.revision) : tr("The component catalog is not available."), this.catalogState.status === "ok" ? "info" : "warning");
    this.render();
  }

  async reloadShared() {
    try {
      this.sharedFiles = (await this.host.shared()).files;
    } catch {
      this.sharedFiles = [];
    }
  }

  // Libraries in the shared folder, attached to the project or not.
  sharedLibraries() {
    const paths = [...new Set(this.sharedFiles.map(file => libraryFile(file.path)?.library).filter(Boolean))].sort();
    const parsed = this.sharedFiles.map(file => {
      try {
        return [file.path, JSON.parse(file.text)];
      } catch {
        return [file.path, { title: file.path, invalid: true }];
      }
    });
    return groupLibraries(parsed, paths);
  }

  // Shared libraries listed in site.json but missing from the shared folder.
  missingLibraries() {
    return this.env.index.libraries.filter(library => library.path.startsWith("shared:") && !library.present).map(library => library.namespace);
  }

  // The shared folder changed (another folder chosen, a library copied in,
  // a widget added by another project): files of the shared libraries the
  // web uses are attached when they appear.
  async refreshSharedLibraries() {
    await this.reloadShared();
    const missing = new Set(this.missingLibraries());
    const listed = new Set((this.workspace.files.get(SITE)?.libraries ?? []).filter(path => path.startsWith("shared:")));
    const found = this.sharedFiles.filter(file => listed.has(libraryFile(file.path)?.library) && !this.workspace.files.has(file.path) && !this.workspace.disk.has(file.path));
    if (found.length) {
      this.workspace.attach(found);
      const loaded = [...missing].filter(namespace => found.some(file => file.path.startsWith("shared:" + namespace + "/")));
      if (loaded.length) notify(tr("Shared library {0} loaded.", loaded.join(", ")));
    }
    this.render();
  }

  async chooseSharedLibrary() {
    try {
      const result = await this.host.setSharedFolder();
      if (result.cancelled) return;
      this.sharedLibraryFolder = result.folder;
      this.setStatus(tr("Shared widget library: {0}", result.folder));
      await this.refreshSharedLibraries();
    } catch (error) {
      notify(error.message, "error");
    }
  }

  async copySampleLibrary(namespace) {
    try {
      await this.host.copySampleLibrary(namespace);
      await this.refreshSharedLibraries();
    } catch (error) {
      notify(error.message, "error");
    }
  }

  async build() {
    this.setStatus(tr("Building the project…"));
    const result = await this.host.build();
    this.setStatus(result.ok ? tr("Build finished") : tr("Build failed"));
    if (!result.ok) {
      await dialog({ title: tr("Project build"), body: h("pre", {}, result.output || tr("No output")), buttons: [{ id: "ok", label: "OK", primary: true }], width: "640px" });
    }
    await this.reloadCatalog(result.ok);
  }

  // The existing web/ folder of a folder shared by several projects belongs
  // to this project: write "web": "web" into its .taktproj.
  async claimWeb() {
    try {
      this.project = (await this.host.setWebFolder("web")).project;
      await this.#load(this.project);
    } catch (error) {
      notify(error.message, "error");
    }
  }

  async createWeb() {
    const title = this.project.name;
    this.project = (await this.host.createWeb(title)).project;
    await this.#load(this.project);
  }

  // ------------------------------------------------------------ documents

  // Saves the web and writes its files for the PLC. Mosaic sends them.
  async pack({ quiet = false } = {}) {
    if (this.packing || !this.project?.pack) return false;
    this.packing = true;
    try {
      if (!await this.save()) return false;
      this.setStatus(tr("Packing the web…"));
      const result = await this.host.pack();
      this.setStatus(result.ok ? tr("The web is packed") : tr("Packing the web failed"));
      if (!result.ok) {
        await dialog({ title: tr("Packing the web failed"), body: h("pre", {}, result.output), buttons: [{ id: "ok", label: tr("Close"), primary: true }] });
        return false;
      }
      if (!quiet) notify(tr("The web is packed in the folder {0}. Mosaic sends it to the PLC when it uploads the project.", result.folder));
      if (result.missingBindings) notify(tr("The bindings to the program (TKBIND.JS) are missing in the folder. Build the project in Mosaic."), "warning");
      if (result.foreignIndex) notify(tr("INDEX.HTM belongs to another web and was not changed. Open the new web at TKLIVE.HTM."), "warning");
      return true;
    } catch (error) {
      this.setStatus(tr("Packing the web failed"));
      notify(error.message, "error");
    } finally {
      this.packing = false;
    }
    return false;
  }

  // Packs the web, compares it with the PLC and, once confirmed, writes the
  // files that differ. The program keeps running.
  async uploadWeb() {
    if (this.uploading || !await this.pack({ quiet: true })) return;
    this.uploading = true;
    try {
      const { address } = await this.host.plcAddress();
      const target = await dialog({
        title: tr("Upload the web to the PLC"),
        body: [h("label", { class: "dialog-field" }, h("span", {}, tr("PLC address")), h("input", { name: "address", class: "text", value: address, required: true, autocomplete: "off", spellcheck: "false" })),
          h("p", {}, tr("The Designer only compares the files first. It asks again before writing."))],
        buttons: [{ id: "check", label: tr("Compare"), primary: true }, { id: "cancel", label: tr("Cancel") }]
      });
      if (target.id !== "check") return this.setStatus(tr("Upload cancelled"));
      this.setStatus(tr("Connecting to the PLC…"));
      const plan = await this.host.plcPlan(target.values.address.trim());
      if (!plan.files.length) {
        this.setStatus(tr("The web in the PLC is up to date"));
        return notify(tr("The web in the PLC {0} is up to date, there is nothing to upload.", plan.address));
      }
      const { id } = await dialog({
        title: tr("Upload the web to the PLC {0}?", plan.address),
        body: [h("p", {}, tr("The PLC runs the same build of the program ({0}). The program does not change or restart. These files will be overwritten:", plan.revision)),
          h("ul", {}, plan.files.map(file => h("li", {}, file.name + " (" + Math.ceil(file.size / 1024) + " kB)")))],
        buttons: [{ id: "upload", label: tr("Upload"), primary: true }, { id: "cancel", label: tr("Cancel") }]
      });
      if (id !== "upload") return this.setStatus(tr("Upload cancelled"));
      const { files } = await this.host.plcUpload(plan.id);
      this.setStatus(tr("The web is uploaded to the PLC {0}", plan.address));
      notify(tr("Uploaded and verified: {0}. Refresh the open pages.", files.join(", ")));
    } catch (error) {
      this.setStatus(tr("Uploading the web failed"));
      await dialog({ title: tr("Uploading the web failed"), body: h("p", {}, error.message), buttons: [{ id: "ok", label: tr("Close"), primary: true }] });
    } finally {
      this.uploading = false;
    }
  }

  #rebuild(operations = []) {
    const previous = this.env.index;
    this.env.index = new ProjectIndex(this.workspace);
    this.env.catalog = this.catalogJson ? Catalog.fromExport(this.catalogJson, this.env.index.site?.components) : new Catalog([]);
    this.diagnostics = this.env.index.site ? validateProject(this.env.index, this.contracts, this.env.catalog) : [];
    if (this.catalogState.status !== "ok" && this.env.index.site) {
      this.diagnostics.unshift({ severity: "warning", code: "catalog", message: tr("The component catalog is missing ({0}). Build the project; the bindings cannot be checked.", this.catalogState.path ?? ""), file: SITE, pointer: "" });
    }
    // Keep selection: node objects survive undo/redo; fall back to pointers.
    this.selection = this.selection.map(item => {
      const location = this.env.index.locate(item.node);
      if (location) return { ...item, ...location };
      const node = get(this.workspace.files.get(item.file), item.pointer);
      return node && node.type ? { ...item, node } : null;
    }).filter(Boolean);
    // A renamed widget (its file deleted and another created in one step,
    // also by undo or redo) keeps its open tab under the new name.
    for (const doc of this.documents) {
      if (doc.kind !== "widget" || this.env.index.widgets.has(doc.qualified)) continue;
      const path = previous?.widgets.get(doc.qualified)?.path;
      // Undo reports the operations that redo it, so either direction counts:
      // the old file and the new one are both among the files created or deleted.
      const files = operations.filter(op => op.op === "create" || op.op === "delete").map(op => op.file);
      if (!path || !files.includes(path)) continue;
      const created = files.map(file => [...this.env.index.widgets.values()].find(widget => widget.path === file)).find(Boolean);
      if (created) doc.qualified = created.qualified;
    }
    this.documents = this.documents.filter(doc => doc.kind === "page" ? this.env.index.page(doc.id) : this.env.index.widgets.has(doc.qualified));
    if (this.active && !this.documents.includes(this.active)) this.active = this.documents[0] ?? null;
  }

  #documentChanged(event) {
    this.#rebuild(event.operations ?? []);
    if (event.kind === "change" || event.kind === "undo" || event.kind === "redo") this.setStatus(({ undo: tr("Undo: "), redo: tr("Redo: ") }[event.kind] ?? "") + event.label);
    this.ribbon?.syncSave();
    this.render();
  }

  run(command, { select = true } = {}) {
    if (!command || !command.operations?.length) return null;
    try {
      this.workspace.transact(command.label, command.operations, { coalesce: command.coalesce });
    } catch (error) {
      notify(error.message, "error");
      return null;
    }
    if (select && command.select) this.select(command.select.map(item => ({ ...item })));
    return command;
  }

  attempt(make) {
    try {
      return this.run(make());
    } catch (error) {
      notify(error.message, "error");
      return null;
    }
  }

  openDocument(descriptor) {
    let doc = this.documents.find(item => item.kind === descriptor.kind && (item.id ?? item.qualified) === (descriptor.id ?? descriptor.qualified));
    if (!doc) {
      doc = { ...descriptor };
      if (doc.kind === "widget") doc.sample = {};
      this.documents.push(doc);
    }
    this.active = doc;
    this.selection = [];
    this.render();
  }

  closeDocument(doc) {
    this.documents = this.documents.filter(item => item !== doc);
    if (this.active === doc) this.active = this.documents.at(-1) ?? null;
    this.selection = [];
    this.render();
  }

  // The file and node tree being edited in the active document.
  activeRoot() {
    const doc = this.active;
    if (!doc) return null;
    if (doc.kind === "page") {
      const page = this.env.index.page(doc.id);
      return page ? { file: page.path, pointer: "/body", node: page.page.body, page: page.page } : null;
    }
    const widget = this.env.index.widgets.get(doc.qualified);
    return widget ? { file: widget.path, pointer: widget.pointer + "/body", node: widget.definition.body, widget } : null;
  }

  editable(file, pointer) {
    const root = this.activeRoot();
    return Boolean(root && root.file === file && isPrefix(root.pointer, pointer));
  }

  // ------------------------------------------------------------ selection

  select(items, { add = false, toggle = false } = {}) {
    const resolved = [];
    for (const item of items) {
      const entry = this.env.index.element({ file: item.file, pointer: item.pointer ?? this.env.index.locate(item.node)?.pointer });
      if (entry.node && !resolved.some(other => other.node === entry.node)) resolved.push(entry);
    }
    if (toggle) {
      const next = [...this.selection];
      for (const item of resolved) {
        const index = next.findIndex(entry => entry.node === item.node);
        if (index >= 0) next.splice(index, 1);
        else next.push(item);
      }
      this.selection = next;
    } else if (add) {
      this.selection = [...this.selection, ...resolved.filter(item => !this.selection.some(entry => entry.node === item.node))];
    } else {
      this.selection = resolved;
    }
    this.render();
  }

  selectedTargets() {
    return this.selection.map(({ file, pointer }) => ({ file, pointer }));
  }

  selectParent() {
    const [item] = this.selection;
    if (!item) return;
    const ancestry = this.env.index.ancestry(item.file, item.pointer);
    const parent = ancestry?.chain.at(-2);
    if (parent && this.editable(item.file, parent.pointer)) this.select([{ file: item.file, pointer: parent.pointer }]);
  }

  // Where an inserted node goes: into the selected container, after the
  // selected node, or at the end of the page. With `placed` the node brings
  // its own position, so it goes next to a placed element, not into it.
  insertionPoint({ placed = false } = {}) {
    const root = this.activeRoot();
    if (!root) return null;
    const [item] = this.selection;
    if (item) {
      const inner = placed ? item : contentOf(item);
      if (this.contracts.isContainer(inner.node)) return { file: inner.file, parentPointer: inner.pointer, index: inner.node.children.length, parent: inner.node };
      const { parent, key } = parentOf(item.pointer);
      if (/^\d+$/.test(key) && parent.endsWith("/children")) {
        const container = parent.slice(0, -"/children".length);
        return { file: item.file, parentPointer: container, index: Number(key) + 1, parent: get(this.workspace.files.get(item.file), container) };
      }
    }
    if (this.contracts.isContainer(root.node)) return { file: root.file, parentPointer: root.pointer, index: root.node.children.length, parent: root.node };
    return null;
  }

  insertElement(type, target = this.insertionPoint({ placed: this.contracts.get(type).placement === "canvas" })) {
    if (!target) return notify(tr("Select the container to insert the element into."), "warning");
    const contract = this.contracts.get(type);
    const node = webContent(this.env.index.site, clone(contract.template));
    node.id = this.commands.newId(target.file, webText(this.env.index.site, contract.sourceTitle));
    const site = this.env.index.site;
    if (node.action?.kind === "navigate" || node.page) {
      if (node.action) node.action.page = site.defaultPage;
      else node.page = site.defaultPage;
    }
    if (node.asset !== undefined) node.asset = Object.keys(site.assets ?? {})[0] ?? "";
    const parentType = this.contracts.get(target.parent?.type);
    if (parentType?.layout === "canvas" && contract.placement !== "canvas") {
      const place = { type: "place", id: this.commands.newId(target.file, webText(this.env.index.site, "place")), x: target.x ?? (target.parent.originX ?? 0) + target.parent.width / 2, y: target.y ?? (target.parent.originY ?? 0) + target.parent.height / 2, w: 200, h: 60, child: node };
      return this.run(this.commands.insert(target.file, target.parentPointer, target.index, [place], tr("Insert {0}", contract.title)));
    }
    if (parentType?.layout !== "canvas" && contract.placement === "canvas") return notify(tr("{0} can only be inserted into a free canvas.", contract.title), "warning");
    if (target.x !== undefined) Object.assign(node, { x: Math.round(target.x), y: Math.round(target.y) });
    return this.run(this.commands.insert(target.file, target.parentPointer, target.index, [node], tr("Insert {0}", contract.title)));
  }

  insertWidget(qualified, target = this.insertionPoint()) {
    if (!target) return notify(tr("Select the container to insert the widget into."), "warning");
    this.ensureLibrary(qualified.split(".")[0]);
    const widget = this.env.index.widgets.get(qualified);
    if (!widget) return;
    // Reverse workflow: the widget comes first, bindings are chosen after.
    const inputs = Object.fromEntries(Object.entries(widget.definition.inputs ?? {}).map(([key, input]) => [key, input.type === "component" ? "" : ""]));
    const node = { type: "widget", id: this.commands.newId(target.file, widget.name), widget: qualified, inputs };
    const parentType = this.contracts.get(target.parent?.type);
    const insert = parentType?.layout === "canvas" ?
      { type: "place", id: this.commands.newId(target.file, webText(this.env.index.site, "place")), x: Math.round(target.x ?? (target.parent.originX ?? 0) + target.parent.width / 2), y: Math.round(target.y ?? (target.parent.originY ?? 0) + target.parent.height / 2), w: 220, h: 64, child: node } : node;
    return this.run(this.commands.insert(target.file, target.parentPointer, target.index, [insert], tr("Insert {0}", widget.definition.title ?? qualified)));
  }

  insertDevices(ids, target = this.insertionPoint(), representation) {
    if (!target) return notify(tr("Select the container or canvas to insert the components into."), "warning");
    return this.attempt(() => this.commands.insertDevices(ids, target, representation));
  }

  // A shared library becomes part of the project when first used.
  ensureLibrary(namespace) {
    const path = "shared:" + namespace;
    const site = this.workspace.files.get(SITE);
    if (site.libraries.includes(path) || site.libraries.some(item => libraryNamespace(item) === namespace)) return;
    const files = this.sharedFiles.filter(item => item.path.startsWith(path + "/") && !this.workspace.files.has(item.path));
    if (!this.sharedFiles.some(item => item.path.startsWith(path + "/"))) return;
    this.workspace.attach(files);
    this.run({ label: tr("Use the shared library {0}", namespace), operations: [{ file: SITE, op: "add", path: "/libraries/-", value: path }] }, { select: false });
  }

  // ------------------------------------------------------------ editing

  undo() {
    const entry = this.workspace.undo();
    if (!entry) return;
    if (entry.selection) this.select(entry.selection);
  }

  redo() {
    this.workspace.redo();
  }

  deleteSelection() {
    const targets = this.selectedTargets().filter(t => this.editable(t.file, t.pointer));
    if (targets.length) {
      this.run(this.commands.remove(targets));
      this.selection = [];
      this.render();
    }
  }

  copy() {
    if (!this.selection.length) return;
    this.clipboard = this.selection.map(item => clone(item.node));
    this.setStatus(tr("Copied: {0}", this.clipboard.length));
  }

  cut() {
    this.copy();
    this.deleteSelection();
  }

  paste() {
    if (!this.clipboard) return;
    const target = this.insertionPoint({ placed: this.clipboard.every(node => this.contracts.get(node.type)?.placement === "canvas") });
    if (!target) return;
    const taken = new Set();
    const canvas = this.contracts.get(target.parent?.type)?.layout === "canvas";
    const nodes = this.clipboard.filter(node => canvas === (this.contracts.get(node.type)?.placement === "canvas"))
      .map(node => {
        const copy = this.commands.fresh(node, target.file, taken);
        if (copy.x !== undefined) { copy.x += 20; copy.y += 20; }
        return copy;
      });
    if (!nodes.length) return notify(tr("The clipboard contains elements that cannot be pasted here."), "warning");
    this.run(this.commands.insert(target.file, target.parentPointer, target.index, nodes, tr("Paste from the clipboard")));
  }

  copyAppearance() {
    const [item] = this.selection;
    if (!item) return;
    const values = node => Object.fromEntries(this.contracts.get(node.type).properties.filter(p => ["appearance", "layout"].includes(p.group) && !["x", "y"].includes(p.name) && Object.hasOwn(node, p.name)).map(p => [p.name, clone(node[p.name])]));
    const content = contentOf(item).node;
    this.appearance = { content: values(content), place: content === item.node ? {} : values(item.node) };
    this.setStatus(tr("Appearance copied"));
  }

  pasteAppearance() {
    if (!this.appearance) return;
    const operations = [];
    const apply = (items, values) => {
      for (const [name, value] of Object.entries(values)) {
        const targets = items.filter(item => this.contracts.get(item.node.type)?.property(name));
        operations.push(...this.commands.setProperty(targets, name, value).operations);
      }
    };
    apply(this.selection.map(contentOf), this.appearance.content);
    apply(this.selection.filter(item => this.contracts.get(item.node.type)?.placement === "canvas"), this.appearance.place);
    this.run({ label: tr("Paste appearance"), operations, select: this.selectedTargets() });
  }

  // Apply text edited in the JSON pane as a structural diff (undoable).
  applyText(file, text) {
    const value = JSON.parse(text);
    const operations = diff(this.workspace.files.get(file), value).map(op => ({ file, ...op }));
    if (!operations.length) return 0;
    this.run({ label: tr("Edit JSON"), operations }, { select: false });
    return operations.length;
  }

  // ------------------------------------------------------------ save + sync

  async save() {
    if (this.saving) return false;
    this.saving = true;
    try {
      return await this.savePending();
    } finally {
      this.saving = false;
    }
  }

  async savePending() {
    const writes = this.workspace.pendingWrites();
    if (!writes.length) return true;
    if (this.diagnostics.some(d => d.severity === "error" && d.code === "schema")) {
      const { id } = await dialog({
        title: tr("Save the project"),
        body: h("p", {}, tr("The project contains structural errors. The saved files cannot be built until you fix them. Save anyway?")),
        buttons: [{ id: "save", label: tr("Save"), primary: true }, { id: "cancel", label: tr("Cancel") }]
      });
      if (id !== "save") return false;
    }
    for (const write of writes) {
      const result = write.delete ? await this.host.remove(write.path, write.base) : await this.host.write(write.path, write.text, write.base);
      if (result.conflict) {
        const disk = await this.host.read(write.path);
        this.workspace.external(write.path, disk.text, disk.revision);
        if (this.workspace.conflicts.has(write.path)) {
          await this.resolveConflict(write.path);
          return false;
        }
        notify(tr("The file {0} was changed elsewhere in the meantime; the changes were merged. Save again.", write.path), "warning");
        return false;
      }
      this.workspace.markSaved(write, result.revision);
    }
    if (this.workspace.dirtyFiles().length) {
      this.setStatus(tr("The latest changes are not saved. Save the project again."));
      this.render();
      return false;
    }
    this.setStatus(tr("Saved {0} file|Saved {0} files", writes.length));
    this.render();
    return true;
  }

  async #hostEvent(event) {
    if (event.kind === "server") return this.#serverChanged(event.online);
    if (event.kind === "catalog" && event.path === "#catalog") return this.reloadCatalog();
    if (event.kind === "upload") return this.setStatus(event.text);
    if (event.kind !== "file") return;
    if (event.path.startsWith("shared:") && !this.workspace.files.has(event.path) && !this.workspace.disk.has(event.path)) return this.refreshSharedLibraries();
    if (event.path.startsWith("shared:")) await this.reloadShared();
    if (!this.workspace.files.has(event.path) && !this.workspace.disk.has(event.path)) {
      // A widget file added by another editor to a library the web lists.
      const library = libraryFile(event.path)?.library;
      if (event.revision && (this.workspace.files.get(SITE)?.libraries ?? []).includes(library)) {
        try {
          this.workspace.attach([await this.host.read(event.path)]);
        } catch (error) {
          notify(tr("The file {0} cannot be loaded: {1}", event.path, error.message), "warning");
        }
      }
      return this.render();
    }
    const file = await this.host.read(event.path);
    const result = this.workspace.external(event.path, file.text, file.revision);
    if (result.outcome === "reloaded" || result.outcome === "merged") notify(tr("The file {0} was changed by another editor and was {1}", event.path, result.outcome === "merged" ? tr("merged with your changes.") : tr("loaded again.")));
    if (result.outcome === "conflict" || result.outcome === "invalid") await this.resolveConflict(event.path);
    this.render();
  }

  // The local server stopped or came back. A restarted server has no project
  // open, so the one in this window is opened again; unsaved edits stay.
  async #serverChanged(online) {
    if (!online) {
      this.setStatus(tr("The Designer server is not running"));
      notify(offlineMessage, "warning");
      return;
    }
    try {
      if (this.project) await this.host.open(this.project.path);
      this.setStatus(tr("The Designer server is connected again"));
      notify(tr("The Designer server is connected again."));
    } catch (error) {
      notify(error.message, "error");
    }
  }

  async resolveConflict(path) {
    const conflict = this.workspace.conflicts.get(path);
    if (!conflict) return;
    const body = conflict.parseError ?
      [h("p", {}, tr("The file {0} was changed by another program and is not valid JSON now:", path)), h("pre", {}, conflict.parseError), h("p", {}, tr("Your unsaved changes are kept. Fix the file in an editor or overwrite it with your version."))] :
      [h("p", {}, tr("The file {0} was changed by another program and the changes overlap with your unsaved edits:", path)), h("pre", {}, conflict.pointers.join("\n") || tr("whole file")), h("p", {}, tr("The Designer has not overwritten anything. Choose which version to use."))];
    const { id } = await dialog({
      title: tr("Conflicting changes"),
      body,
      buttons: [{ id: "mine", label: tr("Keep mine"), primary: true }, ...(conflict.parseError ? [] : [{ id: "theirs", label: tr("Load from disk") }]), { id: "later", label: tr("Later") }],
      width: "560px"
    });
    if (id === "mine" || id === "theirs") this.workspace.resolveConflict(path, id);
    this.render();
  }

  async revert() {
    if (!this.project) return;
    if (this.workspace.dirtyFiles().length) {
      const { id } = await dialog({ title: tr("Reload from disk"), body: h("p", {}, tr("Unsaved changes will be lost.")), buttons: [{ id: "ok", label: tr("Load"), primary: true }, { id: "cancel", label: tr("Cancel") }] });
      if (id !== "ok") return;
    }
    const doc = this.active;
    await this.#load(this.project);
    if (doc) this.openDocument(doc);
  }

  setStatus(text) {
    this.statusText = text;
    this.status?.render();
  }

  // ------------------------------------------------------------ view

  setMode(mode) {
    this.mode = mode;
    if (mode === "preview") this.selection = [];
    this.render();
  }

  // Label, kind and size of the display the surface shows.
  get viewport() {
    return viewportOf(this.env.index.site, this.view);
  }

  #setView(view) {
    this.view = view;
    this.fit = true;
    this.render();
  }

  setDisplay(id) {
    this.saveSetting("display", id);
    this.#setView({ id });
  }

  setDisplaySize(width, height) {
    const { width: oldWidth, height: oldHeight } = this.viewport;
    this.#setView({ id: this.view.id, width: displaySize(width, oldWidth), height: displaySize(height, oldHeight) });
  }

  rotateDisplay() {
    this.#setView({ ...this.view, rotated: !this.view.rotated });
  }

  editDisplays() {
    this.inspectSite = true;
    this.selection = [];
    this.inspector.reveal = "site:displays";
    this.render();
  }

  setZoom(zoom, fit = false) {
    this.zoom = Math.max(0.25, Math.min(3, zoom));
    this.fit = fit;
    this.render();
  }

  setSimulation(mode) {
    this.simulation = mode;
    this.surface.setSimulation(mode);
    this.render();
  }

  // Nodes of the active tree, for "select all" and the element tree.
  nodesOfActive() {
    const root = this.activeRoot();
    return root ? [...walk(root.node, root.pointer)] : [];
  }

  // ------------------------------------------------------------ keyboard

  #keydown(event) {
    const typing = event.target.closest?.("input, textarea, select, [contenteditable]");
    const key = event.key.length === 1 ? event.key.toLowerCase() : event.key;
    const ctrl = event.ctrlKey || event.metaKey;
    const shortcut = (ctrl ? "Ctrl+" : "") + (event.shiftKey ? "Shift+" : "") + (event.altKey ? "Alt+" : "") + key;
    const global = {
      "Ctrl+s": () => this.save(),
      "Ctrl+o": () => this.openDialog(),
      "F5": () => this.setMode(this.mode === "design" ? "preview" : "design"),
      "Ctrl+=": () => this.setZoom(this.zoom * 1.25),
      "Ctrl++": () => this.setZoom(this.zoom * 1.25),
      "Ctrl+-": () => this.setZoom(this.zoom / 1.25),
      "Ctrl+0": () => this.setZoom(1, true),
      "Ctrl+Shift+d": () => this.bottom.show("diagnostics"),
      "Ctrl+Shift+j": () => this.bottom.show("json")
    };
    // Inside text fields, Ctrl+Z, Ctrl+C and friends belong to the field.
    const editing = typing ? {} : {
      "Ctrl+z": () => this.undo(),
      "Ctrl+y": () => this.redo(),
      "Ctrl+Shift+z": () => this.redo(),
      "Ctrl+c": () => this.copy(),
      "Ctrl+x": () => this.cut(),
      "Ctrl+v": () => this.paste(),
      "Ctrl+d": () => this.run(this.commands.duplicate(this.selectedTargets())),
      "Ctrl+g": () => this.attempt(() => this.commands.group(this.selectedTargets())),
      "Ctrl+Shift+g": () => this.selection[0] && this.run(this.commands.ungroup(this.selectedTargets()[0])),
      "Ctrl+a": () => this.surface.selectAllSiblings(),
      "Delete": () => this.deleteSelection(),
      "Escape": () => this.surface.cancelGesture() || this.select([]),
      "Alt+ArrowUp": () => this.selectParent()
    };
    // Lists, check boxes and sliders have no undo of their own: Ctrl+Z there
    // undoes the last change of the document, as in other Windows editors.
    const history = typing && !typing.matches("textarea, [contenteditable], input:not([type=checkbox], [type=radio], [type=range], [type=color])") ? {
      "Ctrl+z": () => this.undo(),
      "Ctrl+y": () => this.redo(),
      "Ctrl+Shift+z": () => this.redo()
    } : {};
    const action = global[shortcut] ?? editing[shortcut] ?? history[shortcut];
    if (action) {
      event.preventDefault();
      action();
      return;
    }
    if (!typing && !event.altKey && event.key.startsWith("Arrow") && this.mode === "design") {
      const step = event.shiftKey ? 10 : 1;
      if (ctrl ? this.surface.resizeBy(event.key, step) : this.surface.nudge(event.key, step)) event.preventDefault();
    }
  }
}
