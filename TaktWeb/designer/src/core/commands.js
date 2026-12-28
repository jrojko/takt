// Designer commands: user intentions turned into one transaction of
// document operations. Every command returns { label, operations, select }
// where `select` lists {file, pointer} valid after the operations. Nothing
// here touches the DOM; the UI, keyboard, tree and tests all use these.

import { clone, get, join, parentOf } from "./json.js";
import { applyAll } from "./patch.js";
import { SITE, actionsOf, constantDevices, walk } from "./project.js";
import { WIDGET_NAME, libraryNamespace, widgetFile } from "./libraries.js";
import { profileAccepts } from "./catalog.js";
import { tr, webText } from "../i18n.js";

export class Commands {
  constructor(context) {
    this.context = context; // () => { workspace, index, contracts, catalog }
  }

  get env() {
    return this.context();
  }

  // ------------------------------------------------------------ properties

  setProperty(targets, name, value, { coalesce, label } = {}) {
    const operations = [];
    for (const { file, pointer } of targets) {
      const node = get(this.env.workspace.files.get(file), pointer);
      if (!node) continue;
      const path = join(pointer, name);
      if (value === undefined) {
        if (Object.hasOwn(node, name)) operations.push({ file, op: "remove", path });
      } else if (Object.hasOwn(node, name)) {
        operations.push({ file, op: "replace", path, value: clone(value) });
      } else {
        operations.push({ file, op: "add", path, value: clone(value) });
      }
    }
    return { label: label ?? tr("Change {0}", name), operations, coalesce: coalesce ?? "prop:" + name + ":" + targets.map(t => t.file + t.pointer).join("|"), select: targets };
  }

  setValue(file, pointer, value, label = tr("Edit")) {
    const exists = get(this.env.workspace.files.get(file), pointer) !== undefined;
    return {
      label,
      operations: [value === undefined ? { file, op: "remove", path: pointer } : { file, op: exists ? "replace" : "add", path: pointer, value: clone(value) }],
      coalesce: "value:" + file + pointer
    };
  }

  // ------------------------------------------------------------ structure

  newId(file, base, taken = new Set()) {
    const used = new Set(taken);
    for (const { node } of this.env.index.nodesIn(file)) if (node.id) used.add(node.id);
    const stem = base.toLowerCase().normalize("NFD").replace(/\p{Diacritic}/gu, "").replace(/[^a-z0-9]+/g, "-").replace(/^-+|-+$/g, "").replace(/^(?![a-z])/, "n-") || "uzel";
    let id = stem;
    for (let i = 2; used.has(id); i++) id = stem + "-" + i;
    taken.add(id);
    return id;
  }

  // A copy that keeps no id of the original (ids must stay unique per file).
  fresh(node, file, taken = new Set()) {
    const copy = clone(node);
    for (const { node: child } of walk(copy, "")) {
      if (child.id) child.id = this.newId(file, child.id.replace(/-\d+$/, ""), taken);
    }
    return copy;
  }

  insert(file, parentPointer, index, nodes, label = tr("Insert")) {
    const parent = get(this.env.workspace.files.get(file), parentPointer);
    const operations = [];
    const select = [];
    nodes.forEach((node, i) => {
      const pointer = join(parentPointer, "children", index + i);
      operations.push({ file, op: "add", path: pointer, value: node });
      select.push({ file, pointer });
    });
    if (!parent?.children) throw new Error(tr("The target is not a container."));
    return { label, operations, select };
  }

  remove(targets) {
    const sorted = [...targets].sort((a, b) => compareIndexPaths(b.pointer, a.pointer));
    const operations = [];
    for (const { file, pointer } of sorted) {
      const { key } = parentOf(pointer);
      if (!/^\d+$/.test(key)) continue; // root, template and placement slots are replaced, not removed
      operations.push({ file, op: "remove", path: pointer });
    }
    return { label: tr("Delete"), operations, select: [] };
  }

