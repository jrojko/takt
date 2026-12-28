import { tr } from "./i18n.js";

export async function loadProject(base, sharedBase) {
  return assembleProject(path => readJson(path, base, sharedBase), base);
}

export async function assembleProject(read, base) {
  const site = await read("site.json");
  if (site.schemaVersion !== 1) throw new Error(tr("Unsupported version of the web model."));
  const pageFiles = await Promise.all(site.pages.map(read));
  const pages = new Map(pageFiles.map(page => [page.id, page]));
  if (pages.size !== pageFiles.length) throw new Error(tr("Duplicate page."));
  if (!pages.has(site.defaultPage)) throw new Error(tr("The home page does not exist."));
  for (const item of site.navigation) {
    if (!pages.has(item.page)) throw new Error(tr("Invalid navigation {0}", item.page));
  }
  const widgets = await loadWidgets(site.libraries, pageFiles, read);
  return { site, pages, widgets, base };
}

// A library is a folder named after its namespace, one file per widget:
// "dum.lightRow" lives in <library>/lightRow.json. Only widgets the pages
// use, directly or inside other widgets, are loaded; no file list needed.
export function libraryNamespace(path) {
  return path.startsWith("shared:") ? path.slice(7) : path.split("/").at(-1);
}

async function loadWidgets(libraryPaths, roots, read) {
  const libraries = new Map();
  for (const path of libraryPaths) {
    const namespace = libraryNamespace(path);
    if (libraries.has(namespace)) throw new Error(tr("Duplicate library namespace {0}", namespace));
    libraries.set(namespace, path);
  }
  const widgets = new Map();
  const pending = new Map();
  const visit = value => {
    for (const name of widgetReferences(value)) {
      if (widgets.has(name) || pending.has(name)) continue;
      const [namespace, widget, extra] = name.split(".");
      if (!libraries.has(namespace) || !/^[a-z][A-Za-z0-9]*$/.test(widget ?? "") || extra !== undefined) continue;
      pending.set(name, read(libraries.get(namespace) + "/" + widget + ".json").then(definition => {
        widgets.set(name, definition);
        visit(definition.body);
      }));
    }
  };
  roots.forEach(visit);
  // Nested widgets add more pending reads while earlier ones settle.
  for (let done = 0; done < pending.size; done = pending.size) await Promise.all([...pending.values()]);
  return widgets;
}

// Widget names referenced in a model subtree: instances and detail variants.
function widgetReferences(value, found = new Set()) {
  if (Array.isArray(value)) value.forEach(item => widgetReferences(item, found));
  else if (value && typeof value === "object") {
    if (value.type === "widget" && typeof value.widget === "string") found.add(value.widget);
    if (value.type === "detail" && value.variants) Object.values(value.variants).forEach(name => found.add(name));
    Object.values(value).forEach(item => widgetReferences(item, found));
  }
  return found;
}

// "shared:<namespace>/<file>" is a file of the widget library shared by all
// projects; other paths are relative to the web project.
async function readJson(path, base, sharedBase) {
  const shared = /^shared:([a-z][a-z0-9-]*)\/([A-Za-z0-9_-]+\.json)$/.exec(path);
  if (shared && !sharedBase) throw new Error(tr("The shared library {0} is not available.", shared[1]));
  const response = await fetch(shared ? new URL(shared[1] + "/" + shared[2], sharedBase) : localFile(path, base));
  if (!response.ok) throw new Error(tr("Cannot load {0} (HTTP {1}).", path, response.status));
  return response.json();
}

export function localFile(path, base = import.meta.url) {
  if (typeof path !== "string" || !path.split("/").every(part =>
    /^[\w.-]+$/.test(part) && part !== "." && part !== "..")) {
    throw new Error(tr("Invalid path to a local file."));
  }
  return new URL(path, base);
}

export function initialState(declarations = {}) {
  return Object.fromEntries(Object.entries(declarations).map(([key, declaration]) => [key, declaration.initial]));
}

