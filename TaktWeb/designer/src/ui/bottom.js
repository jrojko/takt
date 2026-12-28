// Bottom pane (diagnostics, source JSON of the active file) and status bar.

import { h, icon } from "./dom.js";
import { serializeWithLines } from "../core/json.js";
import { tr } from "../i18n.js";

export class BottomPane {
  constructor(app) {
    this.app = app;
    this.open = app.settings.bottomOpen ?? false;
    this.tab = app.settings.bottomTab ?? "diagnostics";
    this.tabBar = h("div", { class: "bottom-tabs" });
    this.content = h("div", { style: { minHeight: 0, overflow: "auto" } });
    const splitter = h("div", { class: "splitter", role: "separator", "aria-orientation": "horizontal" });
    splitter.addEventListener("pointerdown", event => {
      const start = event.clientY;
      const initial = this.element.getBoundingClientRect().height;
      splitter.setPointerCapture(event.pointerId);
      const move = moveEvent => {
        this.element.style.setProperty("--bottom", Math.max(120, Math.min(innerHeight - 260, initial - (moveEvent.clientY - start))) + "px");
        app.surface.layout();
      };
      splitter.addEventListener("pointermove", move);
      splitter.addEventListener("pointerup", () => splitter.removeEventListener("pointermove", move), { once: true });
    });
    this.element = h("section", { class: "bottom", hidden: !this.open }, splitter, this.tabBar, this.content);
    this.draft = new Map(); // file -> edited text not yet applied
  }

  show(tab) {
    this.tab = tab;
    this.open = true;
    this.#persist();
    this.signature = null;
    this.app.render();
    if (tab === "json") requestAnimationFrame(() => this.content.querySelector("textarea")?.focus({ preventScroll: true }));
  }

  toggle(tab) {
    if (this.open && this.tab === tab) {
      this.open = false;
      this.#persist();
      this.app.render();
    } else this.show(tab);
  }

