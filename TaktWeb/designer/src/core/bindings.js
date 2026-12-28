// Typed view of the existing binding model ({"ref": ...} objects). The
// binding editor, validation and the shorthand all work on this one model;
// there is no separate Designer representation of bindings.

import { itemFields } from "./catalog.js";
import { tr } from "../i18n.js";

export const sourceKinds = [
  { kind: "constant", title: tr("Constant") },
  { kind: "property", title: tr("Component property") },
  { kind: "input", title: tr("Widget input") },
  { kind: "item", title: tr("Collection item") },
  { kind: "state", title: tr("UI state") },
  { kind: "count", title: tr("Count in a collection") },
  { kind: "event", title: tr("Event value") },
  { kind: "entity", title: tr("Entity of the same device") },
  { kind: "map", title: tr("Value mapping") },
  { kind: "all", title: tr("All conditions") }
];

export function kindOf(expr) {
  if (expr === null || typeof expr !== "object") return "constant";
  return expr.ref;
}

// Resolve the static type of an expression at a scope. Returns
// { type, profile?, error? } where profile narrows component values.
export function typeOf(expr, scope, catalog) {
  switch (kindOf(expr)) {
    case "constant": {
      const device = catalog.device(expr);
      if (device) return { type: "component", profile: device.profile, constant: true, device };
      if (expr === null) return { type: "any" };
      return { type: typeof expr };
    }
    case "input": {
      const contract = scope.inputs?.[expr.key];
      if (!scope.inputs) return { type: "unknown", error: tr("An input can only be used inside a widget definition.") };
      if (!contract) return { type: "unknown", error: tr("The widget has no input “{0}”.", expr.key) };
      return { type: contract.type, profile: contract.profile };
    }
    case "item": {
      if (!scope.collection) return { type: "unknown", error: tr("An item can only be used in a collection template.") };
      const type = itemFields[expr.key];
      if (!type) return { type: "unknown", error: tr("A collection item has no field “{0}”.", expr.key) };
      return type === "component" ? { type, profile: scope.collection.profile } : { type };
    }
    case "state": {
      const declaration = scope.state?.[expr.key];
      if (!declaration) return { type: "unknown", error: tr("The state “{0}” is not declared on the page or in the web.", expr.key) };
      return { type: declaration.type };
    }
    case "event":
      return { type: scope.eventType ?? "any", profile: scope.eventProfile };
    case "count":
      return { type: "number" };
    case "entity": {
      // Another entity of the same contract instance as the component.
      const device = typeOf(expr.device, scope, catalog);
      if (device.type === "unknown") return device;
      if (device.type !== "component") return { type: "unknown", error: tr("The source of the entity is not a component.") };
      if (catalog.empty) return { type: "component", profile: null };
      if (!device.device && !device.profile) return { type: "component", profile: null };
      const siblings = catalog.siblings(device.device ? [device.device] : catalog.query({ profile: device.profile }), expr.key);
      if (!siblings.length) return { type: "unknown", error: tr("{0} has no entity “{1}”.", device.device ? tr("Component {0}", device.device.name) : tr("Profile {0}", device.profile), expr.key) };
      const profiles = new Set(siblings.map(sibling => sibling.profile));
      return { type: "component", profile: profiles.size === 1 ? siblings[0].profile : null, device: device.device ? siblings[0] : undefined };
    }
    case "map": {
      const value = typeOf(expr.value, scope, catalog);
      if (value.error) return value;
      const results = [...Object.values(expr.cases ?? {}), expr.default, expr.missing].filter(item => item !== undefined && item !== null);
      const types = new Set(results.map(item => typeof item));
      return { type: types.size === 1 ? [...types][0] : "any" };
    }
    case "all": {
      for (const part of expr.of ?? []) {
        const problem = check(part, "boolean", scope, catalog);
        if (problem) return { type: "unknown", error: tr("Condition: {0}", problem) };
      }
      return { type: "boolean" };
    }
    case "property": {
      if (typeof expr.device === "string" && !catalog.device(expr.device)) {
        // Without a catalog nothing can be checked; the missing catalog is reported once.
        return catalog.empty ? { type: "any" } : { type: "unknown", error: tr("The component “{0}” is not in the compiler's catalog.", expr.device) };
      }
      const device = typeOf(expr.device, scope, catalog);
      if (device.type === "unknown") return device;
      if (device.type !== "component") return { type: "unknown", error: tr("The source of the property is not a component.") };
      const contract = device.device ?? catalog.profile(device.profile);
      if (!contract) {
        // A component from UI state can be of several profiles; checked at runtime by the detail.
        return { type: "any", dynamic: true };
      }
      if (device.constant && !catalog.device(expr.device)) return { type: "unknown", error: tr("The component “{0}” is not in the catalog.", expr.device) };
      const property = contract.properties[expr.property];
      if (!property) return { type: "unknown", error: tr("Profile {0} has no property “{1}”.", device.profile, expr.property) };
      return { type: property.type, writable: property.writable };
    }
    default:
      return { type: "unknown", error: tr("Unknown kind of binding.") };
  }
}

export function check(expr, expected, scope, catalog) {
  const actual = typeOf(expr, scope, catalog);
  if (actual.error) return actual.error;
  if (expected && expected !== "any" && actual.type !== "any" && actual.type !== expected) {
    return tr("Type {0} expected, the source provides {1}.", typeName(expected), typeName(actual.type));
  }
  return null;
}