export function evaluate(expr, context, provider) {
  if (!expr || typeof expr !== "object") return expr;
  switch (expr.ref) {
    case "item":
      if (context.item && Object.hasOwn(context.item, expr.key)) return context.item[expr.key];
      throw new Error(tr("Invalid item key {0}", expr.key));
    case "state":
      if (Object.hasOwn(context.local, expr.key)) return context.local[expr.key];
      if (Object.hasOwn(context.global, expr.key)) return context.global[expr.key];
      throw new Error(tr("Unknown state {0}", expr.key));
    case "input":
      if (context.inputs && Object.hasOwn(context.inputs, expr.key)) return context.inputs[expr.key];
      throw new Error(tr("Unknown input {0}", expr.key));
    case "event":
      return context.event;
    case "property": {
      // No component (nothing selected, or a sibling entity the device does
      // not have) reads as missing data, like a value the PLC did not send.
      const device = evaluate(expr.device, context, provider);
      return device === null || device === undefined || device === "" ? undefined : provider.read(device, expr.property);
    }
    case "entity":
      return siblingEntity(provider, evaluate(expr.device, context, provider), expr.key);
    case "map": {
      const value = evaluate(expr.value, context, provider);
      if (value === undefined || value === null) return Object.hasOwn(expr, "missing") ? expr.missing : expr.default;
      const key = String(value);
      return Object.hasOwn(expr.cases, key) ? expr.cases[key] : expr.default;
    }
    case "all": {
      // Logical AND; missing data makes the result missing unless a known
      // false already decides it.
      let missing = false;
      for (const part of expr.of) {
        const value = evaluate(part, context, provider);
        if (value === undefined || value === null) missing = true;
        else if (!value) return false;
      }
      return missing ? undefined : true;
    }
    case "count": {
      const devices = provider.query(expr.query);
      if (!expr.property) return devices.length;
      return devices.filter(device => Object.is(provider.read(device.id, expr.property), expr.equals)).length;
    }
    default:
      throw new Error(tr("Unknown binding type {0}", expr.ref));
  }
}

// Another entity of the same contract instance ("Regime" of a blind whose
// main entity is selected), or null when the instance has no such entity.
export function siblingEntity(provider, id, key) {
  const instance = provider.component(id)?.contract?.instanceId;
  if (instance === undefined) return null;
  const sibling = "contract:" + encodeURIComponent(instance) + ":" + key;
  return provider.component(sibling) ? sibling : null;
}

// Detail variant for a component: "@<path>" (longest matching declaration
// path, same rule as a collection query), "<profile>#<deviceClass>", then
// "<profile>".
export function detailVariant(variants, device) {
  let best = null;
  for (const [key, widget] of Object.entries(variants)) {
    if (!key.startsWith("@")) continue;
    const path = key.slice(1);
    if (pathMatches(device.path, path) && (!best || path.length > best.path.length)) best = { path, widget };
  }
  if (best) return best.widget;
  const deviceClass = device.deviceClass ?? device.contract?.deviceClass;
  return (deviceClass && variants[device.profile + "#" + deviceClass]) || variants[device.profile];
}

export function pathMatches(path, prefix) {
  return typeof path === "string" && (path === prefix || path.startsWith(prefix + "[") || path.startsWith(prefix + "."));
}

// A widget input profile "<profile>" accepts every component of the profile,
// "<profile>#<deviceClass>" only those of the device class.
export function profileAccepts(expected, profile, deviceClass) {
  const [base, wanted] = String(expected).split("#");
  const [actual, actualClass] = String(profile).split("#");
  return base === actual && (!wanted || (actualClass ?? deviceClass) === wanted);
}

export function bindWidget(widgetName, definition, inputs, provider) {
  if (!definition) throw new Error(tr("Unknown widget {0}", widgetName));
  for (const [key, contract] of Object.entries(definition.inputs)) {
    const value = inputs[key];
    const component = contract.type === "component" ? provider.component(value) : undefined;
    const valid = contract.type === "component" ?
      Boolean(component) && profileAccepts(contract.profile, component.profile, component.deviceClass ?? component.contract?.deviceClass) :
      typeof value === contract.type;
    if (!valid) throw new Error(tr("Incompatible input {0}.{1}", widgetName, key));
  }
  return definition.body;
}
