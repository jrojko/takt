// Title bar with the quick access toolbar, the ribbon and the File
// backstage, in the manner of Office and other Windows applications.

import { h, icon, projectName, prompt, wrappablePath } from "./dom.js";
import { MAX_DISPLAY, MIN_DISPLAY, displaysOf } from "../core/displays.js";
import { language, locale, tr } from "../i18n.js";

const simulations = [
  { id: "normal", label: tr("Normal operation"), icon: "play" },
  { id: "slow", label: tr("Slow response"), icon: "simulation" },
  { id: "stale", label: tr("Stale data"), icon: "warning" },
  { id: "offline", label: tr("Connection lost"), icon: "error" },
  { id: "rejected", label: tr("Command rejected"), icon: "close" }
];

export class Ribbon {
  constructor(app) {
    this.app = app;
    this.tab = "home";
    this.titlebar = h("header", { class: "titlebar" });
    this.element = h("div", { class: "ribbon" });
    this.backstage = null;
  }

  button(label, iconName, run, { large = false, disabled = false, pressed, title, shortcut, save = false } = {}) {
    const element = h("button", {
      type: "button", class: "rb " + (large ? "large" : "small"), disabled, "data-save": save ? "" : null,
      title: (title ?? label) + (shortcut ? " (" + shortcut + ")" : ""), "aria-pressed": pressed === undefined ? null : String(pressed)
    }, icon(iconName, large ? 26 : 16), h("span", {}, label));
    element.addEventListener("click", run);
    return element;
  }

  group(label, ...items) {
    return h("div", { class: "ribbon-group", role: "group", "aria-label": label }, h("div", { class: "ribbon-group-items" }, items), h("div", { class: "ribbon-group-label" }, label));
  }

  stack(...items) {
    return h("div", { class: "ribbon-stack" }, items);
  }

