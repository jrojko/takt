// Structural validation (the JSON Schema subset the model uses) and semantic
// validation against the catalog and widget contracts. Diagnostics carry
// the file and JSON Pointer so the UI can jump to the node or source line.

import { join } from "./json.js";
import { SITE, walk } from "./project.js";
import { WIDGET_NAME } from "./libraries.js";
import { check, typeOf } from "./bindings.js";
import { profileAccepts } from "./catalog.js";
import { tr } from "../i18n.js";

export function validateProject(index, contracts, catalog) {
  const out = [];
  const site = index.site;
  if (!site) return [{ severity: "error", code: "site", message: tr("The web manifest site.json is missing."), file: SITE, pointer: "" }];
  structural(site, contracts.schema.$defs.site, "", SITE, contracts, out);
  for (const { path, page } of index.pages) structural(page, contracts.schema.$defs.page, "", path, contracts, out);
  for (const library of index.libraries) {
    if (library.info) structural(library.info, contracts.schema.$defs.libraryInfo, "", library.path + "/library.json", contracts, out);
    for (const widget of library.widgets) {
      if (!WIDGET_NAME.test(widget.name)) out.push(diag("error", "widget-name", tr("The name of the widget file “{0}” must start with a lowercase letter and contain only letters and digits.", widget.name), widget.path, ""));
      structural(widget.definition, contracts.schema.$defs.widget, "", widget.path, contracts, out);
    }
  }
  for (const path of site.pages ?? []) {
    if (!index.files.has(path)) out.push(diag("error", "missing-file", tr("The page {0} in the manifest does not exist.", path), SITE, join("/pages", site.pages.indexOf(path))));
  }
  for (const library of index.libraries) {
    if (library.present) continue;
    const path = library.path;
    const shared = /^shared:(.+)$/.exec(path);
    out.push(diag("error", "missing-library", shared ?
      tr("The shared widget library “{0}” is not in the library folder. Choose the folder with the library (File → Information → Change…) or copy it there.", shared[1]) :
      tr("The widget library folder {0} does not exist in the project or is empty.", path), SITE, join("/libraries", site.libraries.indexOf(path))));
  }
  semanticSite(index, out);
  for (const root of index.roots()) semanticTree(root, index, contracts, catalog, out);
  return out;
}

function diag(severity, code, message, file, pointer, property) {
  return { severity, code, message, file, pointer, property };
}

// ---------------------------------------------------------------- structure

function structural(value, schema, pointer, file, contracts, out) {
  const errors = [];
  validateValue(value, schema, pointer, contracts, errors);
  for (const error of errors) out.push(diag("error", "schema", error.message, file, error.pointer));
}

function typeMatches(value, type) {
  if (Array.isArray(type)) return type.some(item => typeMatches(value, item));
  switch (type) {
    case "object": return value !== null && typeof value === "object" && !Array.isArray(value);
    case "array": return Array.isArray(value);
    case "integer": return Number.isInteger(value);
    case "null": return value === null;
    default: return typeof value === type;
  }
}

const typeNames = { object: tr("object"), array: tr("array"), string: "text", number: tr("number"), integer: tr("integer"), boolean: tr("boolean"), null: "null" };