export function typeName(type) {
  return { boolean: tr("boolean"), number: tr("number"), string: "text", component: tr("component"), any: tr("any") }[type] ?? type;
}

// Component sources usable at this scope, for property bindings.
export function componentSources(scope, catalog) {
  const sources = [];
  if (scope.inputs) {
    for (const [key, contract] of Object.entries(scope.inputs)) {
      if (contract.type === "component") sources.push({ title: tr("Input {0}", key), expr: { ref: "input", key }, profile: contract.profile });
    }
  }
  if (scope.collection) sources.push({ title: tr("Current item"), expr: { ref: "item", key: "id" }, profile: scope.collection.profile });
  for (const [key, declaration] of Object.entries(scope.state ?? {})) {
    if (declaration.type === "component") sources.push({ title: tr("Selected component ({0})", key), expr: { ref: "state", key }, profile: null });
  }
  // Other entities of the same device (the mode of a blind next to its
  // cover entity), reached through {"ref": "entity"}.
  for (const source of [...sources]) {
    if (!source.profile) continue;
    for (const [key, profile] of catalog.siblingKeys(source.profile)) {
      sources.push({ title: tr("{0} · entity {1}", source.title, key), expr: { ref: "entity", device: source.expr, key }, profile });
    }
  }
  return sources;
}

// Properties of a profile annotated with compatibility for the expected type.
export function propertyChoices(profile, expected, catalog, { writable = false, device } = {}) {
  const contract = catalog.device(device) ?? catalog.profile(profile);
  if (!contract) return [];
  return Object.entries(contract.properties).map(([name, property]) => {
    let reason = null;
    if (expected && expected !== "any" && property.type !== expected) reason = tr("type {0}, {1} needed", typeName(property.type), typeName(expected));
    if (writable && !property.writable) reason = tr("the property is read-only");
    return { name, type: property.type, writable: property.writable, reason };
  });
}

// ---------------------------------------------------------------------------
// Shorthand proposal. A string starting with "=" is a binding; "==" escapes a
// literal starting with "=". Converts losslessly to and from the object form.
//
//   =@light-01.on          property of a fixed component
//   =input.device.on       property of the component in a widget input
//   =input.name            widget input itself
//   =item.name             field of the current collection item
//   =item.id.enabled       property of the item's component
//   =state.selected.position  property of the selected component
//   =event                 value produced by the control
//   =count(light)          number of components of a profile
//   =count(light).on==true number of components with a property value
// ---------------------------------------------------------------------------

const segment = "[a-z][a-z0-9_-]*";
const scoped = new RegExp("^=(input|item|state)\\.(" + segment + ")(?:\\.(" + segment + "))?$");
// Catalog web ids may contain dots and indices (Dum.svetla[0]); the
// property is the last segment.
const fixed = new RegExp("^=@(.+)\\.(" + segment + ")$");
const count = new RegExp("^=count\\((" + segment + "(?:\\." + segment + ")*)\\)(?:\\.(" + segment + ")==(true|false|-?\\d+(?:\\.\\d+)?|\"[^\"]*\"))?$");

export function parseShorthand(text) {
  if (typeof text !== "string" || !text.startsWith("=")) return text;
  if (text.startsWith("==")) return text.slice(1);
  if (text === "=event") return { ref: "event" };
  let match = fixed.exec(text);
  if (match) return { ref: "property", device: match[1], property: match[2] };
  match = scoped.exec(text);
  if (match) {
    const base = { ref: match[1], key: match[2] };
    return match[3] ? { ref: "property", device: base, property: match[3] } : base;
  }
  match = count.exec(text);
  if (match) {
    const expr = { ref: "count", query: { profile: match[1] } };
    if (match[2]) {
      expr.property = match[2];
      expr.equals = JSON.parse(match[3]);
    }
    return expr;
  }
  throw new Error(tr("Invalid short notation of a binding “{0}”.", text));
}

export function formatShorthand(expr) {
  if (typeof expr === "string") return expr.startsWith("=") ? "=" + expr : expr;
  if (expr === null || typeof expr !== "object") return expr;
  switch (expr.ref) {
    case "event": return "=event";
    case "input": case "item": case "state": return "=" + expr.ref + "." + expr.key;
    case "property":
      if (typeof expr.device === "string") return "=@" + expr.device + "." + expr.property;
      if (expr.device && ["input", "item", "state"].includes(expr.device.ref)) return "=" + expr.device.ref + "." + expr.device.key + "." + expr.property;
      return null;
    case "count": {
      const keys = Object.keys(expr.query ?? {});
      if (keys.length !== 1 || !expr.query.profile) return null;
      return "=count(" + expr.query.profile + ")" + (expr.property ? "." + expr.property + "==" + JSON.stringify(expr.equals) : "");
    }
    default:
      return null;
  }
}

// Human-readable one-line description for trees and badges.
export function describe(expr, catalog) {
  if (expr === undefined) return "—";
  const short = formatShorthand(expr);
  if (typeof expr !== "object" || expr === null) return JSON.stringify(expr);
  if (expr.ref === "property" && typeof expr.device === "string") {
    const device = catalog?.device(expr.device);
    return (device ? device.name : expr.device) + " → " + expr.property;
  }
  return short ?? JSON.stringify(expr);
}