  #persist() {
    this.app.saveSetting("bottomOpen", this.open);
    this.app.saveSetting("bottomTab", this.tab);
  }

  render() {
    const app = this.app;
    this.element.hidden = !this.open;
    if (!this.open) return;
    const signature = JSON.stringify([this.tab, app.surface.version, app.selection.map(item => item.file + item.pointer), app.active?.id ?? app.active?.qualified, app.diagnostics.length, this.file]);
    if (signature === this.signature) return;
    this.signature = signature;
    const errors = app.diagnostics.filter(d => d.severity === "error").length;
    const warnings = app.diagnostics.length - errors;
    this.tabBar.replaceChildren(
      h("button", { type: "button", class: "pane-tab", "aria-selected": String(this.tab === "diagnostics"), onclick: () => this.show("diagnostics") }, icon("diagnostics", 14), tr("Diagnostics"), h("span", { class: "secondary" }, tr(" (errors: {0}, warnings: {1})", errors, warnings))),
      h("button", { type: "button", class: "pane-tab", "aria-selected": String(this.tab === "json"), onclick: () => this.show("json") }, icon("code", 14), tr("Source JSON")),
      h("span", { class: "spacer" }),
      h("button", { type: "button", class: "icon-btn", title: tr("Close the panel"), onclick: () => { this.open = false; this.#persist(); app.render(); } }, icon("close", 14)));
    if (this.tab === "diagnostics") this.content.replaceChildren(this.#diagnostics());
    else this.#json();
    requestAnimationFrame(() => app.surface.layout());
  }

  #diagnostics() {
    const app = this.app;
    if (!app.diagnostics.length) return h("p", { class: "pane-message" }, app.project ? tr("The project has no errors or warnings.") : tr("No project is open."));
    return h("table", { class: "diag-table" },
      h("thead", {}, h("tr", {}, h("th", {}, ""), h("th", {}, tr("Description")), h("th", {}, tr("File")), h("th", {}, tr("Location")))),
      h("tbody", {}, app.diagnostics.map(d => {
        const row = h("tr", {},
          h("td", { class: "sev " + d.severity }, icon(d.severity === "error" ? "error" : "warning", 14)),
          h("td", {}, d.message),
          h("td", { class: "loc" }, d.file ?? ""),
          h("td", { class: "loc" }, d.pointer ?? ""));
        row.addEventListener("click", () => this.reveal(d));
        return row;
      })));
  }

  // Open the document holding the diagnostic and select the nearest node.
  reveal(d) {
    const app = this.app;
    if (!d.file) return;
    const page = app.env.index.pageFile(d.file);
    let pointer = d.pointer ?? "";
    if (page) app.openDocument({ kind: "page", id: page.id });
    else {
      const widget = [...app.env.index.widgets.values()].find(item => item.path === d.file && (pointer + "/").startsWith(item.pointer + "/"));
      if (widget) app.openDocument({ kind: "widget", qualified: widget.qualified });
      else { this.file = d.file; return this.show("json"); }
    }
    while (pointer) {
      const node = app.env.index.node(d.file, pointer);
      if (node?.type && app.editable(d.file, pointer)) return app.select([{ file: d.file, pointer, node }]);
      pointer = pointer.slice(0, pointer.lastIndexOf("/"));
    }
  }

  #json() {
    const app = this.app;
    const root = app.activeRoot();
    const files = [...app.workspace.files.keys()].sort();
    const file = this.file && app.workspace.files.has(this.file) ? this.file : root?.file ?? files[0];
    if (!file) return this.content.replaceChildren(h("p", { class: "pane-message" }, tr("No project is open.")));
    const { text, ranges } = serializeWithLines(app.workspace.files.get(file));
    const draft = this.draft.get(file);
    const textarea = h("textarea", { spellcheck: "false", "aria-label": tr("JSON of the file {0}", file), wrap: "off" });
    textarea.value = draft ?? text;
    const lines = () => textarea.value.split("\n").length;
    const gutter = h("div", { class: "gutter" }, Array.from({ length: lines() }, (_, i) => i + 1).join("\n"));
    const status = h("span", { class: draft ? "json-error" : "" }, draft ? tr("Edits not applied") : "");
    const highlight = h("div", { class: "highlight", hidden: true });
    const editor = h("div", { class: "json-editor" }, gutter, textarea, highlight);
    const apply = () => {
      try {
        const count = app.applyText(file, textarea.value);
        this.draft.delete(file);
        status.className = "";
        status.textContent = count ? tr("Applied: {0} change (undo with Ctrl+Z)|Applied: {0} changes (undo with Ctrl+Z)", count) : tr("No changes");
        this.signature = null;
      } catch (error) {
        status.className = "json-error";
        status.textContent = tr("Invalid JSON: {0}", error.message);
      }
    };
    textarea.addEventListener("input", () => {
      this.draft.set(file, textarea.value);
      gutter.textContent = Array.from({ length: lines() }, (_, i) => i + 1).join("\n");
      textarea.style.height = lines() * 18 + 12 + "px";
      status.className = "json-error";
      status.textContent = tr("Edits not applied – Ctrl+Enter applies them");
    });
    textarea.addEventListener("keydown", event => {
      if (event.key === "Enter" && (event.ctrlKey || event.metaKey)) { event.preventDefault(); apply(); }
      if (event.key === "Tab") { event.preventDefault(); textarea.setRangeText("  ", textarea.selectionStart, textarea.selectionEnd, "end"); }
    });
    textarea.style.height = lines() * 18 + 12 + "px";
    const select = h("select", { class: "select", style: { width: "auto" } }, files.map(path => h("option", { value: path, selected: path === file }, path + (app.workspace.isDirty(path) ? " ●" : ""))));
    select.addEventListener("change", () => { this.file = select.value; this.signature = null; this.render(); });
    this.content.replaceChildren(h("div", { class: "json-pane" },
      h("div", { class: "bar" }, select, status, h("span", { class: "spacer" }),
        h("button", { type: "button", class: "btn small", onclick: () => { this.draft.delete(file); this.signature = null; this.render(); } }, tr("Discard the edits")),
        h("button", { type: "button", class: "btn small primary", onclick: apply }, icon("check", 14), tr("Apply (Ctrl+Enter)"))),
      editor));
    // Highlight the selected node's lines.
    const selected = app.selection.find(item => item.file === file);
    const range = selected && !draft ? ranges.get(selected.pointer) : null;
    if (range) {
      highlight.hidden = false;
      Object.assign(highlight.style, { top: 4 + range.start * 18 + "px", height: (range.end - range.start + 1) * 18 + "px" });
      const offset = text.split("\n").slice(0, range.start).reduce((sum, line) => sum + line.length + 1, 0);
      textarea.setSelectionRange(offset, offset);
      requestAnimationFrame(() => { editor.scrollTop = Math.max(0, range.start * 18 - 40); });
    }
  }
}

export class StatusBar {
  constructor(app) {
    this.app = app;
    // The slider stays in the document while everything around it is redrawn:
    // replacing it would end the drag in progress and lose the focus.
    this.slider = h("input", { type: "range", min: 25, max: 200, step: 5, "aria-label": tr("Zoom") });
    this.slider.addEventListener("input", () => app.setZoom(Number(this.slider.value) / 100));
    this.before = h("div", { style: { display: "contents" } });
    this.after = h("div", { style: { display: "contents" } });
    this.element = h("footer", { class: "statusbar" }, this.before, this.slider, this.after);
  }

  render() {
    const app = this.app;
    const errors = app.diagnostics.filter(d => d.severity === "error").length;
    const warnings = app.diagnostics.length - errors;
    const catalog = app.catalogState;
    const zoom = Math.round((app.effectiveZoom ?? app.zoom) * 100);
    this.slider.value = zoom;
    const focused = this.before.contains(document.activeElement) ? document.activeElement.title : null;
    this.before.replaceChildren(...[
      h("span", { class: "item" }, app.statusText ?? tr("Ready")),
      h("span", { class: "spacer" }),
      app.project ? h("button", { type: "button", class: "item", title: catalog.path ?? "", onclick: () => app.left.searchCatalog("") }, icon("catalog", 14),
        catalog.status === "ok" ? tr("Catalog: {0} component (revision {1})|Catalog: {0} components (revision {1})", app.env.catalog.devices.length, catalog.revision) : catalog.status === "invalid" ? tr("The catalog is invalid") : tr("The catalog is missing – build the project")) : null,
      app.project ? h("button", { type: "button", class: "item errors", title: tr("Errors"), onclick: () => app.bottom.show("diagnostics") }, icon("error", 14), String(errors)) : null,
      app.project ? h("button", { type: "button", class: "item warnings", title: tr("Warnings"), onclick: () => app.bottom.show("diagnostics") }, icon("warning", 14), String(warnings)) : null,
      app.workspace.conflicts.size ? h("button", { type: "button", class: "item errors", title: tr("Files changed by another program, waiting for a decision"), onclick: () => app.resolveConflict([...app.workspace.conflicts.keys()][0]) }, icon("warning", 14), tr("Conflict: {0}", [...app.workspace.conflicts.keys()].join(", "))) : null,
      app.workspace.dirtyFiles().length ? h("span", { class: "item", title: app.workspace.dirtyFiles().join(", ") }, tr("Unsaved: {0}", app.workspace.dirtyFiles().length)) : null,
      h("span", { class: "item" }, app.viewport.label + " " + app.viewport.width + " × " + app.viewport.height + " px"),
      h("button", { type: "button", class: "item", title: tr("Fit to window (Ctrl+0)"), onclick: () => app.setZoom(1, true) }, app.fit ? tr("Fit") : tr("Zoom"))].filter(Boolean));
    this.after.replaceChildren(h("span", { class: "item" }, zoom + " %"));
    if (focused) [...this.before.querySelectorAll("button")].find(button => button.title === focused)?.focus();
  }
}