function validateValue(value, raw, pointer, contracts, errors) {
  const schema = contracts.resolve(raw);
  if (schema.oneOf) return validateOneOf(value, schema.oneOf, pointer, contracts, errors);
  if (schema.const !== undefined && value !== schema.const) errors.push({ pointer, message: tr("Value {0} expected.", JSON.stringify(schema.const)) });
  if (schema.enum && !schema.enum.includes(value)) errors.push({ pointer, message: tr("The value {0} is not allowed ({1}).", JSON.stringify(value), schema.enum.join(", ")) });
  if (schema.type && !typeMatches(value, schema.type)) {
    errors.push({ pointer, message: tr("Type {0} expected.", [].concat(schema.type).map(t => typeNames[t] ?? t).join(tr(" or "))) });
    return;
  }
  if (typeof value === "string") {
    if (schema.minLength && value.length < schema.minLength) errors.push({ pointer, message: tr("The value must not be empty.") });
    if (schema.pattern && !new RegExp(schema.pattern, "u").test(value)) errors.push({ pointer, message: tr("The value {0} does not match the pattern {1}.", JSON.stringify(value), schema.pattern) });
  }
  if (typeof value === "number") {
    if (schema.minimum !== undefined && value < schema.minimum) errors.push({ pointer, message: tr("The minimum is {0}.", schema.minimum) });
    if (schema.maximum !== undefined && value > schema.maximum) errors.push({ pointer, message: tr("The maximum is {0}.", schema.maximum) });
    if (schema.exclusiveMinimum !== undefined && value <= schema.exclusiveMinimum) errors.push({ pointer, message: tr("The value must be greater than {0}.", schema.exclusiveMinimum) });
  }
  if (Array.isArray(value)) {
    if (schema.minItems && value.length < schema.minItems) errors.push({ pointer, message: tr("The array must have at least {0} item.|The array must have at least {0} items.", schema.minItems) });
    if (schema.uniqueItems && new Set(value.map(item => JSON.stringify(item))).size !== value.length) errors.push({ pointer, message: tr("The items of the array must not repeat.") });
    if (schema.items) value.forEach((item, i) => validateValue(item, schema.items, join(pointer, i), contracts, errors));
  }
  if (typeMatches(value, "object")) {
    for (const key of schema.required ?? []) {
      if (!Object.hasOwn(value, key)) errors.push({ pointer, message: tr("The required property “{0}” is missing.", key) });
    }
    for (const [key, item] of Object.entries(value)) {
      if (schema.propertyNames?.pattern && !new RegExp(schema.propertyNames.pattern, "u").test(key)) errors.push({ pointer: join(pointer, key), message: tr("The key {0} does not match the pattern {1}.", JSON.stringify(key), schema.propertyNames.pattern) });
      const property = schema.properties?.[key];
      if (property) validateValue(item, property, join(pointer, key), contracts, errors);
      else if (schema.additionalProperties === false) errors.push({ pointer: join(pointer, key), message: tr("The property “{0}” is not allowed.", key) });
      else if (schema.additionalProperties && typeof schema.additionalProperties === "object") validateValue(item, schema.additionalProperties, join(pointer, key), contracts, errors);
    }
  }
}

const discriminators = ["type", "ref", "kind"];

// A branch whose discriminator differs from the value cannot match. It must
// be skipped before its children are checked: trying every branch at every
// level makes the time grow exponentially with the depth of the page.
function excluded(value, branch) {
  return discriminators.some(key => {
    const expected = branch.properties?.[key]?.const;
    return expected !== undefined && Object.hasOwn(value, key) && value[key] !== expected;
  });
}

function validateOneOf(value, branches, pointer, contracts, errors) {
  const resolved = branches.map(branch => contracts.resolve(branch));
  const object = typeMatches(value, "object");
  const results = resolved.map(branch => {
    if (object && excluded(value, branch)) return null;
    const branchErrors = [];
    validateValue(value, branch, pointer, contracts, branchErrors);
    return branchErrors;
  });
  const passing = results.filter(result => result && !result.length).length;
  if (passing === 1) return;
  if (passing > 1) {
    errors.push({ pointer, message: tr("The value matches more than one variant.") });
    return;
  }
  // Report the errors of the branch selected by its discriminator.
  if (object) {
    for (const key of discriminators) {
      const index = resolved.findIndex(branch => branch.properties?.[key]?.const !== undefined && branch.properties[key].const === value[key]);
      if (index >= 0) {
        if (results[index]) errors.push(...results[index]);
        else validateValue(value, resolved[index], pointer, contracts, errors);
        return;
      }
      if (resolved.some(branch => branch.properties?.[key]?.const !== undefined) && Object.hasOwn(value, key)) {
        errors.push({ pointer: join(pointer, key), message: tr("Unknown kind “{0}”.", value[key]) });
        return;
      }
    }
  }
  errors.push({ pointer, message: tr("The value matches no allowed variant.") });
}

// ----------------------------------------------------------------- semantics