  // Move nodes into a container before the node now at `index`. Within one
  // file this is a JSON move (the node object keeps its identity); across
  // files the node is copied with fresh ids. Pointers are computed on a
  // scratch copy, step by step, exactly as the operations will apply.
  move(targets, file, parentPointer, index) {
    const scratch = scratchFiles(this.env.workspace.files);
    const ordered = [...targets].sort((a, b) => a.file === b.file ? compareIndexPaths(a.pointer, b.pointer) : a.file < b.file ? -1 : 1);
    const moving = ordered.map(t => ({ file: t.file, node: get(scratch.get(t.file), t.pointer) }));
    const parent = get(scratch.get(file), parentPointer);
    if (!Array.isArray(parent?.children)) throw new Error(tr("The target is not a container."));
    for (const item of moving) {
      if (item.file === file && findPointer(item.node, parent) !== null) throw new Error(tr("An element cannot be moved into itself."));
    }
    // Insert before the first sibling at or after `index` that is not moving.
    const anchor = parent.children.slice(index).find(child => !moving.some(item => item.node === child)) ?? null;
    const operations = [];
    const placed = [];
    for (const item of moving) {
      const from = findPointer(scratch.get(item.file), item.node);
      let op;
      if (item.file === file) {
        applyAll(scratch, [{ file, op: "remove", path: from }]);
        const to = anchor ? parent.children.indexOf(anchor) : parent.children.length;
        applyAll(scratch, [{ file, op: "add", path: join(findPointer(scratch.get(file), parent), "children", to), value: item.node }]);
        op = { file, op: "move", from, path: join(findPointer(scratch.get(file), parent), "children", to) };
        placed.push(item.node);
        if (op.from !== op.path) operations.push(op);
      } else {
        const copy = this.fresh(item.node, file);
        applyAll(scratch, [{ file: item.file, op: "remove", path: from }]);
        const to = anchor ? parent.children.indexOf(anchor) : parent.children.length;
        const path = join(findPointer(scratch.get(file), parent), "children", to);
        applyAll(scratch, [{ file, op: "add", path, value: copy }]);
        operations.push({ file: item.file, op: "remove", path: from }, { file, op: "add", path, value: clone(copy) });
        placed.push(copy);
      }
    }
    const select = placed.map(node => ({ file, pointer: findPointer(scratch.get(file), node) }));
    return { label: tr("Move"), operations, select };
  }

  duplicate(targets) {
    const operations = [];
    const copies = [];
    const taken = new Set();
    const sorted = [...targets].sort((a, b) => compareIndexPaths(b.pointer, a.pointer));
    for (const { file, pointer } of sorted) {
      const { parent, key } = parentOf(pointer);
      if (!/^\d+$/.test(key)) continue;
      const node = get(this.env.workspace.files.get(file), pointer);
      const copy = this.fresh(node, file, taken);
      if (copy.x !== undefined) { copy.x += 24; copy.y += 24; }
      operations.push({ file, op: "add", path: join(parent, Number(key) + 1), value: copy });
      copies.push({ file, node: copy });
    }
    return { label: tr("Duplicate"), operations, select: selectionAfter(this.env.workspace.files, operations, copies) };
  }

  // Wrap siblings into a new container; the inverse unwraps.
  group(targets, type = "column") {
    if (!targets.length) return null;
    const { file } = targets[0];
    const parents = new Set(targets.map(t => parentOf(t.pointer).parent));
    if (parents.size !== 1 || targets.some(t => t.file !== file)) throw new Error(tr("Only elements of one container can be grouped."));
    const parentArray = [...parents][0];
    const parent = get(this.env.workspace.files.get(file), parentOf(parentArray).parent);
    if (this.env.contracts.get(parent?.type)?.layout === "canvas") throw new Error(tr("Elements on a free canvas cannot be grouped."));
    const indices = targets.map(t => Number(parentOf(t.pointer).key)).sort((a, b) => a - b);
    const nodes = indices.map(i => get(this.env.workspace.files.get(file), join(parentArray, i)));
    const container = { ...clone(this.env.contracts.get(type).template), id: this.newId(file, webText(this.env.index.site, "group")), children: nodes };
    if (type === "panel") container.title = webText(this.env.index.site, "Group");
    const operations = indices.slice().reverse().map(i => ({ file, op: "remove", path: join(parentArray, i) }));
    operations.push({ file, op: "add", path: join(parentArray, indices[0]), value: container });
    return { label: tr("Group##verb"), operations, select: [{ file, pointer: join(parentArray, indices[0]) }] };
  }

  ungroup(target) {
    const { file, pointer } = target;
    const node = get(this.env.workspace.files.get(file), pointer);
    const { parent, key } = parentOf(pointer);
    if (!node?.children || !/^\d+$/.test(key)) return null;
    const operations = [{ file, op: "remove", path: pointer }];
    const select = [];
    node.children.forEach((child, i) => {
      operations.push({ file, op: "add", path: join(parent, Number(key) + i), value: child });
      select.push({ file, pointer: join(parent, Number(key) + i) });
    });
    return { label: tr("Ungroup"), operations, select };
  }

  // ------------------------------------------------------------ devices

