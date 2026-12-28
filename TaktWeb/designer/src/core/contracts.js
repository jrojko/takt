// Node contracts derived from the authoritative JSON Schema of the web
// model. The inspector, the palette, insert defaults and validation all read
// these descriptors; there is no hand-written form per node type.

import { tr } from "../i18n.js";

export class Contracts {
  constructor(schema) {
    this.schema = schema;
    this.types = new Map();
    for (const branch of schema.$defs.node.oneOf) {
      const def = this.resolve(branch);
      const type = def.properties?.type?.const;
      if (!type) continue;
      this.types.set(type, this.#describe(type, def));
    }
  }

  resolve(part) {
    let current = part;
    const seen = new Set();
    while (current?.$ref) {
      if (seen.has(current.$ref)) throw new Error(tr("Circular $ref {0}", current.$ref));
      seen.add(current.$ref);
      const target = current.$ref.replace(/^#\/\$defs\//, "");
      const resolved = this.schema.$defs[target];
      if (!resolved) throw new Error(tr("Unknown $ref {0}", current.$ref));
      // Sibling keywords next to $ref (title, x-takt) are annotations.
      const { $ref, ...annotations } = current;
      current = Object.keys(annotations).length ? { ...resolved, ...annotations, $resolved: target } : { ...resolved, $resolved: target };
    }
    return current;
  }

  #describe(type, def) {
    const meta = def["x-takt"] ?? {};
    const required = new Set(def.required ?? []);
    const properties = [];
    for (const [name, raw] of Object.entries(def.properties)) {
      if (name === "type") continue;
      const schema = this.resolve(raw);
      properties.push({
        name,
        title: tr(raw.title ?? schema.title ?? name),
        group: raw["x-takt"]?.group ?? "general",
        valueType: raw["x-takt"]?.valueType,
        // Suggested constants of a bound text (symbol names, tones).
        options: raw["x-takt"]?.options,
        required: required.has(name),
        editor: this.#editor(name, raw, schema),
        actions: this.#actionKinds(raw),
        schema
      });
    }
    return {
      type,
      title: tr(def.title ?? type),
      sourceTitle: def.title ?? type,   // for ids, which follow the language of the web
      category: tr(meta.category ?? "Prvky"),
      slots: meta.slots ?? [],
      layout: meta.layout,
      placement: meta.placement ?? "flow",
      template: def.default,
      properties,
      property: name => properties.find(p => p.name === name)
    };
  }

  // Action kinds a property accepts ("select", "emit", ...), or null when
  // the property is not an action.
  #actionKinds(raw) {
    const refs = raw.$ref ? [raw.$ref] : (raw.oneOf ?? []).map(item => item.$ref);
    if (!refs.length || !refs.every(ref => /^#\/\$defs\/(action|select|emit)$/.test(ref ?? ""))) return null;
    const kinds = [];
    for (const ref of refs) {
      const schema = this.resolve({ $ref: ref });
      for (const option of schema.oneOf ? schema.oneOf.map(item => this.resolve(item)) : [schema]) kinds.push(option.properties.kind.const);
    }
    return kinds;
  }

  #editor(name, raw, schema) {
    const ref = raw.$ref?.replace(/^#\/\$defs\//, "");
    if (ref === "expr") return "binding";
    if (this.#actionKinds(raw)) return "action";
    if (ref === "node") return "slot";
    if (ref === "query") return "query";
    if (ref === "color") return "color";
    if (name === "children") return "children";
    if (name === "columns") return "columns";
    if (name === "variants") return "variants";
    if (name === "inputs") return "inputs";
    if (name === "on" && schema.type === "object") return "events";
    if (schema.enum) return "enum";
    if (schema.const !== undefined) return "const";
    if (schema.type === "number" || schema.type === "integer") return "number";
    if (schema.type === "boolean") return "boolean";
    if (schema.type === "string") return "string";
    return "json";
  }

  get(type) {
    return this.types.get(type);
  }

  // Expected type of a bound property; a few depend on a sibling value
  // (field.kind decides whether the value is boolean, number or time text).
  valueType(node, name) {
    const property = this.get(node.type)?.property(name);
    const spec = property?.valueType;
    if (!spec) return "any";
    if (typeof spec === "string") return spec;
    return spec.map[node[spec.by]] ?? "any";
  }

  // Containers and their child slots.
  slotsOf(node) {
    return this.get(node?.type)?.slots ?? [];
  }

  isContainer(node) {
    return this.slotsOf(node).includes("children");
  }

  // Responsive containers accept flow nodes; canvas accepts placed nodes.
  accepts(parent, child) {
    const parentType = this.get(parent.type);
    const childType = this.get(child.type);
    if (!parentType || !childType) return false;
    if (parentType.layout === "canvas") return childType.placement === "canvas";
    return childType.placement !== "canvas";
  }

  palette() {
    const groups = new Map();
    for (const descriptor of this.types.values()) {
      if (descriptor.type === "widget") continue;
      if (!groups.has(descriptor.category)) groups.set(descriptor.category, []);
      groups.get(descriptor.category).push(descriptor);
    }
    return groups;
  }

  enumOf(defName, propertyName) {
    return this.resolve(this.schema.$defs[defName]).properties?.[propertyName]?.enum ?? [];
  }

  // Marker kinds per component profile, from the marker contract.
  markerProfiles() {
    return this.schema.$defs.marker.properties.kind["x-takt"]?.profiles ?? {};
  }

  icons() {
    return this.get("stat").property("icon").schema.enum;
  }

  layouts() {
    return this.get("grid").property("layout").schema.enum;
  }

  representations() {
    return this.schema.$defs.widget.properties.representation.enum;
  }
}