function semanticSite(index, out) {
  const site = index.site;
  const ids = new Map();
  for (const { id, path } of index.pages) {
    if (ids.has(id)) out.push(diag("error", "duplicate-page", tr("The project has two pages with the ID “{0}”.", id), path, "/id"));
    ids.set(id, path);
  }
  if (!ids.has(site.defaultPage)) out.push(diag("error", "default-page", tr("The home page “{0}” does not exist.", site.defaultPage), SITE, "/defaultPage"));
  site.navigation?.forEach((item, i) => {
    if (!ids.has(item.page)) out.push(diag("error", "navigation", tr("The navigation refers to the page “{0}”, which does not exist.", item.page), SITE, join("/navigation", i, "page")));
  });
  for (const { path, page } of index.pages) {
    if (page.parent === undefined) continue;
    if (!ids.has(page.parent)) {
      out.push(diag("error", "parent", tr("The parent page “{0}” does not exist.", page.parent), path, "/parent"));
      continue;
    }
    const seen = new Set([page.id]);
    let current = index.page(page.parent)?.page;
    while (current) {
      if (seen.has(current.id)) {
        out.push(diag("error", "parent-cycle", tr("The page hierarchy contains a cycle."), path, "/parent"));
        break;
      }
      seen.add(current.id);
      current = current.parent ? index.page(current.parent)?.page : null;
    }
  }
  const namespaces = new Set();
  for (const { path, namespace } of index.libraries) {
    if (namespaces.has(namespace)) out.push(diag("error", "namespace", tr("The namespace “{0}” (name of the library folder) is used twice.", namespace), SITE, join("/libraries", site.libraries.indexOf(path))));
    namespaces.add(namespace);
  }
}

function semanticTree(root, index, contracts, catalog, out) {
  const ids = new Map();
  const site = index.site;
  for (const { node, pointer, parent } of walk(root.value, root.pointer)) {
    const contract = contracts.get(node.type);
    if (!contract) continue;
    if (node.id) {
      if (ids.has(node.id)) out.push(diag("error", "duplicate-id", tr("The node ID “{0}” repeats in the file.", node.id), root.file, join(pointer, "id")));
      ids.set(node.id, pointer);
    }
    const scope = index.scope(root.file, pointer);
    const report = (severity, code, message, property) => out.push(diag(severity, code, message, root.file, property ? join(pointer, property) : pointer, property));
    if (parent && !contracts.accepts(parent, node) && contracts.get(parent.type)?.layout === "canvas") {
      report("error", "placement", tr("Only placed elements can be used on a free canvas."));
    }
    // A marker without a position may also fill a placed element or be the
    // body of a widget that a placed element puts on the canvas.
    const filling = node.type === "marker" && node.x === undefined && (parent?.type === "place" || (!parent && root.kind === "widget"));
    if (contract.placement === "canvas" && !filling && (!parent || contracts.get(parent.type)?.layout !== "canvas")) {
      report("error", "placement", tr("{0} can only be used on a free canvas.", contract.title));
    }
    for (const property of contract.properties) {
      if (!Object.hasOwn(node, property.name)) continue;
      const value = node[property.name];
      if (property.editor === "binding") {
        const expected = contracts.valueType(node, property.name);
        const problem = check(value, expected, scope, catalog);
        if (problem) report("error", "binding", property.title + ": " + problem, property.name);
      } else if (property.editor === "action") {
        checkAction(value, node, property, scope, index, contracts, catalog, report);
      }
    }
    switch (node.type) {
      case "link":
        if (!index.page(node.page)) report("error", "page", tr("Link to the page “{0}”, which does not exist.", node.page), "page");
        break;
      case "image":
        if (!Object.hasOwn(site.assets ?? {}, node.asset)) report("error", "asset", tr("The asset “{0}” is not in the manifest.", node.asset), "asset");
        break;
      case "widget":
        checkWidget(node, scope, index, contracts, catalog, report);
        break;
      case "detail":
        for (const [key, name] of Object.entries(node.variants ?? {})) {
          const widget = index.widgets.get(name);
          const { profile, problem } = variantProfile(key, catalog);
          if (!widget) report("error", "widget", missingShared(index, name) ? tr("The widget “{0}” for the variant {1} is from the shared library “{2}”, which is missing.", name, key, name.split(".")[0]) : tr("Unknown widget “{0}” for the variant {1}.", name, key), "variants");
          else if (problem) report("warning", "variant", problem, "variants");
          else if (profile && !profileAccepts(widget.definition.inputs?.device?.profile, profile)) report("error", "variant", tr("The widget {0} does not accept the profile {1} (variant {2}).", name, profile, key), "variants");
        }
        break;
      case "canvas": {
        if (!Object.hasOwn(site.assets ?? {}, node.asset)) report("error", "asset", tr("The asset “{0}” is not in the manifest.", node.asset), "asset");
        // Placed items should stay on the canvas, which may start left of
        // or above the background image (originX, originY).
        const x0 = node.originX ?? 0, y0 = node.originY ?? 0;
        (node.children ?? []).forEach((child, i) => {
          if (typeof child.x !== "number" || typeof child.y !== "number") return;
          if (child.x < x0 || child.y < y0 || child.x > x0 + node.width || child.y > y0 + node.height) {
            out.push(diag("warning", "outside", tr("The element is outside the free canvas ({0} … {1}, {2} … {3}).", x0, x0 + node.width, y0, y0 + node.height), root.file, join(pointer, "children", i, "x"), "x"));
          }
        });
        break;
      }
      case "repeat": case "table":
        if (node.query?.profile && !catalog.profile(node.query.profile)) report("error", "profile", tr("The profile “{0}” is not in the catalog.", node.query.profile), "query");
        else if (!catalog.query(node.query).length) report("warning", "empty", tr("The collection is empty in the current catalog."), "query");
        break;
      case "marker": {
        // On a canvas the marker has its own position; elsewhere (inside a
        // placed element or a widget) the placed element decides it.
        if (parent?.type === "canvas" && (node.x === undefined || node.y === undefined)) report("error", "position", tr("A marker on a canvas needs the position X and Y."), node.x === undefined ? "x" : "y");
        if (parent?.type !== "canvas" && ["x", "y", "w", "h", "z"].some(key => node[key] !== undefined)) report("warning", "position", tr("The position of a marker outside a canvas is not used; the placed element determines it."), "x");
        const value = typeOf(node.value?.device ?? null, scope, catalog);
        const expected = { light: ["light", "takt.light"], blind: ["cover", "takt.cover"] }[node.kind];
        if (value.profile && expected && !expected.includes(value.profile)) report("warning", "marker-kind", tr("The kind of the marker does not match the profile {0}.", value.profile), "kind");
        break;
      }
      case "search":
        if (!scope.state[node.state]) report("error", "state", tr("The state “{0}” is not declared.", node.state), "state");
        break;
    }
  }
}