  // Representations a component can be shown as, from contracts and the
  // library metadata. `place` is "canvas" or "flow".
  representations(device, place) {
    const { index, contracts } = this.env;
    const result = [];
    const markerKinds = contracts.markerProfiles();
    if (place === "canvas" && markerKinds[device.profile]) {
      result.push({ id: "marker", title: tr("Floor plan marker"), representation: "marker" });
    }
    for (const widget of index.widgets.values()) {
      const inputs = widget.definition.inputs ?? {};
      const component = Object.entries(inputs).filter(([, input]) => input.type === "component");
      const others = Object.entries(inputs).filter(([, input]) => input.type !== "component");
      if (component.length !== 1 || !profileAccepts(component[0][1].profile, device.profile, device.deviceClass)) continue;
      if (others.some(([, input]) => input.type !== "string")) continue;
      result.push({ id: "widget:" + widget.qualified, title: widget.definition.title ?? widget.qualified, representation: widget.definition.representation ?? "card", widget: widget.qualified });
    }
    for (const [name, property] of Object.entries(device.properties)) {
      if (property.type === "boolean") result.push({ id: "indicator:" + name, title: tr("Indicator {0}", name), representation: "value", property: name });
      if (property.type === "number") result.push({ id: "value:" + name, title: tr("Value {0}", name), representation: "value", property: name });
      if (property.type === "string") result.push({ id: "text:" + name, title: tr("Value {0}", name), representation: "value", property: name });
      if (property.writable)
        result.push({ id: "field:" + name, title: tr("Control {0}", name), representation: "control", property: name });
    }
    if (device.contractId || device.members) {
      for (const [command, parameters] of Object.entries(device.commands))
        if (Object.keys(parameters).length === 0)
          result.push({ id: "command:" + command, title: tr("Command {0}", command.split(":").at(-1)), representation: "control", command });
    }
    return result;
  }

  defaultRepresentation(device, place, parentNode) {
    const options = this.representations(device, place);
    const preference = place === "canvas" ? ["marker", "tile", "card", "row"] :
      parentNode?.type === "detail" ? ["detail"] : parentNode?.layout === "plan" ? ["detail", "card", "row"] : ["row", "tile", "card", "detail"];
    for (const representation of preference) {
      const option = options.find(item => item.representation === representation);
      if (option) return option;
    }
    return options[0];
  }

  makeNode(device, option, file, taken, scope) {
    const id = this.newId(file, (option.representation ?? webText(this.env.index.site, "element")) + "-" + device.id.replace(/\W+/g, "-"), taken);
    const property = name => ({ ref: "property", device: device.id, property: name });
    if (option.id === "marker") {
      const kinds = this.env.contracts.markerProfiles();
      const valueProperty = { cover: "position", "takt.cover": "Position", "takt.light": "IsOn" }[device.profile] ?? "on";
      return {
        type: "marker", id, x: 0, y: 0, label: device.name, kind: kinds[device.profile],
        value: property(valueProperty), action: { kind: "select", key: scope.selectionKey, value: device.id }
      };
    }
    if (option.widget) {
      const inputs = {};
      for (const [key, input] of Object.entries(this.env.index.widgets.get(option.widget).definition.inputs ?? {})) {
        inputs[key] = input.type === "component" ? device.id : device.name;
      }
      return { type: "widget", id, widget: option.widget, inputs };
    }
    if (option.command) return { type: "button", id, label: device.name + " · " + option.command.split(":").at(-1),
      action: { kind: "command", device: device.id, command: option.command, args: {} } };
    const [kind, name] = option.id.split(":");
    const member = device.properties[name];
    if (kind === "indicator") return { type: "indicator", id, value: property(name), on: webText(this.env.index.site, "{0}: on", device.name), off: webText(this.env.index.site, "{0}: off", device.name) };
    // Dates, times and durations read as on the PLC pages (text.format).
    const format = { date: "date", datetime: "datetime", time: "time", duration: "duration" }[member.logicalType];
    if (kind === "value" && format) return { type: "text", id, text: property(name), format };
    if (kind === "value") return { type: "value", id, value: property(name), unit: member.unit || "-" };
    if (kind === "text") return format ? { type: "text", id, text: property(name), format } : { type: "text", id, text: property(name) };
    const field = {
      type: "field", id, label: device.name,
      kind: { enum: "select", date: "date", datetime: "datetime-local", time: "time" }[member.logicalType] ??
        (member.type === "string" ? "text" : member.type), value: property(name), showLabel: true,
      action: { kind: "write", device: device.id, property: name, value: { ref: "event" } }
    };
    if (device.contractId) {
      if (member.min != null) field.min = member.min;
      if (member.max != null) field.max = member.max;
      if (member.step != null) field.step = member.step;
      if (member.logicalType === "time" || member.logicalType === "datetime") field.step = 0.001;
    }
    // A duration in ms is edited in whole minutes.
    if (member.logicalType === "duration") {
      Object.assign(field, { scale: 60000, unit: "min", step: 1 });
      if (field.min != null) field.min = Math.ceil(field.min / 60000);
      if (field.max != null) field.max = Math.floor(field.max / 60000);
    }
    return field;
  }

