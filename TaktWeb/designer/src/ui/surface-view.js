// Design surface: document tabs, the stage with the page rendered by the
// production Runtime inside an iframe, and the selection overlay drawn above
// it. Hit testing maps DOM elements back to model nodes through the records
// the Runtime reports for every rendered node.

import { h, icon, projectName, showMenu, wrappablePath } from "./dom.js";
import { box } from "../core/commands.js";
import { profileAccepts } from "../core/catalog.js";
import { get, isPrefix, parentOf } from "../core/json.js";
import { contentOf } from "../core/project.js";
import { tr } from "../i18n.js";

const SNAP = 6; // screen pixels
const MIN_SIZE = 2; // canvas units; LED strips are only 4 wide

export class SurfaceView {
  constructor(app) {
    this.app = app;
    this.tabs = h("div", { class: "doc-tabs", role: "tablist", "aria-label": tr("Open documents") });
    this.element = h("div", { class: "stage" });
    this.iframe = h("iframe", { src: "surface.html", title: tr("Design surface") });
    this.overlay = h("div", { class: "overlay", tabindex: "-1" });
    // Where the display ends on a page that is higher than the display.
    this.fold = h("div", { class: "display-fold", hidden: true }, h("span", {}));
    this.sheet = h("div", { class: "sheet design" }, this.iframe, this.overlay, this.fold);
    this.caption = h("div", { class: "sheet-caption" });
    this.inner = h("div", { class: "stage-inner" }, this.caption, this.sheet);
    this.message = h("div", { class: "surface-message", hidden: true });
    this.element.append(this.inner, this.message);
    this.version = 0;
    this.records = [];
    this.byElement = new Map();
    this.byNode = new Map();
    this.scale = 1;
    this.hover = null;
    this.gesture = null;
    this.mounted = null;
    this.ready = new Promise(resolve => this.iframe.addEventListener("load", () => {
      this.window = this.iframe.contentWindow;
      new this.window.ResizeObserver(() => this.layout()).observe(this.window.document.querySelector("#app"));
      this.window.taktSurface.setScheme(app.pageScheme);
      this.window.document.documentElement.style.setProperty("--empty-text", JSON.stringify(tr("Drag elements here from the catalog, the widgets or the Insert tab")));
      // The page's own scheme button (preview) changes the Designer's choice too.
      this.window.addEventListener("takt-scheme", event => {
        if (event.detail.scheme !== app.pageScheme) app.setPageScheme(event.detail.scheme);
      });
      resolve();
      this.render();
    }, { once: true }));
    app.workspace.subscribe(() => { this.version++; });
    new ResizeObserver(() => this.layout()).observe(this.element);
    this.#bindOverlay();
  }

  // ------------------------------------------------------------ rendering

  render() {
    this.#renderTabs();
    const app = this.app;
    const message = this.#message();
    this.message.hidden = !message;
    this.inner.hidden = Boolean(message);
    if (message) {
      this.message.replaceChildren(message);
      this.mounted = null;
      return;
    }
    if (!this.window || this.gesture) return this.drawOverlay();
    const doc = app.active;
    const key = JSON.stringify([doc.kind, doc.id ?? doc.qualified, doc.sample, app.mode, app.viewport.width, this.version, app.catalogState.revision ?? null, app.env.catalog.devices.length]);
    if (key !== this.mountKey) {
      this.mountKey = key;
      this.#mount();
    }
    this.sheet.classList.toggle("design", app.mode === "design");
    this.overlay.classList.toggle("hidden", app.mode !== "design");
    this.simulationLabel = { normal: tr("normal operation"), slow: tr("slow response"), stale: tr("stale data"), offline: tr("connection lost"), rejected: tr("command rejected") }[app.simulation];
    this.layout();
  }

  setScheme(scheme) {
    this.window?.taktSurface.setScheme(scheme);
  }

