// Read-only index over the workspace files: which file is the manifest,
// which are pages and libraries, where every node lives, and what binding
// scope applies at a given node. Rebuilt after each change; cheap for the
// reference house (hundreds of nodes, not hundreds of thousands).

import { get, join } from "./json.js";
import { groupLibraries } from "./libraries.js";

export const SITE = "site.json";

export class ProjectIndex {
  constructor(workspace) {
    this.files = workspace.files;
    this.site = this.files.get(SITE);
    this.pages = [];
    this.libraries = [];
    this.widgets = new Map();
    this.locations = new Map(); // node object -> { file, pointer }
    if (!this.site) return;
    for (const path of this.site.pages ?? []) {
      const page = this.files.get(path);
      if (page) this.pages.push({ id: page.id, path, page });
    }
    // Each widget is its own file; its tree starts at the file root.
    this.libraries = groupLibraries(this.files, (this.site.libraries ?? []).filter(path => typeof path === "string"));
    for (const library of this.libraries) {
      for (const widget of library.widgets) if (!this.widgets.has(widget.qualified)) this.widgets.set(widget.qualified, widget);
    }
    for (const root of this.roots()) {
      for (const entry of walk(root.value, root.pointer)) this.locations.set(entry.node, { file: root.file, pointer: entry.pointer });
    }
  }

  // Node trees: page bodies and widget definition bodies.
  roots() {
    const roots = this.pages.map(({ path, page }) => ({ file: path, pointer: "/body", value: page.body, kind: "page", owner: page }));
    for (const widget of this.widgets.values()) {
      roots.push({ file: widget.path, pointer: join(widget.pointer, "body"), value: widget.definition.body, kind: "widget", owner: widget });
    }
    return roots;
  }

  page(id) {
    return this.pages.find(page => page.id === id);
  }

  pageFile(path) {
    return this.pages.find(page => page.path === path);
  }

  locate(node) {
    return this.locations.get(node);
  }

  node(file, pointer) {
    return get(this.files.get(file), pointer);
  }

  // The element an item belongs to in the Designer: the content of a placed
  // element stands for the placed element itself (see contentOf).
  element({ file, pointer }) {
    if (pointer?.endsWith("/child")) {
      const owner = { file, pointer: pointer.slice(0, -"/child".length) };
      owner.node = this.node(file, owner.pointer);
      if (owner.node?.type === "place") return owner;
    }
    return { file, pointer, node: this.node(file, pointer) };
  }

  nodesIn(file) {
    return this.roots().filter(root => root.file === file).flatMap(root => [...walk(root.value, root.pointer)]);
  }

  // Ancestors from the tree root down to (and including) the node.
  ancestry(file, pointer) {
    const root = this.roots().find(item => item.file === file && (pointer === item.pointer || pointer.startsWith(item.pointer + "/")));
    if (!root) return null;
    // Follow the pointer down instead of walking the whole tree: this runs
    // for every node on every validation.
    const chain = [];
    let entry = { node: root.value, pointer: root.pointer, parent: null, slot: null };
    while (entry?.node && typeof entry.node === "object" && entry.node.type) {
      chain.push(entry);
      entry = childOn(entry, pointer);
    }
    return { root, chain };
  }

  // What a binding at this node may refer to.
  scope(file, pointer) {
    const found = this.ancestry(file, pointer);
    const scope = { file, pointer, kind: found?.root.kind ?? "page", state: {}, inputs: null, collection: null, canvas: null, page: null, widget: null };
    if (!found) return scope;
    Object.assign(scope.state, this.site?.state ?? {});
    if (found.root.kind === "page") {
      scope.page = found.root.owner;
      Object.assign(scope.state, scope.page.state ?? {});
    } else {
      scope.widget = found.root.owner;
      scope.inputs = found.root.owner.definition.inputs ?? {};
    }
    for (const entry of found.chain) {
      if (entry.node === found.chain.at(-1).node) break;
      if (entry.node.type === "repeat" || entry.node.type === "table") scope.collection = entry.node.query ?? {};
      if (entry.node.type === "canvas") scope.canvas = entry.node;
    }
    return scope;
  }

  // Every place that references a given page, for rename and delete.
  pageReferences(id) {
    const references = [];
    if (this.site.defaultPage === id) references.push({ file: SITE, pointer: "/defaultPage" });
    this.site.navigation?.forEach((item, i) => { if (item.page === id) references.push({ file: SITE, pointer: join("/navigation", i, "page") }); });
    for (const { path, page } of this.pages) {
      if (page.parent === id) references.push({ file: path, pointer: "/parent" });
    }
    for (const root of this.roots()) {
      for (const { node, pointer } of walk(root.value, root.pointer)) {
        if (node.type === "link" && node.page === id) references.push({ file: root.file, pointer: join(pointer, "page") });
        for (const [key, action] of actionsOf(node)) {
          if (action.kind === "navigate" && action.page === id) references.push({ file: root.file, pointer: join(pointer, key, "page") });
        }
      }
    }
    return references;
  }