  // Selection state for markers: the key used by a shared detail on the
  // page, or a new "selected" state declared in the same transaction.
  selectionKey(file, operations) {
    const page = this.env.index.pageFile(file)?.page;
    if (!page) return "selected";
    for (const { node } of this.env.index.nodesIn(file)) {
      if (node.type === "detail" && node.selection?.ref === "state") return node.selection.key;
    }
    if (page.state?.selected?.type === "component") return "selected";
    if (!page.state) operations.push({ file, op: "add", path: "/state", value: {} });
    operations.push({ file, op: "add", path: "/state/selected", value: { type: "component", initial: null } });
    return "selected";
  }

  // Insert many components at once. On a canvas the new markers are laid out
  // in a compact grid around the drop point, ready to be dragged into place.
  insertDevices(ids, target, representationId) {
    const { catalog, workspace, contracts } = this.env;
    const devices = ids.map(id => catalog.device(id)).filter(Boolean);
    if (!devices.length) return null;
    const { file, parentPointer } = target;
    const parent = get(workspace.files.get(file), parentPointer);
    const canvas = contracts.get(parent.type)?.layout === "canvas";
    const operations = [];
    const scope = { selectionKey: canvas ? this.selectionKey(file, operations) : null };
    const taken = new Set();
    const nodes = [];
    for (const device of devices) {
      const options = this.representations(device, canvas ? "canvas" : "flow");
      const option = options.find(item => item.id === representationId) ?? this.defaultRepresentation(device, canvas ? "canvas" : "flow", parent);
      if (!option) continue;
      let node = this.makeNode(device, option, file, taken, scope);
      if (canvas && node.type !== "marker") {
        node = { type: "place", id: this.newId(file, webText(this.env.index.site, "place"), taken), x: 0, y: 0, w: 220, h: 64, child: node };
      }
      nodes.push(node);
    }
    if (canvas) {
      const x0 = parent.originX ?? 0, y0 = parent.originY ?? 0;
      arrange(nodes, target.x ?? x0 + parent.width / 2, target.y ?? y0 + parent.height / 2, parent.width, parent.height, x0, y0);
    }
    const index = target.index ?? parent.children.length;
    const inserted = this.insert(file, parentPointer, index, nodes, nodes.length > 1 ? tr("Insert {0} element|Insert {0} elements", nodes.length) : tr("Insert {0}", devices[0].name));
    return { ...inserted, operations: [...operations, ...inserted.operations] };
  }

  // Replace the representation of nodes bound to one component.
  changeRepresentation(targets, representationId) {
    const { workspace, catalog } = this.env;
    const operations = [];
    for (const { file, pointer } of targets) {
      const node = get(workspace.files.get(file), pointer);
      const ids = [...constantDevices(node, id => Boolean(catalog.device(id)))];
      if (ids.length !== 1) continue;
      const device = catalog.device(ids[0]);
      const canvas = node.type === "marker" || node.type === "place";
      const option = this.representations(device, canvas ? "canvas" : "flow").find(item => item.id === representationId);
      if (!option) continue;
      const scope = { selectionKey: node.action?.key ?? this.selectionKey(file, operations) };
      let replacement = this.makeNode(device, option, file, new Set(), scope);
      if (node.id) replacement.id = node.id;
      if (canvas) {
        if (replacement.type === "marker") Object.assign(replacement, { x: node.x, y: node.y });
        else replacement = { type: "place", id: node.id ?? this.newId(file, webText(this.env.index.site, "place")), x: node.x, y: node.y, w: node.w ?? 220, h: node.h ?? 64, child: replacement };
      }
      operations.push({ file, op: "replace", path: pointer, value: replacement });
    }
    return { label: tr("Change the representation"), operations, select: targets };
  }

  // Rebind every constant reference to one component in the subtree.
  changeDevice(targets, from, to) {
    const { workspace, catalog } = this.env;
    const operations = [];
    const next = catalog.device(to);
    for (const { file, pointer } of targets) {
      const node = get(workspace.files.get(file), pointer);
      const copy = replaceDevice(clone(node), from, to, catalog.device(from)?.name, next?.name);
      operations.push({ file, op: "replace", path: pointer, value: copy });
    }
    return { label: tr("Change the component"), operations, select: targets };
  }