// Profile a detail variant key selects: "<profile>", "<profile>#<class>" or
// "@<declaration path>" (all components under the path must share one).
export function variantProfile(key, catalog) {
  if (key.startsWith("@")) {
    if (catalog.empty) return { profile: null };
    const devices = catalog.query({ path: key.slice(1) });
    const profiles = new Set(devices.map(device => device.profile));
    if (!devices.length) return { profile: null, problem: tr("Variant {0}: the catalog has no component with this path.", key) };
    if (profiles.size > 1) return { profile: null, problem: tr("Variant {0}: the components under the path have different profiles ({1}).", key, [...profiles].join(", ")) };
    return { profile: [...profiles][0] };
  }
  const [profile, deviceClass] = key.split("#");
  if (deviceClass && !catalog.empty && !catalog.query({ profile }).some(device => device.deviceClass === deviceClass)) {
    return { profile: key, problem: tr("Variant {0}: the catalog has no {1} of class {2}.", key, profile, deviceClass) };
  }
  return { profile: key };
}

// The widget belongs to a shared library the web lists but does not have.
function missingShared(index, qualified) {
  const path = "shared:" + String(qualified).split(".")[0];
  return index.libraries.some(library => library.path === path && !library.present);
}

function checkWidget(node, scope, index, contracts, catalog, report) {
  const widget = index.widgets.get(node.widget);
  if (!widget) {
    const namespace = String(node.widget).split(".")[0];
    report("error", "widget", missingShared(index, node.widget) ? tr("The widget “{0}” is from the shared library “{1}”, which is missing.", node.widget, namespace) : tr("Unknown widget “{0}”.", node.widget), "widget");
    return;
  }
  if (scope.widget?.qualified === node.widget) report("error", "widget-cycle", tr("A widget cannot contain itself."), "widget");
  const contract = widget.definition.inputs ?? {};
  for (const key of Object.keys(contract)) {
    if (!Object.hasOwn(node.inputs ?? {}, key)) report("error", "input-missing", tr("The input “{0}” of the widget {1} is missing.", key, node.widget), "inputs");
  }
  for (const [key, expr] of Object.entries(node.inputs ?? {})) {
    const input = contract[key];
    if (!input) {
      report("error", "input-extra", tr("The widget {0} has no input “{1}”.", node.widget, key), "inputs");
      continue;
    }
    const actual = typeOf(expr, scope, catalog);
    if (actual.error) report("error", "binding", tr("Input {0}: {1}", key, actual.error), "inputs");
    else if (actual.type !== "any" && actual.type !== input.type) report("error", "binding", tr("The input {0} expects {1}.", key, input.type), "inputs");
    else if (input.profile && actual.profile && !profileAccepts(input.profile, actual.profile, actual.device?.deviceClass)) report("error", "binding", tr("The input {0} requires the profile {1}, the source has {2}.", key, input.profile, actual.profile), "inputs");
  }
  const events = widget.definition.events ?? {};
  for (const [name, handler] of Object.entries(node.on ?? {})) {
    if (!events[name]) {
      report("error", "event", tr("The widget {0} does not raise the event “{1}”.", node.widget, name), "on");
      continue;
    }
    checkAction(handler, node, { name: "on" }, { ...scope, eventType: events[name].type, eventProfile: events[name].profile }, index, contracts, catalog, report);
  }
}

