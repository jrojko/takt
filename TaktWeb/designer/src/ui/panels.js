// Left pane: project explorer (web, pages, libraries), element tree of the
// active document, component catalog from the Takt compiler, widget
// libraries (project and shared) and assets.

import { dialog, h, icon, notify, prompt, showMenu } from "./dom.js";
import { SITE, contentOf, walk } from "../core/project.js";
import { normalize } from "../core/catalog.js";
import { describe } from "../core/bindings.js";
import { slug } from "./ribbon.js";
import { locale, tr, webText } from "../i18n.js";

const tabs = [
  ["project", tr("Project"), "folder"],
  ["elements", tr("Elements"), "tree"],
  ["catalog", tr("Components"), "catalog"],
  ["widgets", tr("Widgets"), "widget"],
  ["assets", tr("Assets"), "image"]
];

export class LeftPane {
  constructor(app) {
    this.app = app;
    this.tab = app.settings.leftTab ?? "project";
    this.tabBar = h("div", { class: "pane-tabs", role: "tablist" });
    this.body = h("div", { class: "pane-body" });
    this.footer = h("div");
    this.element = h("aside", { class: "pane pane-left", "aria-label": tr("Explorer") }, this.tabBar, this.body, this.footer);
    this.catalogSelection = [];
    this.catalogAnchor = null;
    this.search = "";
    this.profileFilter = "";
    this.catalogView = "rooms";
    this.expanded = new Set(["Dum"]);
  }

  render() {
    const app = this.app;
    const signature = JSON.stringify([this.tab, app.surface.version, app.selection.map(item => item.file + item.pointer), app.active?.id ?? app.active?.qualified, app.catalogState.revision ?? app.catalogState.status, app.sharedFiles.length, this.catalogSelection, this.search, this.profileFilter, this.catalogView, [...this.expanded], app.project?.path, app.inspectSite, app.sharedLibraryFolder, app.missingLibraries().join()]);
    if (signature === this.signature) return;
    this.signature = signature;
    this.tabBar.replaceChildren(...tabs.map(([id, label, iconName]) => h("button", {
      type: "button", class: "pane-tab", role: "tab", "aria-selected": String(this.tab === id),
      onclick: () => { this.tab = id; app.saveSetting("leftTab", id); this.render(); }
    }, icon(iconName, 14), label)));
    const scroll = this.body.scrollTop;
    const focused = this.element.contains(document.activeElement) ? document.activeElement.dataset.key : null;
    this.footer.replaceChildren();
    this.body.replaceChildren(...[this[this.tab]()].flat().filter(Boolean));
    this.body.scrollTop = scroll;
    if (focused) {
      const element = this.element.querySelector("[data-key=\"" + focused + "\"]");
      element?.focus();
      if (element?.setSelectionRange) element.setSelectionRange(element.value.length, element.value.length);
    }
  }