  // Duplicate one node for other components (e.g. a row designed for one
  // light, repeated for the selected ones).
  duplicateFor(target, ids) {
    const { workspace, catalog } = this.env;
    const node = get(workspace.files.get(target.file), target.pointer);
    const sources = [...constantDevices(node, id => Boolean(catalog.device(id)))];
    if (sources.length !== 1) throw new Error(tr("The element must be bound to exactly one component."));
    const { parent, key } = parentOf(target.pointer);
    const taken = new Set();
    const operations = [];
    const select = [];
    ids.filter(id => id !== sources[0]).forEach((id, i) => {
      const copy = replaceDevice(this.fresh(node, target.file, taken), sources[0], id, catalog.device(sources[0])?.name, catalog.device(id)?.name);
      if (copy.x !== undefined) { copy.x = Math.round(copy.x + 30 * (i + 1)); copy.y = Math.round(copy.y + 30 * (i + 1)); }
      const pointer = join(parent, Number(key) + 1 + i);
      operations.push({ file: target.file, op: "add", path: pointer, value: copy });
      select.push({ file: target.file, pointer });
    });
    return { label: tr("Duplicate for {0} component|Duplicate for {0} components", select.length), operations, select };
  }

  // ------------------------------------------------------------ canvas

  geometry(targets, updates, label = tr("Edit the geometry"), coalesce) {
    const operations = [];
    targets.forEach(({ file, pointer }, i) => {
      const node = get(this.env.workspace.files.get(file), pointer);
      for (const [name, value] of Object.entries(updates[i] ?? {})) {
        if (value === undefined) continue;
        const rounded = Math.round(value * 10) / 10;
        if (node[name] === rounded) continue;
        operations.push({ file, op: Object.hasOwn(node, name) ? "replace" : "add", path: join(pointer, name), value: rounded });
      }
    });
    return { label, operations, select: targets, coalesce };
  }

  align(targets, mode) {
    const nodes = targets.map(t => get(this.env.workspace.files.get(t.file), t.pointer));
    const boxes = nodes.map(box);
    const left = Math.min(...boxes.map(b => b.left)), right = Math.max(...boxes.map(b => b.right));
    const top = Math.min(...boxes.map(b => b.top)), bottom = Math.max(...boxes.map(b => b.bottom));
    const updates = boxes.map(b => {
      switch (mode) {
        case "left": return { x: b.x + left - b.left };
        case "right": return { x: b.x + right - b.right };
        case "center": return { x: b.x + (left + right) / 2 - (b.left + b.right) / 2 };
        case "top": return { y: b.y + top - b.top };
        case "bottom": return { y: b.y + bottom - b.bottom };
        case "middle": return { y: b.y + (top + bottom) / 2 - (b.top + b.bottom) / 2 };
        default: return {};
      }
    });
    return this.geometry(targets, updates, tr("Align"));
  }

  distribute(targets, axis) {
    if (targets.length < 3) return null;
    const items = targets.map(t => ({ t, b: box(get(this.env.workspace.files.get(t.file), t.pointer)) }));
    const key = axis === "horizontal" ? "cx" : "cy";
    items.sort((a, b) => a.b[key] - b.b[key]);
    const first = items[0].b[key], last = items.at(-1).b[key];
    const step = (last - first) / (items.length - 1);
    const ordered = items.map(item => item.t);
    const updates = items.map((item, i) => axis === "horizontal" ? { x: item.b.x + first + step * i - item.b.cx } : { y: item.b.y + first + step * i - item.b.cy });
    return this.geometry(ordered, updates, tr("Distribute evenly"));
  }

  layer(targets, change) {
    const updates = targets.map(t => {
      const node = get(this.env.workspace.files.get(t.file), t.pointer);
      const z = Math.max(0, Math.min(99, (node.z ?? 0) + change));
      return { z };
    });
    return this.geometry(targets, updates, change > 0 ? tr("Bring to front") : tr("Send to back"));
  }

  // ------------------------------------------------------------ collections

  // A list over all components of a profile (or of one array declaration),
  // with the row widget as the item template.
  createCollection(file, parentPointer, index, criteria) {
    const { catalog } = this.env;
    const sample = catalog.query(criteria)[0];
    if (!sample) throw new Error(tr("The collection is empty."));
    const option = this.defaultRepresentation(sample, "flow", { type: "column" });
    const template = option.widget ?
      { type: "widget", widget: option.widget, inputs: Object.fromEntries(Object.entries(this.env.index.widgets.get(option.widget).definition.inputs).map(([key, input]) => [key, input.type === "component" ? { ref: "item", key: "id" } : { ref: "item", key: "name" }])) } :
      { type: "text", text: { ref: "item", key: "name" } };
    const node = { type: "repeat", id: this.newId(file, webText(this.env.index.site, "collection-") + (criteria.profile ?? webText(this.env.index.site, "components"))), query: criteria, template, sortBy: "path" };
    if (catalog.query(criteria).some(device => device.group)) node.groupBy = "group";
    return this.insert(file, parentPointer, index, [node], tr("Create a collection"));
  }

  // ------------------------------------------------------------ components (names, rooms)