  #renderTabs() {
    const app = this.app;
    this.tabs.replaceChildren(...app.documents.map(doc => {
      const title = doc.kind === "page" ? app.env.index.page(doc.id)?.page.title ?? doc.id : app.env.index.widgets.get(doc.qualified)?.definition.title ?? doc.qualified;
      const file = doc.kind === "page" ? app.env.index.page(doc.id)?.path : app.env.index.widgets.get(doc.qualified)?.path;
      const dirty = file && app.workspace.isDirty(file);
      const tab = h("div", { class: "doc-tab" + (doc.kind === "widget" ? " widget" : ""), role: "tab", "aria-selected": String(doc === app.active), title: file ?? "" },
        icon(doc.kind === "page" ? "page" : "widget"),
        h("span", {}, title + (dirty ? " ●" : "")),
        h("span", { class: "close", role: "button", "aria-label": tr("Close {0}", title), title: tr("Close") }, icon("close", 12)));
      tab.addEventListener("pointerdown", event => {
        if (event.button === 1) { event.preventDefault(); app.closeDocument(doc); }
      });
      tab.addEventListener("click", event => {
        if (event.target.closest(".close")) app.closeDocument(doc);
        else if (doc !== app.active) { app.active = doc; app.selection = []; app.render(); }
      });
      return tab;
    }));
  }

  #message() {
    const app = this.app;
    if (!app.project) {
      return h("div", { class: "start-card" },
        h("h1", {}, "Takt Web Designer"),
        h("p", {}, tr("Open a Takt project file (.taktproj). It tells the Designer where to find the component catalog created by the compiler and the web of the project.")),
        h("button", { type: "button", class: "btn primary", onclick: () => app.openDialog() }, icon("open"), tr("Open project…")),
        app.recent?.length ? [h("h2", { style: { font: "600 13px var(--font)", margin: "20px 0 6px" } }, tr("Recent projects")),
          h("div", { class: "recent" }, app.recent.slice(0, 5).map(path => h("button", { type: "button", onclick: () => app.openPath(path) }, icon("folder"), h("strong", {}, projectName(path)), h("small", {}, ...wrappablePath(path)))))] : null);
    }
    if (!app.project.hasWeb) {
      const p = app.project;
      const own = "web-" + p.name.replace(/[^A-Za-z0-9_-]+/g, "_");
      if (p.foreignWeb) {
        return h("div", {},
          h("h2", {}, tr("Which project does the web folder belong to?")),
          h("p", {}, tr("The folder contains other Takt projects ({0}) and {1} does not say where its web is. The Designer therefore did not open the existing web folder.", p.sharedFolder.join(", "), p.projectFile)),
          h("div", { style: { display: "flex", gap: "8px", justifyContent: "center" } },
            h("button", { type: "button", class: "btn primary", onclick: () => app.claimWeb() }, icon("open"), tr("It belongs to this project")),
            h("button", { type: "button", class: "btn", onclick: () => app.createWeb() }, icon("plus"), tr("Create a separate web"))),
          h("p", { class: "muted" }, tr("A separate web is created in the folder {0}. The choice is written to {1} as the key \"web\"; the Takt compiler does not use this key.", own, p.projectFile)));
      }
      return h("div", {},
        h("h2", {}, tr("The project {0} has no web yet", p.name)),
        h("p", {}, p.sharedFolder ? tr("The folder contains other Takt projects, so the web is saved in its own folder {0} and recorded in {1}.", own, p.projectFile) : tr("The web is saved in the folder {0} next to the Takt sources.", p.web)),
        h("button", { type: "button", class: "btn primary", onclick: () => app.createWeb() }, icon("plus"), tr("Create a web")));
    }
    if (!app.active) {
      return h("div", {}, h("h2", {}, tr("No open document")), h("p", {}, tr("Open a page or a widget in the left panel (Project, Widgets).")));
    }
    return null;
  }

  // Project object for the Runtime, assembled from the live documents.
  #runtimeProject() {
    const app = this.app;
    const index = app.env.index;
    const pages = new Map(index.pages.map(page => [page.id, page.page]));
    const widgets = new Map([...index.widgets].map(([qualified, widget]) => [qualified, widget.definition]));
    const doc = app.active;
    let page = doc.id;
    if (doc.kind === "widget") {
      const widget = index.widgets.get(doc.qualified);
      page = "__widget__";
      pages.set(page, {
        id: page, title: widget.definition.title ?? doc.qualified, header: "none",
        body: { type: "column", children: [{ type: "widget", widget: doc.qualified, inputs: this.sampleInputs(doc, widget.definition) }] }
      });
    }
    return { project: { site: index.site, pages, widgets, base: new URL("/project/", location.href).href }, page };
  }

  // Sample values for a widget opened in the Widget Designer.
  sampleInputs(doc, definition) {
    const catalog = this.app.env.catalog;
    for (const [key, input] of Object.entries(definition.inputs ?? {})) {
      const current = doc.sample[key];
      if (input.type === "component") {
        if (!catalog.device(current) || !profileAccepts(input.profile, catalog.device(current).profile, catalog.device(current).deviceClass)) doc.sample[key] = catalog.query({ profile: input.profile })[0]?.id ?? "";
      } else if (typeof current !== input.type) {
        doc.sample[key] = input.type === "number" ? 0 : input.type === "boolean" ? false : key === "name" ? catalog.device(doc.sample.device)?.name ?? tr("Sample") : tr("Sample");
      }
    }
    return { ...doc.sample };
  }

  #mount() {
    const app = this.app;
    const { project, page } = this.#runtimeProject();
    let result;
    try {
      result = this.window.taktSurface.mount({
        project, page, design: app.mode === "design", frame: app.active.kind === "page", simulation: app.simulation,
        devices: app.env.catalog.devices, components: app.env.index.site?.components ?? {}
      });
    } catch (error) {
      result = { records: [] };
      this.window.document.querySelector("#app").textContent = tr("The page cannot be drawn: {0}", error.message);
    }
    this.records = result.records;
    this.byElement = new Map();
    this.byNode = new Map();
    for (const record of this.records) {
      if (!this.byElement.has(record.element)) this.byElement.set(record.element, []);
      this.byElement.get(record.element).push(record);
      if (!this.byNode.has(record.node)) this.byNode.set(record.node, []);
      this.byNode.get(record.node).push(record);
    }
    this.hover = null;
  }

  setSimulation(mode) {
    this.window?.taktSurface.setSimulation(mode);
  }

  read(device, property) {
    return this.window?.taktSurface.read(device, property);
  }

  instanceCount(node) {
    return this.byNode.get(node)?.length ?? 0;
  }

  layout() {
    const app = this.app;
    if (!this.window || this.inner.hidden) return;
    const viewport = app.viewport;
    const width = viewport.width;
    const preview = app.mode === "preview";
    const page = app.active?.kind === "page";
    this.window.taktSurface?.setDisplay({ height: viewport.height, touch: viewport.kind !== "desktop" });
    // The height depends on the width, so the frame gets its width first.
    this.iframe.style.width = width + "px";
    const content = this.window.taktSurface?.height() ?? 400;
    const height = preview ? viewport.height : Math.max(content, page ? viewport.height : 160);
    const shown = page && !preview ? this.window.taktSurface?.height(true) ?? content : content;
    const over = shown - viewport.height;
    const available = this.element.clientWidth - 48;
    const availableHeight = this.element.clientHeight - 64;
    let scale = app.zoom;
    if (app.fit) scale = Math.min(1, available / width, preview ? availableHeight / height : Infinity);
    scale = Math.max(0.2, scale);
    this.scale = scale;
    app.effectiveZoom = scale;
    this.iframe.style.height = height + "px";
    Object.assign(this.sheet.style, { width: width + "px", height: height + "px", transform: "scale(" + scale + ")" });
    Object.assign(this.overlay.style, { width: width + "px", height: height + "px" });
    Object.assign(this.inner.style, { width: Math.ceil(width * scale) + "px", height: Math.ceil(height * scale) + "px" });
    this.fold.hidden = preview || !page || content <= viewport.height;
    this.fold.style.top = viewport.height + "px";
    this.fold.style.setProperty("--unit", 1 / scale + "px");
    this.fold.firstChild.textContent = tr("End of the display {0} {1} × {2}", viewport.label, width, viewport.height);
    this.caption.textContent = (preview ? tr("Preview") : tr("Design")) + " · " + viewport.label + " " + width + " × " + viewport.height + " px" +
      (!page ? "" : over > 0 ? tr(" · the page exceeds the display by {0} px", over) : tr(" · the page fits the display")) +
      (page && content > shown ? tr(" · hidden elements make the design {0} px higher", content - shown) : "") +
      (preview ? tr(" · simulation: {0}", this.simulationLabel) : "");
    this.drawOverlay();
  }

  // ------------------------------------------------------------ overlay

  #rect(element) {
    const r = element.getBoundingClientRect();
    return { left: r.left, top: r.top, width: r.width, height: r.height, right: r.right, bottom: r.bottom };
  }

  #box(rect, cls, label) {
    const element = h("div", { class: "ov-box " + cls, style: { left: rect.left + "px", top: rect.top + "px", width: rect.width + "px", height: rect.height + "px" } });
    if (label) {
      const tag = h("div", { class: "ov-label" + (cls.includes("instance") ? " template" : ""), style: { transform: "scale(" + 1 / this.scale + ")", transformOrigin: "0 100%" } }, label);
      element.append(tag);
    }
    this.overlay.append(element);
    return element;
  }

  label(owner) {
    const { node } = contentOf({ node: owner, pointer: "" });
    const contract = this.app.contracts.get(node.type);
    const id = node.id ?? owner.id;
    if (node.type === "widget") return (this.app.env.index.widgets.get(node.widget)?.definition.title ?? node.widget) + (id ? " · " + id : "");
    return (contract?.title ?? node.type) + (id ? " · " + id : "");
  }

  drawOverlay() {
    const app = this.app;
    this.overlay.replaceChildren();
    if (app.mode !== "design" || !this.records.length) return;
    if (this.hover && !app.selection.some(item => item.node === this.hover.node)) {
      const record = this.byNode.get(this.hover.node)?.[0];
      if (record?.element.isConnected) this.#box(this.#rect(record.element), "ov-hover", this.label(this.hover.node));
    }
    let first = null;
    const many = app.selection.length > 1;
    app.selection.forEach((item, index) => {
      const records = (this.byNode.get(item.node) ?? []).filter(record => record.element.isConnected);
      records.forEach((record, i) => {
        const rect = this.#rect(record.element);
        const template = records.length > 1;
        const label = i !== 0 || (many && index > 0) ? null : many ? tr("{0} element|{0} elements", app.selection.length) : this.label(item.node) + (template ? tr(" · template ×{0}", records.length) : "");
        const element = this.#box(rect, template ? "ov-instance" + (i === 0 ? " primary" : "") : "ov-select", label);
        if (i === 0) first ??= rect;
        if (i === 0 && item.node.type === "place" && app.selection.length === 1) this.#handles(element);
      });
    });
    const gesture = this.gesture;
    if (gesture?.guides) for (const guide of gesture.guides) this.overlay.append(h("div", { class: "ov-guide", style: guide }));
    if (gesture?.drop) this.#drawDrop(gesture.drop);
    if (gesture?.marquee) {
      const m = gesture.marquee;
      this.overlay.append(h("div", { class: "ov-marquee", style: { left: Math.min(m.x0, m.x1) + "px", top: Math.min(m.y0, m.y1) + "px", width: Math.abs(m.x1 - m.x0) + "px", height: Math.abs(m.y1 - m.y0) + "px" } }));
    }
    const key = app.selection.map(item => item.file + item.pointer).join("|");
    if (first && key !== this.scrolledFor) {
      this.scrolledFor = key;
      this.#reveal(first);
    }
    if (!key) this.scrolledFor = "";
  }

  #reveal(rect) {
    const stage = this.element;
    const top = this.inner.offsetTop + rect.top * this.scale;
    const bottom = this.inner.offsetTop + rect.bottom * this.scale;
    if (top < stage.scrollTop || bottom > stage.scrollTop + stage.clientHeight) stage.scrollTo({ top: Math.max(0, top - 60), behavior: "smooth" });
  }

  #handles(element) {
    // The handles touch the outline from outside, so even an element smaller
    // than a handle keeps its whole area for moving.
    element.classList.add("ov-resizable");
    element.style.setProperty("--handle", 8 / this.scale + "px");
    for (const corner of ["nw", "ne", "sw", "se"]) {
      const handle = h("div", { class: "ov-handle", dataset: { corner }, title: tr("Resize (Ctrl+arrow keys, with Shift in steps of 10)"), style: { cursor: corner === "nw" || corner === "se" ? "nwse-resize" : "nesw-resize" } });
      element.append(handle);
    }
  }

  #drawDrop(drop) {
    if (drop.zone) this.overlay.append(h("div", { class: "ov-drop-zone", style: px(drop.zone) }));
    if (drop.line) this.overlay.append(h("div", { class: "ov-drop-line", style: px(drop.line) }));
  }

  // ------------------------------------------------------------ hit testing

  point(event) {
    const r = this.sheet.getBoundingClientRect();
    return { x: (event.clientX - r.left) / this.scale, y: (event.clientY - r.top) / this.scale };
  }

  #elementsAt(x, y) {
    const doc = this.window?.document;
    if (!doc) return [];
    const chain = [];
    for (let element = doc.elementFromPoint(x, y); element; element = element.parentElement) chain.push(element);
    return chain;
  }

  // Innermost editable element under the point; the content of a placed
  // element counts as the placed element.
  hit(x, y) {
    for (const element of this.#elementsAt(x, y)) {
      for (const record of this.byElement.get(element) ?? []) {
        const location = this.app.env.index.locate(record.node);
        if (location && this.app.editable(location.file, location.pointer)) return this.app.env.index.element(location);
      }
    }
    return null;
  }

  // Container that can accept a drop at the point, with the insertion index.
  dropTarget(x, y, accepts, exclude = []) {
    const app = this.app;
    for (const element of this.#elementsAt(x, y)) {
      for (const record of this.byElement.get(element) ?? []) {
        if (!app.contracts.isContainer(record.node)) continue;
        const location = app.env.index.locate(record.node);
        if (!location || !app.editable(location.file, location.pointer)) continue;
        if (exclude.some(item => item.file === location.file && isPrefix(item.pointer, location.pointer))) continue;
        if (!accepts(record.node)) continue;
        const container = { file: location.file, parentPointer: location.pointer, parent: record.node };
        const rect = this.#rect(element);
        if (app.contracts.get(record.node.type)?.layout === "canvas") {
          const canvas = record.node;
          return { ...container, index: canvas.children.length, x: (canvas.originX ?? 0) + (x - rect.left) / rect.width * canvas.width, y: (canvas.originY ?? 0) + (y - rect.top) / rect.height * canvas.height, canvas: true, zone: rect };
        }
        return { ...container, ...this.#flowIndex(record.node, element, rect, x, y, exclude) };
      }
    }
    // Anywhere else on the sheet: append to the root container of the document.
    const root = app.activeRoot();
    const record = root && this.byNode.get(root.node)?.[0];
    if (record && app.contracts.isContainer(root.node) && accepts(root.node) && app.contracts.get(root.node.type)?.layout !== "canvas") {
      const rect = this.#rect(record.element);
      return { file: root.file, parentPointer: root.pointer, parent: root.node, ...this.#flowIndex(root.node, record.element, rect, x, Math.max(y, rect.bottom + 1), exclude) };
    }
    return null;
  }

  #flowIndex(container, element, rect, x, y, exclude) {
    const style = this.window.getComputedStyle(element);
    const columns = style.display.includes("grid") ? style.gridTemplateColumns.split(" ").filter(Boolean).length : 1;
    const horizontal = style.display.includes("flex") && !style.flexDirection.startsWith("column");
    const mode = columns > 1 ? "grid" : horizontal ? "row" : "column";
    const children = container.children.map((child, index) => {
      const record = (this.byNode.get(child) ?? []).find(item => element.contains(item.element));
      return record ? { index, rect: this.#rect(record.element), child } : null;
    }).filter(Boolean);
    let index = container.children.length;
    for (const item of children) {
      const r = item.rect;
      const before = mode === "row" ? x < r.left + r.width / 2 :
        mode === "grid" ? y < r.top || (y <= r.bottom && x < r.left + r.width / 2) : y < r.top + r.height / 2;
      if (before) { index = item.index; break; }
    }
    const at = children.find(item => item.index === index);
    const last = children.at(-1);
    let line;
    if (mode === "column" || !children.length) {
      const top = at ? at.rect.top - 3 : last ? last.rect.bottom + 1 : rect.top + 4;
      line = { left: rect.left + 2, top, width: rect.width - 4, height: 3 };
    } else {
      const ref = at?.rect ?? last.rect;
      const left = at ? ref.left - 3 : ref.right + 1;
      line = { left, top: ref.top, width: 3, height: ref.height };
    }
    return { index, line, zone: rect };
  }

  // ------------------------------------------------------------ gestures

  #bindOverlay() {
    const overlay = this.overlay;
    overlay.addEventListener("pointermove", event => {
      if (this.gesture || event.buttons) return;
      const p = this.point(event);
      const hit = this.hit(p.x, p.y);
      if (hit?.node !== this.hover?.node) {
        this.hover = hit;
        this.drawOverlay();
      }
    });
    overlay.addEventListener("pointerleave", () => {
      if (this.hover && !this.gesture) { this.hover = null; this.drawOverlay(); }
    });
    overlay.addEventListener("pointerdown", event => this.#pointerDown(event));
    overlay.addEventListener("dblclick", event => {
      const p = this.point(event);
      const hit = this.hit(p.x, p.y);
      const node = hit && contentOf(hit).node;
      if (node?.type === "widget" && this.app.env.index.widgets.has(node.widget)) this.app.openDocument({ kind: "widget", qualified: node.widget });
    });
    overlay.addEventListener("contextmenu", event => {
      event.preventDefault();
      const p = this.point(event);
      const hit = this.hit(p.x, p.y);
      if (hit && !this.app.selection.some(item => item.node === hit.node)) this.app.select([hit]);
      this.contextMenu(event.clientX, event.clientY);
    });
  }

  #pointerDown(event) {
    const app = this.app;
    if (event.button !== 0) return;
    this.overlay.focus({ preventScroll: true });
    const start = this.point(event);
    const corner = event.target.dataset?.corner;
    if (corner) return this.#resize(event, corner);
    const hit = this.hit(start.x, start.y);
    const additive = event.ctrlKey || event.shiftKey || event.metaKey;
    const wasSelected = hit && app.selection.some(item => item.node === hit.node);
    if (hit && !wasSelected) app.select([hit], { add: additive });
    else if (hit && additive) app.select([hit], { toggle: true });
    const pointerId = event.pointerId;
    this.overlay.setPointerCapture(pointerId);
    let started = false;
    const move = moveEvent => {
      const p = this.point(moveEvent);
      if (!started) {
        if (Math.hypot(p.x - start.x, p.y - start.y) * this.scale < 4) return;
        started = true;
        if (!hit) this.gesture = { kind: "marquee", marquee: { x0: start.x, y0: start.y, x1: p.x, y1: p.y } };
        else this.gesture = this.#beginMove();
        if (!this.gesture) return;
      }
      if (!this.gesture) return;
      this.gesture.update?.(p, moveEvent);
      if (this.gesture.marquee) { this.gesture.marquee.x1 = p.x; this.gesture.marquee.y1 = p.y; }
      this.drawOverlay();
    };
    const up = upEvent => {
      this.overlay.removeEventListener("pointermove", move);
      this.overlay.removeEventListener("pointerup", up);
      this.overlay.removeEventListener("pointercancel", up);
      const gesture = this.gesture;
      this.gesture = null;
      if (!started) {
        if (!hit && !additive) app.select([]);
        else if (hit && wasSelected && !additive && app.selection.length > 1) app.select([hit]);
        return;
      }
      gesture?.cleanup?.();
      if (!gesture || upEvent.type === "pointercancel" || gesture.cancelled) return this.#restore();
      if (gesture.kind === "marquee") return this.#finishMarquee(gesture.marquee, additive);
      gesture.finish?.(gesture);
    };
    this.overlay.addEventListener("pointermove", move);
    this.overlay.addEventListener("pointerup", up);
    this.overlay.addEventListener("pointercancel", up);
  }

  #restore() {
    this.mountKey = null;
    this.render();
  }

  cancelGesture() {
    if (!this.gesture) return false;
    this.gesture.cancelled = true;
    this.gesture.cleanup?.();
    this.gesture = null;
    this.#restore();
    return true;
  }

  #finishMarquee(m, additive) {
    const app = this.app;
    const area = { left: Math.min(m.x0, m.x1), top: Math.min(m.y0, m.y1), right: Math.max(m.x0, m.x1), bottom: Math.max(m.y0, m.y1) };
    const found = [];
    for (const [node, records] of this.byNode) {
      const location = app.env.index.locate(node);
      if (!location || !app.editable(location.file, location.pointer) || location.pointer === app.activeRoot().pointer) continue;
      const r = this.#rect(records[0].element);
      if (r.width && r.left >= area.left && r.right <= area.right && r.top >= area.top && r.bottom <= area.bottom) found.push({ ...location, node });
    }
    // Keep the outermost nodes only.
    const outer = found.filter(item => !found.some(other => other !== item && isPrefix(other.pointer + "/", item.pointer + "/") && other.pointer !== item.pointer));
    app.select(outer, { add: additive });
  }

  #placed(item) {
    return this.app.contracts.get(item.node.type)?.placement === "canvas";
  }

  #beginMove() {
    const app = this.app;
    const items = app.selection.filter(item => app.editable(item.file, item.pointer) && item.pointer !== app.activeRoot().pointer);
    if (!items.length) return null;
    if (items.every(item => this.#placed(item))) return this.#canvasMove(items);
    if (items.some(item => this.#placed(item))) return null;
    if (items.some(item => !/\/children\/\d+$/.test(item.pointer))) return null;
    return this.#flowMove(items);
  }

  // Canvas units per overlay pixel for the canvas holding the item.
  #canvasOf(item) {
    const { parent } = parentOf(item.pointer);
    const canvasPointer = parent.replace(/\/children$/, "");
    const canvas = get(this.app.workspace.files.get(item.file), canvasPointer);
    const record = this.byNode.get(canvas)?.[0];
    if (!canvas || !record) return null;
    const rect = this.#rect(record.element);
    return { canvas, pointer: canvasPointer, rect, unit: canvas.width / rect.width, x0: canvas.originX ?? 0, y0: canvas.originY ?? 0 };
  }

  #elementsOf(node) {
    return (this.byNode.get(node) ?? []).map(record => record.element);
  }

  #canvasMove(items) {
    const app = this.app;
    const info = this.#canvasOf(items[0]);
    if (!info || items.some(item => this.#canvasOf(item)?.canvas !== info.canvas)) return null;
    const origin = items.map(item => ({ x: item.node.x, y: item.node.y }));
    const boxes = items.map(item => box(item.node));
    const bounds = { left: Math.min(...boxes.map(b => b.left)), right: Math.max(...boxes.map(b => b.right)), top: Math.min(...boxes.map(b => b.top)), bottom: Math.max(...boxes.map(b => b.bottom)) };
    const others = info.canvas.children.filter(child => !items.some(item => item.node === child)).map(box);
    const xs = [info.x0 + info.canvas.width / 2, ...others.flatMap(b => [b.left, b.cx, b.right])];
    const ys = [info.y0 + info.canvas.height / 2, ...others.flatMap(b => [b.top, b.cy, b.bottom])];
    let start = null;
    let delta = { x: 0, y: 0 };
    const snap = (values, candidates, threshold) => {
      let best = null;
      for (const value of values) for (const candidate of candidates) {
        const d = candidate - value;
        if (Math.abs(d) <= threshold && (!best || Math.abs(d) < Math.abs(best.d))) best = { d, at: candidate };
      }
      return best;
    };
    return {
      kind: "canvas",
      update: (p, event) => {
        start ??= p;
        let dx = (p.x - start.x) * info.unit, dy = (p.y - start.y) * info.unit;
        if (event.shiftKey) { if (Math.abs(dx) > Math.abs(dy)) dy = 0; else dx = 0; }
        const guides = [];
        if (!event.altKey) {
          const threshold = SNAP / this.scale * info.unit;
          const sx = snap([bounds.left + dx, (bounds.left + bounds.right) / 2 + dx, bounds.right + dx], xs, threshold);
          const sy = snap([bounds.top + dy, (bounds.top + bounds.bottom) / 2 + dy, bounds.bottom + dy], ys, threshold);
          if (sx) { dx += sx.d; guides.push({ left: info.rect.left + (sx.at - info.x0) / info.unit + "px", top: info.rect.top + "px", width: "1px", height: info.rect.height + "px" }); }
          if (sy) { dy += sy.d; guides.push({ left: info.rect.left + "px", top: info.rect.top + (sy.at - info.y0) / info.unit + "px", width: info.rect.width + "px", height: "1px" }); }
        }
        dx = Math.max(info.x0 - bounds.left, Math.min(info.x0 + info.canvas.width - bounds.right, dx));
        dy = Math.max(info.y0 - bounds.top, Math.min(info.y0 + info.canvas.height - bounds.bottom, dy));
        delta = { x: dx, y: dy };
        this.gesture.guides = guides;
        items.forEach((item, i) => {
          for (const element of this.#elementsOf(item.node)) {
            element.style.left = (origin[i].x + dx - info.x0) / info.canvas.width * 100 + "%";
            element.style.top = (origin[i].y + dy - info.y0) / info.canvas.height * 100 + "%";
          }
        });
      },
      finish: () => {
        if (!delta.x && !delta.y) return;
        app.run(app.commands.geometry(items.map(({ file, pointer }) => ({ file, pointer })), origin.map(o => ({ x: o.x + delta.x, y: o.y + delta.y })), items.length > 1 ? tr("Move {0} element|Move {0} elements", items.length) : tr("Move")));
      }
    };
  }

  #resize(event, corner) {
    const app = this.app;
    const [item] = app.selection;
    const info = item && this.#canvasOf(item);
    if (!info) return;
    const node = item.node;
    const b = box(node);
    const min = { w: Math.min(MIN_SIZE, b.right - b.left), h: Math.min(MIN_SIZE, b.bottom - b.top) };
    const start = this.point(event);
    this.overlay.setPointerCapture(event.pointerId);
    const element = this.#elementsOf(node)[0];
    let next = null;
    this.gesture = {
      kind: "resize",
      update: p => {
        const dx = (p.x - start.x) * info.unit, dy = (p.y - start.y) * info.unit;
        let { left, top, right, bottom } = b;
        if (corner.includes("w")) left = Math.min(right - min.w, left + dx); else right = Math.max(left + min.w, right + dx);
        if (corner.includes("n")) top = Math.min(bottom - min.h, top + dy); else bottom = Math.max(top + min.h, bottom + dy);
        const w = right - left, hgt = bottom - top;
        const centred = (node.anchor ?? "center") === "center";
        next = { x: centred ? left + w / 2 : left, y: centred ? top + hgt / 2 : top, w, h: hgt };
        Object.assign(element.style, { left: (next.x - info.x0) / info.canvas.width * 100 + "%", top: (next.y - info.y0) / info.canvas.height * 100 + "%", width: w / info.canvas.width * 100 + "%", height: hgt / info.canvas.height * 100 + "%" });
      }
    };
    const move = moveEvent => { this.gesture?.update(this.point(moveEvent)); this.drawOverlay(); };
    const up = () => {
      this.overlay.removeEventListener("pointermove", move);
      const cancelled = !this.gesture || this.gesture.cancelled;
      this.gesture = null;
      if (!cancelled && next) app.run(app.commands.geometry([{ file: item.file, pointer: item.pointer }], [next], tr("Resize")));
      else this.#restore();
    };
    this.overlay.addEventListener("pointermove", move);
    this.overlay.addEventListener("pointerup", up, { once: true });
  }

  #flowMove(items) {
    const app = this.app;
    const targets = items.map(({ file, pointer }) => ({ file, pointer }));
    const ghost = this.#ghost(items.length > 1 ? tr("{0} element|{0} elements", items.length) : this.label(items[0].node), contentOf(items[0]).node.type);
    return {
      kind: "flow",
      update: (p, event) => {
        ghost.move(event);
        const drop = this.dropTarget(p.x, p.y, container => items.every(item => app.contracts.accepts(container, item.node)), targets);
        this.gesture.drop = drop;
        ghost.denied(!drop);
      },
      finish: gesture => {
        const drop = gesture.drop;
        if (drop) app.attempt(() => app.commands.move(targets, drop.file, drop.parentPointer, drop.index));
      },
      cleanup: () => ghost.remove()
    };
  }

  #ghost(label, type) {
    const element = h("div", { class: "ov-ghost" }, icon(type), label);
    document.body.append(element);
    return {
      move: event => Object.assign(element.style, { left: event.clientX + 14 + "px", top: event.clientY + 10 + "px" }),
      denied: value => element.classList.toggle("denied", value),
      remove: () => element.remove()
    };
  }

  // Drag from the ribbon, the catalog or the widget list onto the surface.
  // Pointer-based so it works the same across the iframe boundary; a plain
  // click on the source keeps its own meaning.
  dragSource(element, payload) {
    element.addEventListener("pointerdown", event => {
      if (event.button !== 0) return;
      const x0 = event.clientX, y0 = event.clientY;
      let drag = null;
      const move = moveEvent => {
        if (!drag) {
          if (Math.hypot(moveEvent.clientX - x0, moveEvent.clientY - y0) < 6) return;
          if (this.app.mode !== "design" || !this.app.activeRoot()) return;
          const data = payload();
          if (!data) return;
          drag = { data, ghost: this.#ghost(data.label, data.icon ?? "widget") };
          this.gesture = { kind: "insert" };
          document.body.style.cursor = "copy";
        }
        drag.ghost.move(moveEvent);
        const over = document.elementFromPoint(moveEvent.clientX, moveEvent.clientY);
        const drop = this.overlay.contains(over) ? this.#insertTarget(drag.data, this.point(moveEvent)) : null;
        this.gesture.drop = drop;
        drag.ghost.denied(!drop);
        this.drawOverlay();
      };
      const up = () => {
        document.removeEventListener("pointermove", move, true);
        document.removeEventListener("pointerup", up, true);
        if (!drag) return;
        document.body.style.cursor = "";
        drag.ghost.remove();
        const drop = this.gesture?.drop;
        this.gesture = null;
        const swallow = click => { click.stopImmediatePropagation(); click.preventDefault(); };
        element.addEventListener("click", swallow, { capture: true, once: true });
        setTimeout(() => element.removeEventListener("click", swallow, true), 0);
        if (drop) this.#insert(drag.data, drop);
        else this.drawOverlay();
      };
      document.addEventListener("pointermove", move, true);
      document.addEventListener("pointerup", up, true);
    });
  }

  #insertTarget(data, p) {
    const contracts = this.app.contracts;
    const accepts = container => {
      const canvas = contracts.get(container.type)?.layout === "canvas";
      if (data.kind === "element") return canvas || contracts.get(data.type)?.placement !== "canvas";
      return true;
    };
    return this.dropTarget(p.x, p.y, accepts);
  }

  #insert(data, drop) {
    const app = this.app;
    const target = { file: drop.file, parentPointer: drop.parentPointer, index: drop.index, parent: drop.parent, x: drop.x, y: drop.y };
    if (data.kind === "element") app.insertElement(data.type, target);
    else if (data.kind === "widget") app.insertWidget(data.qualified, target);
    else if (data.kind === "devices") app.insertDevices(data.ids, target, data.representation);
  }

  // ------------------------------------------------------------ keyboard helpers

  selectAllSiblings() {
    const app = this.app;
    const root = app.activeRoot();
    if (!root) return;
    const [item] = app.selection;
    let container = root;
    if (item && item.pointer !== root.pointer) {
      const { parent } = parentOf(item.pointer);
      if (parent.endsWith("/children")) container = { file: item.file, pointer: parent.slice(0, -"/children".length), node: get(app.workspace.files.get(item.file), parent.slice(0, -"/children".length)) };
    }
    const children = container.node?.children ?? [];
    app.select(children.map((child, i) => ({ file: container.file ?? root.file, pointer: container.pointer + "/children/" + i, node: child })));
  }

  nudge(key, step) {
    const app = this.app;
    const items = app.selection.filter(item => app.editable(item.file, item.pointer));
    if (!items.length) return false;
    if (items.every(item => this.#placed(item))) {
      const d = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step] }[key];
      app.run(app.commands.geometry(items.map(({ file, pointer }) => ({ file, pointer })), items.map(item => ({ x: item.node.x + d[0], y: item.node.y + d[1] })), tr("Move##nudge"), "nudge:" + items.map(i => i.pointer).join("|")));
      return true;
    }
    if (items.length !== 1) return false;
    const [item] = items;
    const { parent, key: index } = parentOf(item.pointer);
    if (!parent.endsWith("/children")) return false;
    const container = parent.slice(0, -"/children".length);
    const siblings = get(app.workspace.files.get(item.file), parent);
    const backwards = key === "ArrowUp" || key === "ArrowLeft";
    const to = Number(index) + (backwards ? -1 : 2);
    if (to < 0 || to > siblings.length) return true;
    app.attempt(() => app.commands.move([{ file: item.file, pointer: item.pointer }], item.file, container, to));
    return true;
  }

  // Ctrl+arrows: the right or bottom edge moves, the opposite one stays, as
  // when dragging the bottom right handle.
  resizeBy(key, step) {
    const app = this.app;
    const items = app.selection.filter(item => app.editable(item.file, item.pointer));
    if (!items.length || !items.every(item => item.node.type === "place")) return false;
    const [dw, dh] = { ArrowLeft: [-step, 0], ArrowRight: [step, 0], ArrowUp: [0, -step], ArrowDown: [0, step] }[key];
    const updates = items.map(({ node }) => {
      const b = box(node);
      const grow = (size, change) => change ? Math.max(Math.min(MIN_SIZE, size), size + change) : size;
      const width = b.right - b.left, height = b.bottom - b.top;
      const w = grow(width, dw), hgt = grow(height, dh);
      const shift = (node.anchor ?? "center") === "center" ? 0.5 : 0;
      return dw ? { x: node.x + (w - width) * shift, w } : { y: node.y + (hgt - height) * shift, h: hgt };
    });
    app.run(app.commands.geometry(items.map(({ file, pointer }) => ({ file, pointer })), updates, tr("Resize"), "resize:" + items.map(i => i.pointer).join("|")));
    return true;
  }

  // ------------------------------------------------------------ context menu

  contextMenu(x, y) {
    const app = this.app;
    const has = app.selection.length > 0;
    const single = app.selection.length === 1 ? app.selection[0] : null;
    const placed = has && app.selection.every(item => this.#placed(item));
    const items = [
      { label: tr("Cut"), icon: "cut", shortcut: "Ctrl+X", disabled: !has, run: () => app.cut() },
      { label: tr("Copy"), icon: "copy", shortcut: "Ctrl+C", disabled: !has, run: () => app.copy() },
      { label: tr("Paste"), icon: "paste", shortcut: "Ctrl+V", disabled: !app.clipboard, run: () => app.paste() },
      { label: tr("Duplicate"), icon: "duplicate", shortcut: "Ctrl+D", disabled: !has, run: () => app.run(app.commands.duplicate(app.selectedTargets())) },
      { label: tr("Delete"), icon: "delete", shortcut: "Delete", disabled: !has, run: () => app.deleteSelection() },
      "-",
      { label: tr("Select the parent element"), icon: "arrowUp", shortcut: "Alt+↑", disabled: !single, run: () => app.selectParent() },
      { label: tr("Group##verb"), icon: "group", shortcut: "Ctrl+G", disabled: !has || placed, run: () => app.attempt(() => app.commands.group(app.selectedTargets())) }
    ];
    if (placed) {
      items.push({ label: tr("To front"), icon: "front", run: () => app.run(app.commands.layer(app.selectedTargets(), 1)) },
        { label: tr("To back"), icon: "back", run: () => app.run(app.commands.layer(app.selectedTargets(), -1)) });
    }
    const content = single && contentOf(single).node;
    if (content?.type === "widget" && app.env.index.widgets.has(content.widget)) {
      items.push("-", { label: tr("Edit widget {0}", content.widget), icon: "edit", run: () => app.openDocument({ kind: "widget", qualified: content.widget }) });
    }
    if (single) {
      const device = app.inspector.boundDevice(single.node);
      if (device) {
        const options = app.commands.representations(device, this.#placed(single) ? "canvas" : "flow");
        items.push("-", ...options.slice(0, 8).map(option => ({ label: tr("Show as: {0}", option.title), icon: "widget", run: () => app.run(app.commands.changeRepresentation(app.selectedTargets(), option.id)) })));
      }
      items.push("-", { label: tr("Create a widget from the selection…"), icon: "widget", run: () => app.left.extractWidget() });
    }
    showMenu(items, x, y);
  }
}

function px(rect) {
  return { left: rect.left + "px", top: rect.top + "px", width: rect.width + "px", height: rect.height + "px" };
}