function checkAction(action, node, property, scope, index, contracts, catalog, report) {
  const at = property.name;
  const eventScope = scope.eventType ? scope : { ...scope, eventType: node.type === "field" ? contracts.valueType(node, "value") : "any" };
  switch (action.kind) {
    case "navigate":
      if (!index.page(action.page)) report("error", "page", tr("The action goes to the page “{0}”, which does not exist.", action.page), at);
      break;
    case "select": {
      const state = scope.state[action.key];
      if (!state) report("error", "state", tr("The selection writes to the undeclared state “{0}”.", action.key), at);
      const problem = check(action.value, state?.type ?? "component", eventScope, catalog);
      if (problem) report("error", "binding", tr("Selected value: {0}", problem), at);
      break;
    }
    case "emit": {
      const declared = scope.widget?.definition.events?.[action.event];
      if (!scope.widget) report("error", "event", tr("An event can only be raised inside a widget."), at);
      else if (!declared) report("error", "event", tr("The widget does not declare the event “{0}”.", action.event), at);
      else {
        const problem = check(action.value, declared.type, eventScope, catalog);
        if (problem) report("error", "binding", tr("Event value: {0}", problem), at);
      }
      break;
    }
    case "write": {
      const device = typeOf(action.device, eventScope, catalog);
      if (device.error || device.type !== "component") {
        report("error", "action", tr("Write: {0}", device.error ?? tr("the target is not a component.")), at);
        break;
      }
      const contract = device.device ?? catalog.profile(device.profile);
      if (!contract) break;
      const target = contract.properties[action.property];
      if (!target) report("error", "action", tr("Profile {0} has no property “{1}”.", device.profile, action.property), at);
      else if (!target.writable) report("error", "action", tr("The property “{0}” is read-only.", action.property), at);
      else {
        const problem = check(action.value, target.type, eventScope, catalog);
        if (problem) report("error", "binding", tr("Written value: {0}", problem), at);
      }
      break;
    }
    case "command": {
      const device = typeOf(action.device, eventScope, catalog);
      if (device.error || device.type !== "component") {
        report("error", "action", tr("Command: {0}", device.error ?? tr("the target is not a component.")), at);
        break;
      }
      const contract = device.device ?? catalog.profile(device.profile);
      if (!contract) break;
      const signature = contract.commands[action.command];
      if (!signature) {
        report("error", "action", tr("Profile {0} has no command “{1}”.", device.profile, action.command), at);
        break;
      }
      for (const name of Object.keys(signature)) {
        if (!Object.hasOwn(action.args ?? {}, name)) report("error", "action", tr("The command {0} requires the parameter “{1}”.", action.command, name), at);
      }
      for (const [name, value] of Object.entries(action.args ?? {})) {
        if (!signature[name]) report("error", "action", tr("The command {0} has no parameter “{1}”.", action.command, name), at);
        else {
          const problem = check(value, signature[name], eventScope, catalog);
          if (problem) report("error", "binding", tr("Parameter {0}: {1}", name, problem), at);
        }
      }
      break;
    }
  }
}