  #needProject() {
    if (!this.app.project) return h("div", { class: "pane-message" }, h("strong", {}, tr("No project is open")), tr("File → Open project… (Ctrl+O)"));
    if (!this.app.env.index.site) return h("div", { class: "pane-message" }, h("strong", {}, tr("The project has no web")), tr("Create a web on the canvas."));
    return null;
  }

  row({ label, secondary, iconName, depth = 0, selected = false, badge, badgeClass, onclick, ondblclick, oncontextmenu, twisty, cls = "", title, key }) {
    const element = h("div", { class: "tree-row " + cls, role: "treeitem", "aria-selected": String(selected), title: title ?? "", style: { paddingLeft: 4 + depth * 14 + "px" }, tabindex: "-1", dataset: key ? { key } : null },
      twisty !== undefined ? h("button", { type: "button", class: "twisty", tabindex: "-1", "aria-label": twisty?.open ? tr("Collapse") : tr("Expand"), onclick: event => { event.stopPropagation(); twisty.toggle?.(); } }, twisty === null ? null : icon(twisty.open ? "chevronDown" : "chevronRight", 12)) : null,
      iconName ? icon(iconName, 14) : null,
      h("span", { class: "label" }, label),
      secondary ? h("span", { class: "secondary" }, secondary) : null,
      badge !== undefined && badge !== null ? h("span", { class: "badge " + (badgeClass ?? "") }, badge) : null);
    if (onclick) element.addEventListener("click", onclick);
    if (ondblclick) element.addEventListener("dblclick", ondblclick);
    if (oncontextmenu) element.addEventListener("contextmenu", event => { event.preventDefault(); oncontextmenu(event); });
    return element;
  }

  // ------------------------------------------------------------ project

  project() {
    const missing = this.#needProject();
    const app = this.app;
    if (!app.project) return missing;
    const out = [h("div", { class: "pane-title" }, icon("folder"), h("span", {}, app.project.name), h("span", { class: "sub" }, app.project.projectFile))];
    out.push(this.#catalogNotice());
    if (missing) return out.concat(missing);
    out.push(this.#libraryNotice());
    const index = app.env.index;
    const site = index.site;
    out.push(h("div", { class: "tree", role: "tree" },
      this.row({ label: site.title, secondary: "site.json", iconName: "settings", selected: Boolean(app.inspectSite) && !app.selection.length, onclick: () => { app.inspectSite = true; app.selection = []; app.render(); } }),
      h("div", { class: "tree-group" }, tr("Pages")),
      ...this.#pageRows(),
      this.row({ label: tr("New page…"), iconName: "pageAdd", cls: "muted", onclick: () => app.ribbon.newPage() }),
      h("div", { class: "tree-group" }, tr("Widget libraries")),
      ...index.libraries.map(library => this.row({
        label: library.namespace, secondary: library.path.startsWith("shared:") ? tr("shared") : library.path, iconName: "widget",
        badge: library.widgets.length, onclick: () => { this.tab = "widgets"; this.render(); }
      }))));
    return out;
  }

  #pageRows() {
    const app = this.app;
    const index = app.env.index;
    const children = new Map();
    for (const page of index.pages) {
      const parent = page.page.parent && index.page(page.page.parent) ? page.page.parent : "";
      if (!children.has(parent)) children.set(parent, []);
      children.get(parent).push(page);
    }
    const rows = [];
    const add = (parent, depth) => {
      for (const page of children.get(parent) ?? []) {
        const errors = app.diagnostics.filter(d => d.file === page.path && d.severity === "error").length;
        rows.push(this.row({
          label: page.page.title, secondary: page.id + (index.site.defaultPage === page.id ? tr(" · home") : ""), iconName: "page", depth,
          selected: app.active?.kind === "page" && app.active.id === page.id && !app.inspectSite,
          badge: errors ? errors : app.workspace.isDirty(page.path) ? "●" : null, badgeClass: errors ? "error" : "",
          title: page.path,
          onclick: () => { app.inspectSite = false; app.openDocument({ kind: "page", id: page.id }); },
          oncontextmenu: event => this.#pageMenu(page, event.clientX, event.clientY)
        }));
        add(page.id, depth + 1);
      }
    };
    add("", 0);
    return rows;
  }

  #pageMenu(page, x, y) {
    const app = this.app;
    const site = app.env.index.site;
    const pages = site.pages;
    const position = pages.indexOf(page.path);
    showMenu([
      { label: tr("Open"), icon: "open", run: () => app.openDocument({ kind: "page", id: page.id }) },
      { label: tr("Rename…"), icon: "edit", run: () => this.retitlePage(page) },
      { label: tr("Change the ID…"), icon: "edit", run: () => this.renamePage(page.id) },
      { label: tr("Duplicate"), icon: "duplicate", run: () => this.duplicatePage(page) },
      { label: tr("Set as home page"), icon: "check", disabled: site.defaultPage === page.id, run: () => app.run(app.commands.setValue(SITE, "/defaultPage", page.id, tr("Change the home page"))) },
      "-",
      { label: tr("Move up"), icon: "arrowUp", disabled: position === 0, run: () => app.run(app.commands.movePage(page.id, -1)) },
      { label: tr("Move down"), icon: "arrowDown", disabled: position === pages.length - 1, run: () => app.run(app.commands.movePage(page.id, 1)) },
      "-",
      { label: tr("Delete the page"), icon: "delete", run: () => this.deletePage(page) }
    ], x, y);
  }

  async retitlePage(page) {
    const title = await prompt(tr("Rename the page"), tr("Page name"), page.page.title);
    if (title) this.app.run({ label: tr("Rename the page"), operations: [{ file: page.path, op: "replace", path: "/title", value: title }] });
  }

  async renamePage(id) {
    const app = this.app;
    const references = app.env.index.pageReferences(id).length;
    const next = await prompt(tr("Change the page ID"), tr("New page ID (address)"), id, {
      hint: tr("References to the page ({0}) in the navigation, links and actions are updated automatically. The page file is not renamed.", references),
      validate: value => /^[a-z][a-z0-9-]*$/.test(value) ? (value !== id && app.env.index.page(value) ? tr("A page with this ID already exists.") : null) : tr("Invalid ID.")
    });
    if (!next || next === id) return;
    const command = app.attempt(() => app.commands.renamePage(id, next));
    if (command) {
      for (const doc of app.documents) if (doc.kind === "page" && doc.id === id) doc.id = next;
      app.render();
    }
  }

  async duplicatePage(page) {
    const app = this.app;
    const title = webText(app.env.index.site, "{0} (copy)", page.page.title);
    let id = slug(title);
    for (let i = 2; app.env.index.page(id); i++) id = slug(title) + "-" + i;
    if (app.attempt(() => app.commands.addPage({ id, title, template: page.id }))) app.openDocument({ kind: "page", id });
  }

  async deletePage(page) {
    const app = this.app;
    const { id } = await dialog({ title: tr("Delete the page"), body: h("p", {}, tr("Delete the page “{0}”? The file {1} will be deleted when you save. The action can be undone (Ctrl+Z).", page.page.title, page.path)), buttons: [{ id: "ok", label: tr("Delete"), primary: true }, { id: "cancel", label: tr("Cancel") }] });
    if (id === "ok") app.attempt(() => app.commands.deletePage(page.id));
  }

  // ------------------------------------------------------------ element tree

  elements() {
    const app = this.app;
    const missing = this.#needProject();
    if (missing) return missing;
    const root = app.activeRoot();
    if (!root) return h("div", { class: "pane-message" }, tr("Open a page or a widget."));
    const rows = [];
    const collapsed = this.collapsedNodes ??= new Set();
    for (const entry of walk(root.node, root.pointer)) {
      // A placed element and its content are one row.
      if (entry.slot === "child" && entry.parent.type === "place") continue;
      const depth = (entry.pointer.slice(root.pointer.length).match(/\/(children|template|cell)(?=\/|$)/g) ?? []).length;
      if ([...collapsed].some(pointer => entry.pointer.startsWith(pointer + "/"))) continue;
      const { node, pointer: own } = contentOf({ file: root.file, ...entry });
      const contract = app.contracts.get(node.type);
      const hasChildren = Boolean(node.children?.length || node.template || node.child || node.columns?.length);
      const nested = pointer => /\/(children|template|child|columns)\//.test(pointer.slice((pointer.startsWith(own + "/") ? own : entry.pointer).length));
      const selected = app.selection.some(item => item.node === entry.node);
      const errors = app.diagnostics.filter(d => d.file === root.file && (d.pointer === entry.pointer || (d.pointer.startsWith(entry.pointer + "/") && !nested(d.pointer)))).length;
      rows.push(this.row({
        label: this.#nodeLabel(node), secondary: entry.slot === "template" ? tr("template") : node.id ?? entry.node.id ?? "", iconName: node.type, depth,
        selected, cls: errors ? "error" : "", badge: errors || null, badgeClass: "error",
        twisty: hasChildren ? { open: !collapsed.has(entry.pointer), toggle: () => { if (collapsed.has(entry.pointer)) collapsed.delete(entry.pointer); else collapsed.add(entry.pointer); this.signature = null; this.render(); } } : null,
        title: entry.pointer + (contract ? " · " + contract.title : ""),
        onclick: event => app.select([{ file: root.file, pointer: entry.pointer, node: entry.node }], { toggle: event.ctrlKey || event.metaKey }),
        oncontextmenu: event => {
          if (!selected) app.select([{ file: root.file, pointer: entry.pointer, node: entry.node }]);
          app.surface.contextMenu(event.clientX, event.clientY);
        }
      }));
    }
    return [h("div", { class: "pane-title" }, icon("tree"), h("span", {}, tr("Elements")), h("span", { class: "sub" }, root.file)), h("div", { class: "tree", role: "tree" }, rows)];
  }

  #nodeLabel(node) {
    const app = this.app;
    const contract = app.contracts.get(node.type);
    if (node.type === "widget") return app.env.index.widgets.get(node.widget)?.definition.title ?? node.widget;
    if (node.type === "marker") return tr("Marker · {0}", node.label ?? "");
    const text = typeof node.label === "string" ? node.label : typeof node.title === "string" ? node.title : typeof node.text === "string" ? node.text : null;
    if (text) return contract.title + " · " + text;
    if (node.value && typeof node.value === "object") return contract.title + " · " + describe(node.value, app.env.catalog);
    return contract?.title ?? node.type;
  }

  // ------------------------------------------------------------ catalog

  // The web uses shared libraries that are not in the shared folder.
  #libraryNotice() {
    const app = this.app;
    const missing = app.missingLibraries();
    if (!missing.length) return null;
    return h("div", { class: "pane-message warning" },
      h("strong", {}, missing.length === 1 ? tr("The shared library {0} is missing", missing[0]) : tr("The shared libraries {0} are missing", missing.join(", "))),
      tr("The web uses it, but it is not in the folder {0}. Choose the folder with the library or copy the library into the folder; the Designer then loads it by itself.", app.sharedLibraryFolder),
      h("div", { style: { display: "flex", gap: "6px", flexWrap: "wrap" } },
        h("button", { type: "button", class: "btn primary", onclick: () => app.chooseSharedLibrary() }, icon("folder"), tr("Choose the library folder…")),
        ...missing.filter(name => app.sampleLibraries?.includes(name)).map(name =>
          h("button", { type: "button", class: "btn", onclick: () => app.copySampleLibrary(name) }, icon("plus"), tr("Copy the sample “{0}”", name)))));
  }

  #catalogNotice() {
    const app = this.app;
    const state = app.catalogState;
    if (state.status === "ok") return null;
    return h("div", { class: "pane-message warning" },
      h("strong", {}, state.status === "invalid" ? tr("The component catalog cannot be loaded") : tr("The component catalog is missing")),
      state.status === "invalid" ? state.message : tr("The project has to be built. The Takt compiler writes the catalog to {0}. Without it the Designer offers no devices.", state.path ?? tr("the output folder of the project")),
      h("div", {}, h("button", { type: "button", class: "btn primary", disabled: !app.canBuild, onclick: () => app.build() }, icon("build"), tr("Build project"))));
  }

  searchCatalog(text) {
    this.tab = "catalog";
    this.search = text;
    this.render();
  }

  catalog() {
    const app = this.app;
    if (!app.project) return this.#needProject();
    const notice = this.#catalogNotice();
    if (notice) return notice;
    const catalog = app.env.catalog;
    const devices = catalog.search(this.search, this.profileFilter || undefined);
    const usages = app.env.index.site ? app.env.index.deviceUsages(id => Boolean(catalog.device(id))) : new Map();
    const search = h("label", { class: "search-box" }, icon("search"), h("input", { type: "search", placeholder: tr("Search name, path, room"), value: this.search, dataset: { key: "catalog-search" } }));
    search.querySelector("input").addEventListener("input", event => { this.search = event.target.value; this.render(); });
    const out = [
      h("div", { class: "pane-toolbar" }, search),
      h("div", { class: "chips" },
        h("button", { type: "button", class: "chip", "aria-pressed": String(!this.profileFilter), onclick: () => { this.profileFilter = ""; this.render(); } }, tr("All {0}", catalog.devices.length)),
        [...catalog.profiles.values()].map(profile => h("button", { type: "button", class: "chip", "aria-pressed": String(this.profileFilter === profile.profile), onclick: () => { this.profileFilter = profile.profile; this.render(); } }, profile.title + " " + profile.devices.length)),
        h("span", { style: { flex: 1 } }),
        h("button", { type: "button", class: "chip", "aria-pressed": String(this.catalogView === "paths"), title: tr("Switch between rooms and paths in the program"), onclick: () => { this.catalogView = this.catalogView === "rooms" ? "paths" : "rooms"; this.render(); } }, this.catalogView === "rooms" ? tr("Rooms") : tr("Paths")))
    ];
    const tree = h("div", { class: "tree", role: "tree", "aria-multiselectable": "true" });
    const visible = [];
    const deviceRow = (device, depth) => {
      visible.push(device.id);
      const used = usages.get(device.id)?.length ?? 0;
      const row = this.row({
        label: device.name, secondary: this.catalogView === "rooms" ? device.path : device.group ?? "", iconName: device.profile === "cover" ? "cover" : device.profile === "light" ? "light" : "catalog", depth,
        selected: this.catalogSelection.includes(device.id), badge: used ? tr("used {0}×", used) : null, badgeClass: "used",
        title: tr("{0} · {1} · profile {2}{3}", device.id, device.type, device.profile, device.named ? "" : tr(" · no name")),
        onclick: event => this.#selectDevice(device.id, event, visible),
        ondblclick: () => app.insertDevices([device.id]),
        oncontextmenu: event => {
          if (!this.catalogSelection.includes(device.id)) this.#selectDevice(device.id, {}, visible);
          this.#deviceMenu(event.clientX, event.clientY);
        }
      });
      app.surface.dragSource(row, () => {
        const ids = this.catalogSelection.includes(device.id) ? this.catalogSelection : [device.id];
        return { kind: "devices", ids, label: ids.length > 1 ? tr("{0} component|{0} components", ids.length) : device.name, icon: device.profile === "cover" ? "cover" : "light" };
      });
      return row;
    };
    if (this.catalogView === "rooms") {
      const groups = new Map();
      for (const device of devices) {
        const key = device.group ?? tr("No room");
        if (!groups.has(key)) groups.set(key, []);
        groups.get(key).push(device);
      }
      for (const [group, items] of [...groups].sort(([a], [b]) => a === tr("No room") ? 1 : b === tr("No room") ? -1 : a.localeCompare(b, locale()))) {
        const open = this.search || this.expanded.has("room:" + group);
        tree.append(this.row({ label: group, iconName: "folder", badge: items.length, twisty: { open, toggle: () => this.#toggle("room:" + group) }, onclick: () => this.#toggle("room:" + group) }));
        if (open) for (const device of items) tree.append(deviceRow(device, 1));
      }
    } else {
      const walkTree = (node, depth, path) => {
        for (const [name, child] of node.children) {
          const key = path ? path + "." + name : name;
          const open = this.search || this.expanded.has(key);
          const count = countDevices(child);
          const declaration = catalog.declarations().find(d => d.path === key.replace(/\.\[/g, "["));
          tree.append(this.row({
            label: name, iconName: "folder", depth, badge: count, twisty: { open, toggle: () => this.#toggle(key) },
            onclick: () => this.#toggle(key),
            oncontextmenu: declaration ? event => showMenu([{ label: tr("Create a collection from {0}", declaration.path), icon: "repeat", run: () => this.createCollection({ path: declaration.path, profile: declaration.profile }) }], event.clientX, event.clientY) : null
          }));
          if (open) walkTree(child, depth + 1, key);
        }
        for (const device of node.devices) tree.append(deviceRow(device, depth));
      };
      walkTree(catalog.tree(devices), 0, "");
    }
    if (!devices.length) tree.append(h("div", { class: "pane-message" }, tr("Nothing found.")));
    out.push(tree);
    this.footer.replaceChildren(...[this.#deviceDetails(usages)].filter(Boolean));
    return out;
  }

  #toggle(key) {
    if (this.expanded.has(key)) this.expanded.delete(key); else this.expanded.add(key);
    this.render();
  }

  #selectDevice(id, event, visible) {
    if (event.shiftKey && this.catalogAnchor && visible.includes(this.catalogAnchor)) {
      const a = visible.indexOf(this.catalogAnchor), b = visible.indexOf(id);
      const range = visible.slice(Math.min(a, b), Math.max(a, b) + 1);
      this.catalogSelection = event.ctrlKey ? [...new Set([...this.catalogSelection, ...range])] : range;
    } else if (event.ctrlKey || event.metaKey) {
      this.catalogSelection = this.catalogSelection.includes(id) ? this.catalogSelection.filter(item => item !== id) : [...this.catalogSelection, id];
      this.catalogAnchor = id;
    } else {
      this.catalogSelection = [id];
      this.catalogAnchor = id;
    }
    this.render();
    this.app.inspector.render();
  }

  #deviceMenu(x, y) {
    const app = this.app;
    const catalog = app.env.catalog;
    const ids = this.catalogSelection;
    const first = catalog.device(ids[0]);
    if (!first) return;
    const target = app.insertionPoint();
    const canvas = app.contracts.get(target?.parent?.type)?.layout === "canvas";
    const sameProfile = ids.every(id => catalog.device(id).profile === first.profile);
    const options = sameProfile ? app.commands.representations(first, canvas ? "canvas" : "flow") : [];
    showMenu([
      { label: ids.length > 1 ? tr("Insert {0} component|Insert {0} components", ids.length) : tr("Insert into the page"), icon: "plus", disabled: !target, run: () => app.insertDevices(ids) },
      ...options.map(option => ({ label: tr("Insert as: {0}", option.title), icon: option.widget ? "widget" : option.id === "marker" ? "marker" : "value", disabled: !target, run: () => app.insertDevices(ids, undefined, option.id) })),
      "-",
      { label: tr("Create a collection ({0})", catalog.profile(first.profile)?.title ?? first.profile), icon: "repeat", disabled: !target || canvas, run: () => this.createCollection({ profile: first.profile }) },
      { label: tr("Find usages"), icon: "search", run: () => this.findUsages(ids[0]) },
      "-",
      { label: ids.length > 1 ? tr("Set the room…") : tr("Name and room…"), icon: "edit", disabled: !app.env.index.site, run: () => this.editComponents(ids) }
    ], x, y);
  }

  createCollection(criteria) {
    const app = this.app;
    const target = app.insertionPoint();
    if (!target) return notify(tr("Select the container on the page to insert the collection into."), "warning");
    app.attempt(() => app.commands.createCollection(target.file, target.parentPointer, target.index, criteria));
  }

  findUsages(id) {
    const app = this.app;
    const usages = app.env.index.deviceUsages(value => Boolean(app.env.catalog.device(value))).get(id) ?? [];
    if (!usages.length) return notify(tr("The component {0} is not used on any page yet.", id));
    const [first] = usages;
    const page = app.env.index.pageFile(first.file);
    if (page) app.openDocument({ kind: "page", id: page.id });
    app.select(usages.filter(usage => usage.file === first.file).map(usage => ({ file: usage.file, pointer: usage.pointer })));
    notify(tr("The component is used in {0} place{1}|The component is used in {0} places{1}", usages.length, usages.some(u => u.file !== first.file) ? tr(" (the first page is shown).") : "."));
  }

  async editComponents(ids) {
    const app = this.app;
    const catalog = app.env.catalog;
    const first = catalog.device(ids[0]);
    const groups = [...new Set(catalog.devices.map(device => device.group).filter(Boolean))].sort((a, b) => a.localeCompare(b, locale()));
    const name = h("input", { class: "text", name: "name", value: ids.length === 1 && first.named ? first.name : "", placeholder: ids.length === 1 ? first.path : tr("(no change)"), disabled: ids.length > 1 });
    const group = h("input", { class: "text", name: "group", value: ids.every(id => catalog.device(id).group === first.group) ? first.group ?? "" : "", list: "takt-groups", placeholder: tr("no room") });
    const { id, values } = await dialog({
      title: ids.length > 1 ? tr("Room for {0} component|Room for {0} components", ids.length) : tr("Component {0}", first.path),
      body: [
        ids.length === 1 ? h("label", { class: "dialog-field" }, tr("Name shown on the web"), name) : null,
        h("label", { class: "dialog-field" }, tr("Room (group)"), group, h("datalist", { id: "takt-groups" }, groups.map(item => h("option", { value: item })))),
        h("p", { class: "dialog-hint" }, tr("Names and rooms are saved in the web (site.json → components) as long as the Takt catalog does not provide them."))
      ]
    });
    if (id !== "ok") return;
    app.run(app.commands.setComponents(ids, ids.length === 1 ? { name: values.name, group: values.group } : { group: values.group }));
  }

  #deviceDetails(usages) {
    const catalog = this.app.env.catalog;
    if (this.catalogSelection.length !== 1) {
      return this.catalogSelection.length ? h("div", { class: "details" }, h("h3", {}, tr("{0} selected component|{0} selected components", this.catalogSelection.length)), tr("Drag them onto the canvas or use the context menu.")) : null;
    }
    const device = catalog.device(this.catalogSelection[0]);
    if (!device) return null;
    const profile = catalog.profile(device.profile);
    return h("div", { class: "details" },
      h("h3", {}, device.name),
      h("table", {},
        h("tr", {}, h("th", {}, tr("Path")), h("td", {}, h("code", {}, device.path))),
        h("tr", {}, h("th", {}, tr("Type")), h("td", {}, tr("{0} · profile {1}", device.type, device.profile))),
        h("tr", {}, h("th", {}, tr("Usage")), h("td", {}, String(usages.get(device.id)?.length ?? 0) + "×")),
        Object.entries(device.properties).map(([name, property]) => h("tr", {}, h("th", {}, name), h("td", {}, property.type + (property.unit ? " [" + property.unit + "]" : "") + (property.min !== undefined ? " " + property.min + "–" + property.max : "") + (property.writable ? tr(" · write") : tr(" · read"))))),
        Object.entries(device.commands ?? {}).map(([name, params]) => h("tr", {}, h("th", {}, name + "()"), h("td", {}, tr("command") + (Object.keys(params).length ? " (" + Object.entries(params).map(([p, t]) => p + ": " + t).join(", ") + ")" : ""))))),
      profile ? null : null);
  }

  // ------------------------------------------------------------ widgets

  widgets() {
    const app = this.app;
    const missing = this.#needProject();
    if (missing) return missing;
    const index = app.env.index;
    const libraries = index.libraries.filter(library => library.present).map(library => ({ ...library, attached: true }));
    for (const library of app.sharedLibraries()) {
      if (!index.libraries.some(item => item.path === library.path || item.namespace === library.namespace)) libraries.push({ ...library, attached: false });
    }
    const usage = new Map();
    for (const root of index.roots()) for (const { node } of walk(root.value, root.pointer)) if (node.type === "widget") usage.set(node.widget, (usage.get(node.widget) ?? 0) + 1);
    const tree = h("div", { class: "tree", role: "tree" });
    for (const library of libraries) {
      const shared = library.path.startsWith("shared:");
      tree.append(h("div", { class: "tree-group", title: library.info?.description ?? "" }, (library.info?.title ? library.info.title + " (" + library.namespace + ")" : library.namespace) + (shared ? tr(" · shared library") : tr(" · project library")) + (library.attached ? "" : tr(" · not used in the project yet"))));
      for (const { name, qualified, definition } of library.widgets) {
        const row = this.row({
          label: definition.invalid ? tr("{0} (invalid JSON)", name) : definition.title ?? name, secondary: qualified + (definition.representation ? " · " + definition.representation : ""), iconName: "widget",
          badge: usage.get(qualified) ? usage.get(qualified) + "×" : null, badgeClass: "used",
          selected: app.active?.kind === "widget" && app.active.qualified === qualified,
          title: tr("Double-click: edit · Drag onto the canvas: insert"),
          ondblclick: () => this.openWidget(library, qualified),
          onclick: () => this.openWidget(library, qualified),
          oncontextmenu: event => showMenu([
            { label: tr("Edit the widget"), icon: "edit", run: () => this.openWidget(library, qualified) },
            { label: tr("Insert into the page"), icon: "plus", disabled: !app.activeRoot(), run: () => app.insertWidget(qualified) },
            "-",
            { label: tr("Rename…"), icon: "edit", disabled: !library.attached, run: () => this.renameWidget(qualified) },
            { label: tr("Delete the widget"), icon: "delete", disabled: !library.attached, run: () => this.deleteWidget(qualified) }
          ], event.clientX, event.clientY)
        });
        app.surface.dragSource(row, () => ({ kind: "widget", qualified, label: definition.title ?? qualified, icon: "widget" }));
        tree.append(row);
      }
    }
    return [
      h("div", { class: "pane-title" }, icon("widget"), h("span", {}, tr("Widgets")), h("span", { class: "sub" }, app.sharedLibraryFolder ?? "")),
      h("div", { class: "pane-toolbar" },
        h("button", { type: "button", class: "btn small", onclick: () => this.newWidget() }, icon("plus", 14), tr("New widget")),
        h("button", { type: "button", class: "btn small", onclick: async () => { await app.reloadShared(); this.signature = null; this.render(); } }, icon("refresh", 14), tr("Refresh"))),
      this.#libraryNotice(),
      tree,
      h("p", { class: "pane-message" }, h("button", { type: "button", class: "btn small", onclick: () => app.chooseSharedLibrary() }, icon("folder", 14), tr("Change the library folder…")), tr(" The shared library is common to all projects on this computer ({0}). It is added to a project as the reference shared:<name> on first use.", app.sharedLibraryFolder ?? ""))
    ];
  }

  // Shared widgets may be used by other projects too; those are not fixed.
  #sharedWarning(widget) {
    return widget.path.startsWith("shared:") ? tr(" The widget is in a shared library: the Designer does not fix other projects that use it and reports an unknown widget in them.") : "";
  }

  async renameWidget(qualified) {
    const app = this.app;
    const widget = app.env.index.widgets.get(qualified);
    if (!widget) return;
    const references = app.env.index.widgetReferences(qualified).length;
    const next = await prompt(tr("Rename the widget"), tr("New widget name (camelCase)"), widget.name, {
      hint: tr("The file {0} is renamed when you save. References to the widget ({1}) in pages and other widgets are updated automatically.{2}", widget.path.replace(/^shared:/, ""), references, this.#sharedWarning(widget)),
      validate: value => /^[a-z][A-Za-z0-9]*$/.test(value) ? null : tr("The name must start with a lowercase letter and contain only letters and digits.")
    });
    if (!next || next === widget.name) return;
    if (app.attempt(() => app.commands.renameWidget(qualified, next))) app.setStatus(tr("Widget renamed to {0}.{1}; references updated: {2}", widget.library.namespace, next, references));
  }

  async deleteWidget(qualified) {
    const app = this.app;
    const widget = app.env.index.widgets.get(qualified);
    if (!widget) return;
    let command;
    try {
      command = app.commands.deleteWidget(qualified);
    } catch (error) {
      return notify(error.message, "error");
    }
    const { id } = await dialog({ title: tr("Delete the widget"), body: h("p", {}, tr("Delete the widget “{0}” ({1})? The file {2} will be deleted when you save. The action can be undone (Ctrl+Z).{3}", widget.definition.title ?? widget.name, qualified, widget.path.replace(/^shared:/, ""), this.#sharedWarning(widget))), buttons: [{ id: "ok", label: tr("Delete"), primary: true }, { id: "cancel", label: tr("Cancel") }] });
    if (id === "ok") app.run(command);
  }

  openWidget(library, qualified) {
    const app = this.app;
    if (!library.attached) app.ensureLibrary(library.namespace);
    if (app.env.index.widgets.has(qualified)) app.openDocument({ kind: "widget", qualified });
  }

  async newWidget() {
    const app = this.app;
    const libraries = this.#writableLibraries();
    const name = h("input", { class: "text", name: "name", value: tr("newWidget") });
    const library = h("select", { class: "select", name: "library" }, libraries.map(item => h("option", { value: item.path }, item.label)));
    const { id, values } = await dialog({ title: tr("New widget"), body: [h("label", { class: "dialog-field" }, tr("Name (camelCase)"), name), h("label", { class: "dialog-field" }, tr("Library"), library)] });
    if (id !== "ok") return;
    const target = libraries.find(item => item.path === values.library);
    if (!target.attached) app.ensureLibrary(target.namespace);
    const definition = { title: values.name, representation: "card", inputs: { device: { type: "component", profile: [...app.env.catalog.profiles.keys()][0] ?? "light" } }, body: { type: "column", children: [{ type: "text", text: webText(app.env.index.site, "New widget") }] } };
    const result = app.attempt(() => app.commands.createWidget(target.path, values.name, definition));
    if (result) app.openDocument({ kind: "widget", qualified: target.namespace + "." + values.name });
  }

  #writableLibraries() {
    const app = this.app;
    const result = app.env.index.libraries.map(library => ({ path: library.path, namespace: library.namespace, label: library.namespace + (library.path.startsWith("shared:") ? tr(" (shared)") : tr(" (project, {0})", library.path)), attached: true }));
    for (const library of app.sharedLibraries()) {
      if (!result.some(item => item.path === library.path || item.namespace === library.namespace)) result.push({ path: library.path, namespace: library.namespace, label: tr("{0} (shared, not used yet)", library.namespace), attached: false });
    }
    return result;
  }

  async extractWidget() {
    const app = this.app;
    const [item] = app.selection;
    if (!item) return;
    const libraries = this.#writableLibraries();
    const name = h("input", { class: "text", name: "name", value: tr("newWidget") });
    const library = h("select", { class: "select", name: "library" }, libraries.map(entry => h("option", { value: entry.path }, entry.label)));
    const { id, values } = await dialog({
      title: tr("Create a widget from the selection"),
      body: [h("label", { class: "dialog-field" }, tr("Widget name"), name), h("label", { class: "dialog-field" }, tr("Library"), library),
        h("p", { class: "dialog-hint" }, tr("Components bound directly become widget inputs, a selection into the page state becomes a widget event. The selection is replaced by an instance."))]
    });
    if (id !== "ok") return;
    const target = libraries.find(entry => entry.path === values.library);
    if (!target.attached) app.ensureLibrary(target.namespace);
    app.attempt(() => app.commands.extractWidget({ file: item.file, pointer: item.pointer }, target.path, values.name));
  }

  // ------------------------------------------------------------ assets

  assets() {
    const app = this.app;
    const missing = this.#needProject();
    if (missing) return missing;
    const site = app.env.index.site;
    return [
      h("div", { class: "pane-toolbar" }, h("button", { type: "button", class: "btn small", onclick: () => this.importAsset() }, icon("plus", 14), tr("Import an image…"))),
      h("div", { class: "tree" }, Object.entries(site.assets ?? {}).map(([id, path]) => h("div", { class: "tree-row", style: { height: "auto", padding: "4px 6px", alignItems: "flex-start" } },
        h("img", { src: "/project/" + path, alt: "", style: { width: "64px", height: "44px", objectFit: "contain", background: "#fff", border: "1px solid var(--stroke)", borderRadius: "3px" } }),
        h("span", { style: { display: "grid" } }, h("strong", {}, id), h("small", { class: "secondary" }, path)))))
    ];
  }

  importAsset() {
    const app = this.app;
    const input = h("input", { type: "file", accept: "image/svg+xml,image/png,image/jpeg,image/webp" });
    input.addEventListener("change", async () => {
      const file = input.files[0];
      if (!file) return;
      const name = file.name.normalize("NFD").replace(/\p{Diacritic}/gu, "").replace(/[^A-Za-z0-9_.-]+/g, "-");
      const path = "assets/" + name;
      await app.host.asset(path, await file.arrayBuffer());
      const id = name.replace(/\.[^.]+$/, "").toLowerCase().replace(/[^a-z0-9-]+/g, "-");
      app.run(app.commands.setValue(SITE, "/assets/" + id, path, tr("Import image {0}", name)));
      this.tab = "assets";
      this.render();
    });
    input.click();
  }
}

function countDevices(node) {
  let count = node.devices.length;
  for (const child of node.children.values()) count += countDevices(child);
  return count;
}

export { normalize };