  // Every place that names a widget: instances and detail variants, in
  // pages and in other widgets' bodies.
  widgetReferences(qualified) {
    const references = [];
    for (const root of this.roots()) {
      for (const { node, pointer } of walk(root.value, root.pointer)) {
        if (node.type === "widget" && node.widget === qualified) references.push({ file: root.file, pointer: join(pointer, "widget"), node, owner: root.owner, kind: root.kind });
        if (node.type === "detail") {
          for (const [profile, name] of Object.entries(node.variants ?? {})) {
            if (name === qualified) references.push({ file: root.file, pointer: join(pointer, "variants", profile), node, owner: root.owner, kind: root.kind });
          }
        }
      }
    }
    return references;
  }

  // Constant component references anywhere in the project.
  deviceUsages(isDevice) {
    const usages = new Map();
    const add = (id, entry) => {
      if (!usages.has(id)) usages.set(id, []);
      usages.get(id).push(entry);
    };
    for (const root of this.roots()) {
      for (const { node, pointer } of walk(root.value, root.pointer)) {
        for (const id of constantDevices(node, isDevice, false)) add(id, { file: root.file, pointer, node, how: "vazba" });
        if (node.type === "repeat" || node.type === "table") add("*" + (node.query?.profile ?? ""), { file: root.file, pointer, node, how: "kolekce" });
      }
    }
    return usages;
  }
}

// A placed element ("place") only gives its content a position on a canvas.
// In the file these are two nodes, in the Designer one element: the placed
// node is selected, moved and deleted, the content gives it its name, icon
// and properties. Every other node is its own content.
export function contentOf({ file, pointer, node }) {
  return node?.type === "place" && node.child?.type ? { file, pointer: join(pointer, "child"), node: node.child } : { file, pointer, node };
}

// The child node of `entry` that lies on the way to `pointer`; the same
// slots as walk().
function childOn({ node, pointer: own }, pointer) {
  const match = /^\/(?:(children)\/(\d+)|(template)|(child)|(columns)\/(\d+)\/cell)(?=\/|$)/.exec(pointer.slice(own.length));
  if (!match) return null;
  const [path, children, i, template, child, , column] = match;
  const slot = children ?? template ?? child ?? "cell";
  const next = children ? Array.isArray(node.children) && node.children[i] :
    slot === "cell" ? Array.isArray(node.columns) && node.columns[column]?.cell : node[slot];
  return { node: next, pointer: own + path, parent: node, slot };
}

// Depth-first walk over a node tree, yielding each node with its pointer.
export function* walk(node, pointer, parent = null, slot = null) {
  if (!node || typeof node !== "object" || !node.type) return;
  yield { node, pointer, parent, slot };
  if (Array.isArray(node.children)) {
    for (let i = 0; i < node.children.length; i++) yield* walk(node.children[i], join(pointer, "children", i), node, "children");
  }
  if (node.template) yield* walk(node.template, join(pointer, "template"), node, "template");
  if (node.child) yield* walk(node.child, join(pointer, "child"), node, "child");
  if (Array.isArray(node.columns)) {
    for (let i = 0; i < node.columns.length; i++) yield* walk(node.columns[i].cell, join(pointer, "columns", i, "cell"), node, "cell");
  }
}

export function actionsOf(node) {
  return Object.entries(node).filter(([, value]) => value && typeof value === "object" && !Array.isArray(value) && typeof value.kind === "string");
}

// Device ids written as constants in the node's own properties (and, with
// deep=true, in nested nodes too). Used for "change device", usage search
// and generalising a group into a widget.
export function constantDevices(node, isDevice, deep = true, out = new Set()) {
  const visit = value => {
    if (value === null || typeof value !== "object") return;
    if (Array.isArray(value)) {
      value.forEach(item => visit(item));
      return;
    }
    if (value.type && value !== node && !deep) return;
    if (value.ref === "property" && typeof value.device === "string") out.add(value.device);
    if (value.ref === "count" && value.query?.ids) value.query.ids.forEach(id => out.add(id));
    if ((value.kind === "write" || value.kind === "command") && typeof value.device === "string") out.add(value.device);
    if (value.kind === "select" && isDevice(value.value)) out.add(value.value);
    if (value.type === "widget") {
      for (const input of Object.values(value.inputs ?? {})) if (isDevice(input)) out.add(input);
    }
    for (const [childKey, child] of Object.entries(value)) {
      // Query objects and variant maps hold no component constants.
      if (childKey === "query" || childKey === "variants") continue;
      visit(child);
    }
  };
  visit(node);
  return out;
}