  // Display names and room groups live in the web model (site.components).
  setComponents(ids, values) {
    const site = this.env.workspace.files.get(SITE);
    const operations = [];
    if (!site.components) operations.push({ file: SITE, op: "add", path: "/components", value: {} });
    for (const id of ids) {
      const current = site.components?.[id];
      const next = { ...(current ?? {}) };
      for (const [key, value] of Object.entries(values)) {
        if (value === null || value === "") delete next[key];
        else next[key] = value;
      }
      const path = join("/components", id);
      if (!Object.keys(next).length) {
        if (current) operations.push({ file: SITE, op: "remove", path });
      } else operations.push({ file: SITE, op: current ? "replace" : "add", path, value: next });
    }
    return { label: ids.length > 1 ? tr("Edit {0} component|Edit {0} components", ids.length) : tr("Edit the component"), operations };
  }

  // ------------------------------------------------------------ pages

  addPage({ id, title, template }) {
    const { workspace, index } = this.env;
    const site = workspace.files.get(SITE);
    if (index.page(id)) throw new Error(tr("The page “{0}” already exists.", id));
    if (!/^[a-z][a-z0-9-]*$/.test(id)) throw new Error(tr("A page ID may contain lowercase letters, digits and hyphens."));
    const path = "pages/" + id + ".json";
    if (workspace.files.has(path)) throw new Error(tr("The file {0} already exists.", path));
    let page;
    if (template && index.page(template)) {
      page = clone(index.page(template).page);
      Object.assign(page, { id, title });
      delete page.parent;
    } else {
      page = { id, title, description: "", body: { type: "column", children: [] } };
    }
    return {
      label: tr("Add page {0}", title),
      operations: [
        { file: path, op: "create", value: page },
        { file: SITE, op: "add", path: "/pages/-", value: path },
        { file: SITE, op: "add", path: "/navigation/-", value: { page: id, label: title, icon: "overview" } }
      ],
      page: id
    };
  }

  // Changing a page id updates every reference across files in one step.
  renamePage(oldId, newId) {
    const { index } = this.env;
    if (oldId === newId) return null;
    if (!/^[a-z][a-z0-9-]*$/.test(newId)) throw new Error(tr("A page ID may contain lowercase letters, digits and hyphens."));
    if (index.page(newId)) throw new Error(tr("The page “{0}” already exists.", newId));
    const page = index.page(oldId);
    const operations = [{ file: page.path, op: "replace", path: "/id", value: newId }];
    for (const reference of index.pageReferences(oldId)) operations.push({ file: reference.file, op: "replace", path: reference.pointer, value: newId });
    return { label: tr("Rename the page"), operations, page: newId, references: operations.length - 1 };
  }

  deletePage(id) {
    const { index } = this.env;
    const page = index.page(id);
    const references = index.pageReferences(id).filter(ref => !(ref.file === SITE && ref.pointer.startsWith("/navigation/")));
    if (references.length) throw new Error(tr("{0} place refers to the page (home page, link or action). Change it first.|{0} places refer to the page (home page, links or actions). Change them first.", references.length));
    const site = index.site;
    const operations = [];
    site.navigation.map((item, i) => [item, i]).filter(([item]) => item.page === id).reverse()
      .forEach(([, i]) => operations.push({ file: SITE, op: "remove", path: join("/navigation", i) }));
    operations.push({ file: SITE, op: "remove", path: join("/pages", site.pages.indexOf(page.path)) });
    operations.push({ file: page.path, op: "delete" });
    return { label: tr("Delete the page"), operations };
  }

  movePage(id, direction) {
    const site = this.env.index.site;
    const operations = [];
    const pageIndex = site.pages.indexOf(this.env.index.page(id).path);
    const to = pageIndex + direction;
    if (to >= 0 && to < site.pages.length) operations.push({ file: SITE, op: "move", from: join("/pages", pageIndex), path: join("/pages", to) });
    const nav = site.navigation.findIndex(item => item.page === id);
    if (nav >= 0 && nav + direction >= 0 && nav + direction < site.navigation.length) {
      operations.push({ file: SITE, op: "move", from: join("/navigation", nav), path: join("/navigation", nav + direction) });
    }
    return { label: tr("Change the page order"), operations };
  }

  // ------------------------------------------------------------ widgets