  render() {
    const app = this.app;
    const ws = app.workspace;
    const dirty = ws.dirtyFiles().length > 0;
    const undo = ws.undoStack.at(-1);
    const redo = ws.redoStack.at(-1);
    const doc = app.active;
    const docTitle = doc ? (doc.kind === "page" ? app.env.index.page(doc.id)?.page.title : doc.qualified) : null;
    this.titlebar.replaceChildren(
      h("span", { class: "app-mark", "aria-hidden": "true" }, "T"),
      h("div", { class: "qat" },
        this.#icon("save", tr("Save (Ctrl+S)"), () => app.save(), !dirty, { "data-save": "" }),
        this.#icon("undo", tr("Undo{0} (Ctrl+Z)", undo ? ": " + undo.label : ""), () => app.undo(), !undo),
        this.#icon("redo", tr("Redo{0} (Ctrl+Y)", redo ? ": " + redo.label : ""), () => app.redo(), !redo)),
      h("span", { class: "doc-title" }, app.project ? [h("strong", {}, app.project.name + (dirty ? " ●" : "")), docTitle ? " – " + docTitle : "", " – Takt Web Designer"] : "Takt Web Designer"),
      h("span", { class: "spacer" }),
      this.#search(),
      this.#icon(app.theme === "dark" ? "theme" : "theme", app.theme === "dark" ? tr("Light theme") : tr("Dark theme"), () => app.setTheme(app.theme === "dark" ? "light" : "dark")));

    const tabs = [["home", tr("Home")], ["insert", tr("Insert")], ["arrange", tr("Arrange")], ["view", tr("View")], ["simulation", tr("Simulation")]];
    const tabBar = h("div", { class: "ribbon-tabs", role: "tablist" },
      h("button", { type: "button", class: "ribbon-tab file", onclick: () => this.openBackstage() }, tr("File")),
      tabs.map(([id, label]) => h("button", {
        type: "button", class: "ribbon-tab", role: "tab", "aria-selected": String(this.tab === id),
        onclick: () => { this.tab = id; this.render(); }
      }, label)));
    const body = h("div", { class: "ribbon-body", role: "tabpanel" }, this[this.tab]());
    this.element.replaceChildren(tabBar, body);
    if (this.backstage) this.renderBackstage();
  }

  #icon(name, title, run, disabled = false, attributes = {}) {
    return h("button", { type: "button", class: "icon-btn", title, "aria-label": title, disabled, onclick: run, ...attributes }, icon(name));
  }

  // The full render waits for the next animation frame, which a busy page
  // (a large floor plan) can delay. Save follows the document at once, so a
  // click right after an edit is not lost on a stale disabled button.
  syncSave() {
    const clean = this.app.workspace.dirtyFiles().length === 0;
    for (const button of document.querySelectorAll("[data-save]")) button.disabled = clean;
  }

  #search() {
    const input = h("input", { type: "search", placeholder: tr("Search for a component (Ctrl+E)"), "aria-label": tr("Search for a component") });
    input.addEventListener("keydown", event => {
      if (event.key === "Enter") this.app.left.searchCatalog(input.value);
    });
    if (!this.searchBound) {
      this.searchBound = true;
      document.addEventListener("keydown", event => {
        if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "e") {
          event.preventDefault();
          this.titlebar.querySelector(".search-box input")?.focus();
        }
      });
    }
    return h("label", { class: "search-box" }, icon("search"), input);
  }

  home() {
    const app = this.app;
    const has = app.selection.length > 0;
    const design = app.mode === "design";
    const undo = app.workspace.undoStack.at(-1);
    const redo = app.workspace.redoStack.at(-1);
    return [
      this.group(tr("Clipboard"),
        this.button(tr("Paste"), "paste", () => app.paste(), { large: true, disabled: !app.clipboard || !design, shortcut: "Ctrl+V" }),
        this.stack(
          this.button(tr("Cut"), "cut", () => app.cut(), { disabled: !has, shortcut: "Ctrl+X" }),
          this.button(tr("Copy"), "copy", () => app.copy(), { disabled: !has, shortcut: "Ctrl+C" }),
          this.button(tr("Copy appearance"), "theme", () => app.copyAppearance(), { disabled: app.selection.length !== 1 })),
        this.stack(this.button(tr("Paste appearance"), "paste", () => app.pasteAppearance(), { disabled: !has || !app.appearance }))),
      this.group(tr("Editing"),
        this.stack(
          this.button(tr("Undo"), "undo", () => app.undo(), { disabled: !undo, title: tr("Undo{0}", undo ? ": " + undo.label : ""), shortcut: "Ctrl+Z" }),
          this.button(tr("Redo"), "redo", () => app.redo(), { disabled: !redo, title: tr("Redo") + (redo ? ": " + redo.label : ""), shortcut: "Ctrl+Y" }),
          this.button(tr("Delete"), "delete", () => app.deleteSelection(), { disabled: !has, shortcut: "Delete" })),
        this.button(tr("Duplicate"), "duplicate", () => app.run(app.commands.duplicate(app.selectedTargets())), { large: true, disabled: !has, shortcut: "Ctrl+D" })),
      this.group(tr("Selection"),
        this.stack(
          this.button(tr("Parent element"), "arrowUp", () => app.selectParent(), { disabled: !has, shortcut: "Alt+↑" }),
          this.button(tr("Select all"), "check", () => app.surface.selectAllSiblings(), { disabled: !app.activeRoot(), shortcut: "Ctrl+A" }),
          this.button(tr("Clear selection"), "close", () => app.select([]), { disabled: !has, shortcut: "Esc" }))),
      this.group(tr("Mode"),
        this.button(tr("Design"), "design", () => app.setMode("design"), { large: true, pressed: design }),
        this.button(tr("Preview"), "preview", () => app.setMode("preview"), { large: true, pressed: !design, shortcut: "F5" })),
      this.group(tr("Project"),
        this.button(tr("Save"), "save", () => app.save(), { large: true, disabled: !app.workspace.dirtyFiles().length, shortcut: "Ctrl+S", save: true }),
        this.button(tr("Build project"), "build", () => app.build(), { large: true, disabled: !app.project || !app.canBuild, title: tr("Build the Takt project and refresh the component catalog") }),
        this.button(tr("Pack for the PLC"), "pack", () => app.pack(), { large: true, disabled: !app.project?.pack || !app.project.hasWeb, title: tr("Save the web and prepare its files in the folder that Mosaic sends to the PLC. Nothing is uploaded to the PLC.") }),
        this.button(tr("Upload the web to the PLC"), "upload", () => app.uploadWeb(), { large: true, disabled: !app.project?.pack || !app.project.hasWeb, title: tr("Pack the web and send only its changed files to the PLC, without the program and without a restart") }),
        this.button(tr("Diagnostics"), "diagnostics", () => app.bottom.show("diagnostics"), { large: true, disabled: !app.project }))
    ];
  }

  insert() {
    const app = this.app;
    const enabled = Boolean(app.activeRoot()) && app.mode === "design";
    const groups = [this.group(tr("Pages"), this.button(tr("New page"), "pageAdd", () => this.newPage(), { large: true, disabled: !app.env.index.site }))];
    for (const [category, descriptors] of app.contracts.palette()) {
      const buttons = descriptors.map(descriptor => {
        const button = this.button(descriptor.title, descriptor.type, () => app.insertElement(descriptor.type), { disabled: !enabled, title: tr("Insert: {0}. You can also drag the element onto the canvas.", descriptor.title) });
        app.surface.dragSource(button, () => ({ kind: "element", type: descriptor.type, label: descriptor.title, icon: descriptor.type }));
        return button;
      });
      const columns = [];
      for (let i = 0; i < buttons.length; i += 3) columns.push(this.stack(...buttons.slice(i, i + 3)));
      groups.push(this.group(category, ...columns));
    }
    groups.push(this.group(tr("Assets"), this.button(tr("Image from a file"), "image", () => app.left.importAsset(), { large: true, disabled: !app.env.index.site })));
    return groups;
  }

  arrange() {
    const app = this.app;
    const placed = app.selection.filter(item => app.contracts.get(item.node.type)?.placement === "canvas");
    const many = placed.length >= 2 && placed.length === app.selection.length;
    const siblings = app.selection.length >= 1;
    const align = mode => () => app.run(app.commands.align(app.selectedTargets(), mode));
    return [
      this.group(tr("Align"),
        this.stack(this.button(tr("Left"), "alignLeft", align("left"), { disabled: !many }), this.button(tr("Center"), "alignCenter", align("center"), { disabled: !many }), this.button(tr("Right"), "alignRight", align("right"), { disabled: !many })),
        this.stack(this.button(tr("Top"), "alignTop", align("top"), { disabled: !many }), this.button(tr("Middle"), "alignMiddle", align("middle"), { disabled: !many }), this.button(tr("Bottom"), "alignBottom", align("bottom"), { disabled: !many }))),
      this.group(tr("Distribute"),
        this.button(tr("Horizontally"), "distributeH", () => app.run(app.commands.distribute(app.selectedTargets(), "horizontal")), { large: true, disabled: placed.length < 3 }),
        this.button(tr("Vertically"), "distributeV", () => app.run(app.commands.distribute(app.selectedTargets(), "vertical")), { large: true, disabled: placed.length < 3 })),
      this.group(tr("Layers"),
        this.button(tr("To front"), "front", () => app.run(app.commands.layer(app.selectedTargets(), 1)), { large: true, disabled: !placed.length }),
        this.button(tr("To back"), "back", () => app.run(app.commands.layer(app.selectedTargets(), -1)), { large: true, disabled: !placed.length })),
      this.group(tr("Group"),
        this.button(tr("Group##verb"), "group", () => app.attempt(() => app.commands.group(app.selectedTargets())), { large: true, disabled: !siblings || placed.length > 0, shortcut: "Ctrl+G" }),
        this.button(tr("Ungroup"), "ungroup", () => app.run(app.commands.ungroup(app.selectedTargets()[0])), { large: true, disabled: app.selection.length !== 1 || !app.selection[0].node.children, shortcut: "Ctrl+Shift+G" })),
      this.group("Widget",
        this.button(tr("Create a widget from the selection"), "widget", () => app.left.extractWidget(), { large: true, disabled: app.selection.length !== 1 }))
    ];
  }

  view() {
    const app = this.app;
    const viewport = app.viewport;
    const size = (value, label, commit) => {
      const input = h("input", { type: "number", class: "text", min: MIN_DISPLAY, max: MAX_DISPLAY, step: 10, value, "aria-label": tr("{0} of the display", label) });
      input.addEventListener("change", () => commit(input.value));
      return h("label", { class: "ribbon-field display-size" }, h("span", {}, label), input, "px");
    };
    const displays = displaysOf(app.env.index.site).map(display => {
      const text = display.width + " × " + display.height;
      const button = this.button(display.label, display.kind, () => app.setDisplay(display.id), { pressed: viewport.id === display.id, title: display.label + " " + text + " px" });
      button.append(h("span", { class: "display-dimensions" }, text));
      return button;
    });
    const columns = [];
    for (let i = 0; i < displays.length; i += 3) columns.push(this.stack(...displays.slice(i, i + 3)));
    return [
      this.group(tr("Mode"),
        this.button(tr("Design"), "design", () => app.setMode("design"), { large: true, pressed: app.mode === "design" }),
        this.button(tr("Preview"), "preview", () => app.setMode("preview"), { large: true, pressed: app.mode === "preview", shortcut: "F5" })),
      this.group(tr("Display"),
        ...columns,
        this.stack(
          size(viewport.width, tr("Width"), value => app.setDisplaySize(value, viewport.height)),
          size(viewport.height, tr("Height"), value => app.setDisplaySize(viewport.width, value)),
          this.button(tr("Rotate"), "rotate", () => app.rotateDisplay(), { pressed: viewport.rotated, title: tr("Swap width and height") })),
        this.button(tr("Edit displays"), "settings", () => app.editDisplays(), { large: true, disabled: !app.env.index.site, title: tr("Names and sizes of the displays of this web") })),
      this.group(tr("Zoom"),
        this.stack(
          this.button(tr("Zoom in"), "zoomIn", () => app.setZoom(app.zoom * 1.25), { shortcut: "Ctrl++" }),
          this.button(tr("Zoom out"), "zoomOut", () => app.setZoom(app.zoom / 1.25), { shortcut: "Ctrl+-" }),
          this.button(tr("Fit to window"), "fit", () => app.setZoom(1, true), { pressed: app.fit, shortcut: "Ctrl+0" }))),
      this.group(tr("Panels"),
        this.button(tr("Diagnostics"), "diagnostics", () => app.bottom.toggle("diagnostics"), { large: true, pressed: app.bottom.open && app.bottom.tab === "diagnostics" }),
        this.button(tr("Source JSON"), "code", () => app.bottom.toggle("json"), { large: true, pressed: app.bottom.open && app.bottom.tab === "json" })),
      this.group(tr("Theme##editor"),
        this.stack(
          this.button(tr("Light##scheme"), "theme", () => app.setTheme("light"), { pressed: app.theme === "light" }),
          this.button(tr("Dark##scheme"), "theme", () => app.setTheme("dark"), { pressed: app.theme === "dark" }))),
      this.group(tr("Language"),
        this.stack(...[["en", "English"], ["cs", "Čeština"]].map(([id, label]) =>
          this.button(label, "language", () => app.setLanguage(id), { pressed: language() === id, title: tr("The language of the Web Designer. The language of the web is set in its properties.") })))),
      this.group(tr("Page appearance"),
        this.stack(
          this.button(tr("Light##scheme"), "sun", () => app.setPageScheme("light"), { pressed: app.pageScheme === "light", title: tr("The page in light mode") }),
          this.button(tr("Dark##scheme"), "moon", () => app.setPageScheme("dark"), { pressed: app.pageScheme === "dark", title: tr("The page in dark mode") }),
          this.button(tr("System"), "monitor", () => app.setPageScheme("system"), { pressed: app.pageScheme === "system", title: tr("The page in the mode set in the system") })))
    ];
  }

  simulation() {
    const app = this.app;
    return [
      this.group(tr("Simulation scenario"),
        ...simulations.map(item => this.button(item.label, item.icon, () => {
          app.setSimulation(item.id);
          if (app.mode !== "preview") app.setMode("preview");
        }, { large: true, pressed: app.simulation === item.id }))),
      this.group("Data", this.button(tr("Refresh the catalog"), "refresh", () => app.reloadCatalog(), { large: true, disabled: !app.project }))
    ];
  }

  async newPage() {
    const app = this.app;
    const title = await prompt(tr("New page"), tr("Page name"), tr("New page"));
    if (!title) return;
    const id = await prompt(tr("New page"), tr("Page identifier (address)"), slug(title), {
      hint: tr("Lowercase letters, digits and hyphens. Used in links and in the navigation."),
      validate: value => /^[a-z][a-z0-9-]*$/.test(value) ? (app.env.index.page(value) ? tr("A page with this ID already exists.") : null) : tr("Invalid ID.")
    });
    if (!id) return;
    const command = app.attempt(() => app.commands.addPage({ id, title }));
    if (command) app.openDocument({ kind: "page", id });
  }

  // ------------------------------------------------------------ backstage

  openBackstage(section = "info") {
    this.backstage = section;
    this.renderBackstage();
  }

  closeBackstage() {
    this.backstage = null;
    document.querySelector(".backstage")?.remove();
  }

  renderBackstage() {
    const app = this.app;
    document.querySelector(".backstage")?.remove();
    const item = (id, label, iconName, run, disabled = false, attributes = {}) => h("button", { type: "button", "aria-current": String(this.backstage === id), disabled, ...attributes, onclick: run ?? (() => { this.backstage = id; this.renderBackstage(); }) }, icon(iconName, 18), label);
    const nav = h("nav", { "aria-label": tr("File") },
      h("button", { type: "button", class: "back", onclick: () => this.closeBackstage(), title: tr("Back (Esc)") }, icon("arrowUp", 18), tr("Back")),
      item("info", tr("Information"), "info"),
      item("open", tr("Open"), "open"),
      item("save", tr("Save"), "save", () => { this.closeBackstage(); app.save(); }, !app.workspace.dirtyFiles().length, { "data-save": "" }),
      item("revert", tr("Reload from disk"), "refresh", () => { this.closeBackstage(); app.revert(); }, !app.project),
      item("build", tr("Build project"), "build", () => { this.closeBackstage(); app.build(); }, !app.project || !app.canBuild),
      item("pack", tr("Pack the web for the PLC"), "pack", () => { this.closeBackstage(); app.pack(); }, !app.project?.pack || !app.project.hasWeb),
      item("upload", tr("Upload the web to the PLC"), "upload", () => { this.closeBackstage(); app.uploadWeb(); }, !app.project?.pack || !app.project.hasWeb),
      item("close", tr("Close project"), "close", () => { this.closeBackstage(); app.closeProject(); }, !app.project));
    const section = h("section", {}, this.backstage === "open" ? this.#openSection() : this.#infoSection());
    const element = h("div", { class: "backstage", role: "dialog", "aria-label": tr("File") }, nav, section);
    element.addEventListener("keydown", event => {
      if (event.key === "Escape") this.closeBackstage();
    });
    document.body.append(element);
    nav.querySelector("[aria-current=true]")?.focus();
  }

  #openSection() {
    const app = this.app;
    return [
      h("h1", {}, tr("Open")),
      h("button", { type: "button", class: "btn primary", onclick: () => { this.closeBackstage(); app.openDialog(); } }, icon("folder"), tr("Browse…")),
      h("h2", {}, tr("Recent projects")),
      app.recent?.length ? h("div", { class: "recent" }, app.recent.map(path => h("button", { type: "button", onclick: () => { this.closeBackstage(); app.openPath(path); } },
        icon("folder"), h("strong", {}, projectName(path)), h("small", {}, ...wrappablePath(path))))) : h("p", {}, tr("None yet."))
    ];
  }

  #infoSection() {
    const app = this.app;
    const p = app.project;
    if (!p) return [h("h1", {}, tr("Information")), h("p", {}, tr("No project is open."))];
    const catalog = app.catalogState;
    return [
      h("h1", {}, p.name),
      h("dl", { class: "info-grid" },
        h("dt", {}, tr("Project folder")), h("dd", {}, p.folder),
        h("dt", {}, tr("Takt project")), h("dd", {}, p.projectFile + (p.target ? tr(" (target {0})", p.target) : "")),
        h("dt", {}, tr("Component catalog")), h("dd", {}, catalog.status === "ok" ? tr("{0} · revision {1} · {2}", catalog.path, catalog.revision, new Date(catalog.modified).toLocaleString(locale())) : tr("{0} – missing, build the project", catalog.path ?? "")),
        h("dt", {}, "Web"), h("dd", {}, p.hasWeb ? p.web + "/site.json" : tr("not created yet")),
        h("dt", {}, tr("Shared widget library")), h("dd", {}, app.sharedLibraryFolder ?? "", " ",
          h("button", { type: "button", class: "btn small", onclick: () => { this.closeBackstage(); app.chooseSharedLibrary(); } }, icon("folder", 14), tr("Change…"))),
        h("dt", {}, tr("Unsaved files")), h("dd", {}, app.workspace.dirtyFiles().join(", ") || tr("none")))
    ];
  }
}

export function slug(text) {
  return text.normalize("NFD").replace(/\p{Diacritic}/gu, "").toLowerCase().replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").replace(/^(?![a-z])/, "p-") || tr("page");
}