  // Turn a selected group into a library widget. Constant components become
  // typed inputs, writes to page state become widget events; the selection
  // is replaced by one instance with the original bindings.
  extractWidget(target, libraryPath, name) {
    const { workspace, catalog, index } = this.env;
    const library = index.libraries.find(item => item.path === libraryPath);
    if (!library) throw new Error(tr("The library is not in the project."));
    const file = widgetFile(libraryPath, name);
    if (!WIDGET_NAME.test(name)) throw new Error(tr("A widget name must start with a lowercase letter and contain only letters and digits."));
    if (workspace.files.has(file) || index.widgets.has(library.namespace + "." + name)) throw new Error(tr("The widget {0}.{1} already exists.", library.namespace, name));
    const node = get(workspace.files.get(target.file), target.pointer);
    if (JSON.stringify(node).includes('"ref":"state"')) {
      throw new Error(tr("The selection reads the page state. A widget must not depend on the state of a particular page; pass the value through an input or select a smaller part."));
    }
    // On a canvas the position belongs to the instance, not to the widget:
    // a placed element keeps it and holds the instance.
    let content = node;
    let place = null;
    if (node.type === "place") {
      ({ child: content, ...place } = node);
    } else if (this.env.contracts.get(node.type)?.placement === "canvas") {
      place = { type: "place", ...(node.id ? { id: node.id } : {}) };
      content = {};
      for (const [key, value] of Object.entries(node)) {
        if (POSITION.includes(key)) place[key] = value;
        else if (key !== "id") content[key] = value;
      }
    }
    const ids = [...constantDevices(content, id => Boolean(catalog.device(id)))];
    const inputs = {};
    const instanceInputs = {};
    const names = new Map();
    ids.forEach((id, i) => {
      const key = i === 0 ? "device" : "device" + (i + 1);
      names.set(id, key);
      inputs[key] = { type: "component", profile: catalog.device(id).profile };
      instanceInputs[key] = id;
    });
    const events = {};
    const handlers = {};
    let body = clone(content);
    delete body.id;
    body = generalize(body, names, events, handlers);
    const qualified = library.namespace + "." + name;
    const definition = { title: name, representation: content.type === "marker" ? "marker" : "card", inputs, ...(Object.keys(events).length ? { events } : {}), body };
    const instance = { type: "widget", id: (place ? content.id : node.id) ?? this.newId(target.file, name), widget: qualified, inputs: instanceInputs, ...(Object.keys(handlers).length ? { on: handlers } : {}) };
    return {
      label: tr("Create widget {0}", qualified),
      operations: [
        { file, op: "create", value: definition },
        { file: target.file, op: "replace", path: target.pointer, value: place ? { ...place, child: instance } : instance }
      ],
      select: [target],
      widget: qualified
    };
  }

  addWidgetInput(file, key, input) {
    return { label: tr("Add an input"), operations: [{ file, op: "add", path: join("/inputs", key), value: input }] };
  }

  // Renaming a widget renames its file (<name>.json) and rewrites every
  // reference in pages and other widgets, all in one undoable step.
  renameWidget(qualified, name) {
    const { workspace, index } = this.env;
    const widget = index.widgets.get(qualified);
    if (!widget) throw new Error(tr("The widget {0} does not exist.", qualified));
    if (name === widget.name) return null;
    const next = widget.library.namespace + "." + name;
    const file = widgetFile(widget.library.path, name);
    if (!WIDGET_NAME.test(name)) throw new Error(tr("A widget name must start with a lowercase letter and contain only letters and digits."));
    // Windows file names ignore case: lightrow.json would overwrite lightRow.json.
    if (index.widgets.has(next) || [...workspace.files.keys()].some(path => path.toLowerCase() === file.toLowerCase() && path !== widget.path)) throw new Error(tr("The widget {0} already exists.", next));
    const definition = clone(workspace.files.get(widget.path));
    if (definition.title === widget.name) definition.title = name;
    const references = index.widgetReferences(qualified);
    const operations = [{ file: widget.path, op: "delete" }, { file, op: "create", value: definition }];
    // References inside the renamed widget itself now live in the new file.
    for (const reference of references) operations.push({ file: reference.file === widget.path ? file : reference.file, op: "replace", path: reference.pointer, value: next });
    return { label: tr("Rename widget {0} to {1}", qualified, next), operations, widget: next, references: references.length };
  }

  // Deleting removes the file; refused while anything still uses the widget.
  deleteWidget(qualified) {
    const { index } = this.env;
    const widget = index.widgets.get(qualified);
    if (!widget) throw new Error(tr("The widget {0} does not exist.", qualified));
    const references = index.widgetReferences(qualified).filter(reference => reference.file !== widget.path);
    if (references.length) {
      const where = [...new Set(references.map(reference => reference.kind === "page" ? tr("page {0}", reference.owner.title) : tr("widget {0}", reference.owner.qualified)))];
      throw new Error(tr("{0} place uses the widget {1} ({2}). Delete or replace the instance first.|{0} places use the widget {1} ({2}). Delete or replace the instances first.", references.length, qualified, where.join(", ")));
    }
    return { label: tr("Delete widget {0}", qualified), operations: [{ file: widget.path, op: "delete" }] };
  }

  // A new widget is a new file in the library folder.
  createWidget(libraryPath, name, definition) {
    const { workspace, index } = this.env;
    const namespace = libraryNamespace(libraryPath);
    const file = widgetFile(libraryPath, name);
    if (!WIDGET_NAME.test(name)) throw new Error(tr("A widget name must start with a lowercase letter and contain only letters and digits."));
    if (workspace.files.has(file) || index.widgets.has(namespace + "." + name)) throw new Error(tr("The widget {0}.{1} already exists.", namespace, name));
    return { label: tr("New widget {0}.{1}", namespace, name), operations: [{ file, op: "create", value: definition }], widget: namespace + "." + name };
  }
}

const POSITION = ["x", "y", "w", "h", "z", "rotate", "anchor"];

function generalize(value, names, events, handlers) {
  if (Array.isArray(value)) return value.map(item => generalize(item, names, events, handlers));
  if (value === null || typeof value !== "object") return value;
  if (value.kind === "select") {
    const event = "select";
    const id = typeof value.value === "string" && names.has(value.value) ? value.value : null;
    events[event] = { type: "component" };
    handlers[event] = { kind: "select", key: value.key, value: { ref: "event" } };
    return { kind: "emit", event, value: id ? { ref: "input", key: names.get(id) } : generalize(value.value, names, events, handlers) };
  }
  const out = {};
  for (const [key, item] of Object.entries(value)) {
    if (key === "device" && typeof item === "string" && names.has(item)) out[key] = { ref: "input", key: names.get(item) };
    else if (value.type === "widget" && key === "inputs") {
      out.inputs = Object.fromEntries(Object.entries(item).map(([name, input]) => [name, typeof input === "string" && names.has(input) ? { ref: "input", key: names.get(input) } : input]));
    } else out[key] = generalize(item, names, events, handlers);
  }
  return out;
}

function replaceDevice(value, from, to, fromName, toName) {
  if (Array.isArray(value)) return value.map(item => replaceDevice(item, from, to, fromName, toName));
  if (value === from) return to;
  if (typeof value === "string" && fromName && value.includes(fromName) && toName) return value.replace(fromName, toName);
  if (value === null || typeof value !== "object") return value;
  return Object.fromEntries(Object.entries(value).map(([key, item]) => [key, replaceDevice(item, from, to, fromName, toName)]));
}

// Bounding box of a placed node in canvas units (markers are centred).
export function box(node) {
  const w = node.w ?? 36, h = node.h ?? 36;
  const centred = node.type === "marker" || (node.anchor ?? "center") === "center";
  const left = centred ? node.x - w / 2 : node.x;
  const top = centred ? node.y - h / 2 : node.y;
  return { x: node.x, y: node.y, left, top, right: left + w, bottom: top + h, cx: left + w / 2, cy: top + h / 2 };
}

function arrange(nodes, x, y, width, height, x0 = 0, y0 = 0) {
  const columns = Math.min(8, Math.ceil(Math.sqrt(nodes.length)));
  const rows = Math.ceil(nodes.length / columns);
  const step = 48;
  nodes.forEach((node, i) => {
    const column = i % columns, row = Math.floor(i / columns);
    const extraW = node.type === "place" ? node.w / 2 : 0;
    node.x = Math.round(Math.min(x0 + width - 20 - extraW, Math.max(x0 + 20 + extraW, x + (column - (columns - 1) / 2) * step)));
    node.y = Math.round(Math.min(y0 + height - 20, Math.max(y0 + 20, y + (row - (rows - 1) / 2) * step)));
  });
}

function compareIndexPaths(a, b) {
  const pa = a.split("/"), pb = b.split("/");
  for (let i = 0; i < Math.min(pa.length, pb.length); i++) {
    if (pa[i] === pb[i]) continue;
    const na = Number(pa[i]), nb = Number(pb[i]);
    if (!Number.isNaN(na) && !Number.isNaN(nb)) return na - nb;
    return pa[i] < pb[i] ? -1 : 1;
  }
  return pa.length - pb.length;
}

// Deep copy of all files for computing pointers ahead of a transaction.
function scratchFiles(files) {
  return new Map([...files].map(([path, value]) => [path, clone(value)]));
}

export function findPointer(root, target, pointer = "") {
  if (root === target) return pointer;
  if (root === null || typeof root !== "object") return null;
  for (const [key, value] of Array.isArray(root) ? root.entries() : Object.entries(root)) {
    const found = findPointer(value, target, join(pointer, key));
    if (found !== null) return found;
  }
  return null;
}

// Pointers of newly inserted objects once the operations are applied.
function selectionAfter(files, operations, inserted) {
  const scratch = scratchFiles(files);
  applyAll(scratch, operations);
  return inserted.map(({ file, node }) => ({ file, pointer: findPointer(scratch.get(file), node) }));
}

export { actionsOf };
