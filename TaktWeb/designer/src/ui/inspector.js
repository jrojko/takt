// Property inspector. Editors come from the node contracts (schema
// annotations); bindings and actions use the typed binding model, so
// incompatible sources are refused with a reason before anything is written.

import { h, icon, notify, prompt } from "./dom.js";
import { DEFAULT_DISPLAYS, DISPLAY_KINDS, MAX_DISPLAY, MIN_DISPLAY, displaySize, displaysOf, newDisplay } from "../core/displays.js";
import { SITE, constantDevices, contentOf } from "../core/project.js";
import { get, join } from "../core/json.js";
import { check, componentSources, formatShorthand, kindOf, parseShorthand, propertyChoices, sourceKinds, typeName, typeOf } from "../core/bindings.js";
import { itemFields, profileAccepts } from "../core/catalog.js";
import { tr, webLanguage, webText } from "../i18n.js";

const groupTitles = { general: tr("General"), data: tr("Data and bindings"), actions: tr("Actions"), appearance: tr("Appearance"), layout: tr("Layout") };
const groupOrder = ["general", "data", "actions", "layout", "appearance"];
const actionKinds = [
  ["", tr("No action")], ["select", tr("Select a component")], ["navigate", tr("Go to a page")],
  ["write", tr("Write a property")], ["command", tr("Command to a component")], ["emit", tr("Raise a widget event")]
];

export class Inspector {
  constructor(app) {
    this.app = app;
    this.title = h("div", { class: "pane-title" });
    this.body = h("div", { class: "pane-body inspector" });
    this.element = h("aside", { class: "pane pane-right", "aria-label": tr("Properties") }, this.title, this.body);
    this.collapsed = new Set(JSON.parse(localStorage.getItem("takt-designer-collapsed") ?? "[]"));
  }

  get env() {
    return this.app.env;
  }

  render() {
    this.#renderContent();
    if (this.reveal) this.#showSection(this.reveal);
    this.reveal = null;
  }

  #renderContent() {
    const app = this.app;
    const signature = JSON.stringify([app.selection.map(item => item.file + item.pointer), app.surface.version, app.active?.kind, app.active?.id ?? app.active?.qualified, app.active?.sample, app.inspectSite, app.catalogState.revision ?? null, app.mode, app.left?.catalogSelection?.length ?? 0]);
    if (signature === this.signature) return;
    this.signature = signature;
    const focused = document.activeElement;
    const focusKey = this.element.contains(focused) ? focused.dataset.key : null;
    const scrollTop = this.body.scrollTop;
    this.body.replaceChildren(...this.#content());
    this.body.scrollTop = scrollTop;
    if (focusKey) this.body.querySelector("[data-key=\"" + CSS.escape(focusKey) + "\"]")?.focus();
  }

  #content() {
    const app = this.app;
    if (!app.project || !app.env.index.site) {
      this.title.replaceChildren(icon("settings"), tr("Properties"));
      return [h("p", { class: "pane-message" }, app.project ? tr("The project has no web yet.") : tr("Open a project."))];
    }
    if (app.selection.length === 1) return this.#node(app.selection[0]);
    if (app.selection.length > 1) return this.#multi(app.selection);
    if (app.inspectSite || !app.active) return this.#site();
    if (app.active.kind === "widget") return this.#widgetDefinition(app.active);
    return this.#page(app.env.index.page(app.active.id));
  }

  // ------------------------------------------------------------ building blocks

  section(id, title, ...content) {
    const open = !this.collapsed.has(id);
    const details = h("details", { class: "ins-section", open, dataset: { section: id } },
      h("summary", {}, icon("chevronRight", 12), title));
    details.querySelector(".i").classList.add("chev");
    details.append(...content.flat().filter(Boolean));
    details.addEventListener("toggle", () => {
      if (details.open) this.collapsed.delete(id); else this.collapsed.add(id);
      localStorage.setItem("takt-designer-collapsed", JSON.stringify([...this.collapsed]));
    });
    return details;
  }

  // Opens a section and brings it into view (`reveal`, once rendered).
  #showSection(id) {
    const details = this.body.querySelector('[data-section="' + CSS.escape(id) + '"]');
    if (!details) return;
    details.open = true;
    details.scrollIntoView({ block: "start" });
  }

  grid(...rows) {
    return h("div", { class: "ins-grid" }, rows.flat(Infinity).filter(Boolean));
  }

  row(label, editor, { explicit = false, reset, title } = {}) {
    return [
      h("label", { class: explicit ? "explicit" : "", title: title ?? label }, label),
      h("div", { class: "ins-value" }, editor, reset ? h("button", { type: "button", class: "icon-btn", title: tr("Restore the default value"), onclick: reset }, icon("reset", 14)) : null)
    ];
  }

  text(key, value, commit, { placeholder, multiline = false, mixed = false } = {}) {
    const input = h(multiline ? "textarea" : "input", { class: "text" + (mixed ? " mixed" : ""), dataset: { key }, spellcheck: "false", placeholder: mixed ? tr("(different values)") : placeholder ?? "", rows: multiline ? 3 : null });
    input.value = mixed ? "" : value ?? "";
    input.addEventListener("change", () => commit(input.value));
    input.addEventListener("keydown", event => {
      if (event.key === "Enter" && !multiline) input.blur();
      if (event.key === "Escape") { input.value = value ?? ""; input.blur(); }
    });
    return input;
  }

  number(key, value, commit, { min, max, step, mixed = false } = {}) {
    const input = h("input", { type: "number", class: "text" + (mixed ? " mixed" : ""), dataset: { key }, min, max, step: step ?? "any", placeholder: mixed ? tr("(different)") : "" });
    input.value = mixed || value === undefined ? "" : value;
    input.addEventListener("change", () => commit(input.value === "" ? undefined : Number(input.value)));
    input.addEventListener("keydown", event => { if (event.key === "Enter") input.blur(); });
    return input;
  }

  select(key, value, options, commit, { mixed = false } = {}) {
    const element = h("select", { class: "select", dataset: { key } });
    if (mixed) element.append(h("option", { value: "\u0000", selected: true, disabled: true }, tr("(different values)")));
    for (const option of options) {
      if (option.group) {
        element.append(h("optgroup", { label: option.group }, option.options.map(item => h("option", { value: item.value, disabled: item.disabled, title: item.title }, item.label))));
      } else {
        element.append(h("option", { value: option.value, disabled: option.disabled, title: option.title }, option.label));
      }
    }
    if (!mixed) element.value = value ?? "";
    element.addEventListener("change", () => commit(element.value));
    return element;
  }

  checkbox(key, value, commit) {
    const input = h("input", { type: "checkbox", dataset: { key } });
    input.checked = Boolean(value);
    input.addEventListener("change", () => commit(input.checked));
    return input;
  }

  // ------------------------------------------------------------ component helpers

  isDevice = id => Boolean(this.env.catalog.device(id));

  boundDevice(node) {
    const ids = [...constantDevices(node, this.isDevice)];
    return ids.length === 1 ? this.env.catalog.device(ids[0]) : null;
  }

  deviceOptions(profile) {
    const catalog = this.env.catalog;
    const devices = catalog.query(profile ? { profile } : {});
    const groups = new Map();
    for (const device of devices) {
      const group = (profile ? "" : (catalog.profile(device.profile)?.title ?? device.profile) + " · ") + (device.group ?? tr("No room"));
      if (!groups.has(group)) groups.set(group, []);
      groups.get(group).push({ value: "@" + device.id, label: device.name + "  (" + device.id + ")" });
    }
    return [...groups].map(([group, options]) => ({ group, options }));
  }

  // A component source: a fixed component or a scope source (input, item, state).
  componentPicker(key, value, scope, profile, commit) {
    const catalog = this.env.catalog;
    const sources = componentSources(scope, catalog).filter(source => !profile || !source.profile || profileAccepts(profile, source.profile));
    const options = [{ value: "", label: catalog.empty ? tr("(catalog missing)") : tr("(select a component)") }];
    if (sources.length) options.push({ group: tr("From the context"), options: sources.map(source => ({ value: JSON.stringify(source.expr), label: source.title })) });
    options.push(...this.deviceOptions(profile));
    const current = typeof value === "string" ? (value ? "@" + value : "") : value ? JSON.stringify(value) : "";
    const element = this.select(key, current, options, raw => commit(raw.startsWith("@") ? raw.slice(1) : raw ? JSON.parse(raw) : ""));
    if (current && ![...element.options].some(option => option.value === current)) {
      element.prepend(h("option", { value: current }, tr("Unknown: {0}", typeof value === "string" ? value : formatShorthand(value) ?? JSON.stringify(value))));
      element.value = current;
    }
    return element;
  }

  profileOf(deviceExpr, scope) {
    const type = typeOf(deviceExpr, scope, this.env.catalog);
    return type.type === "component" ? type.profile : null;
  }

  // ------------------------------------------------------------ binding editor

  binding({ key, title, value, expected = "any", scope, commit, profile, options }) {
    const catalog = this.env.catalog;
    const kind = kindOf(value);
    const problem = value === undefined ? null : check(value, expected, scope, catalog);
    const element = h("div", { class: "binding" + (problem ? " invalid" : "") });
    const available = sourceKinds.filter(source =>
      source.kind === kind || (source.kind === "input" ? scope.inputs : source.kind === "item" ? scope.collection : source.kind === "event" ? scope.eventType : source.kind === "state" ? Object.keys(scope.state ?? {}).length : source.kind === "count" ? expected === "number" || expected === "any" :
        source.kind === "all" ? expected === "boolean" || expected === "any" : source.kind === "entity" ? expected === "component" : true));
    const kindSelect = this.select(key + ":kind", kind, available.map(source => ({ value: source.kind, label: source.title })), next => commit(this.#defaultFor(next, expected, scope, profile)));
    element.append(h("div", { class: "binding-head" }, icon("bind", 14), h("span", { class: "title" }, title), h("span", { class: "type" }, typeName(expected))),
      h("div", { class: "binding-row" }, h("span", {}, tr("Source")), kindSelect));
    const rows = [];
    if (kind === "constant") {
      if (expected === "boolean") rows.push([tr("Value"), this.checkbox(key + ":const", value, commit)]);
      else if (expected === "number") rows.push([tr("Value"), this.number(key + ":const", value, next => commit(next ?? 0))]);
      else if (expected === "component") rows.push([tr("Component"), this.componentPicker(key + ":const", value, { state: {} }, profile, commit)]);
      else if (options?.length && (typeof value === "string" || value === undefined)) {
        const choices = options.map(option => ({ value: option, label: option }));
        if (value !== undefined && !options.includes(value)) choices.unshift({ value, label: tr("{0} (custom)", value) });
        rows.push([tr("Value"), this.select(key + ":const", value ?? "", [{ value: "", label: tr("(not set)") }, ...choices], next => commit(next))]);
      }
      else rows.push([tr("Value"), this.text(key + ":const", typeof value === "string" ? value : JSON.stringify(value), next => commit(expected === "string" ? next : parseLoose(next)))]);
    } else if (kind === "property") {
      const deviceProfile = this.profileOf(value.device, scope);
      rows.push([tr("Component"), this.componentPicker(key + ":device", value.device, scope, null, device => {
        const nextProfile = this.profileOf(device, scope);
        const choices = nextProfile ? propertyChoices(nextProfile, expected, catalog) : [];
        const keep = choices.find(choice => choice.name === value.property && !choice.reason);
        commit({ ref: "property", device, property: keep ? value.property : choices.find(choice => !choice.reason)?.name ?? value.property });
      })]);
      if (deviceProfile) {
        const choices = propertyChoices(deviceProfile, expected, catalog);
        rows.push([tr("Property"), this.select(key + ":property", value.property, choices.map(choice => ({
          value: choice.name, disabled: Boolean(choice.reason), title: choice.reason ?? "",
          label: choice.name + " · " + typeName(choice.type) + (choice.reason ? tr(" – not possible: {0}", choice.reason) : "")
        })), property => commit({ ...value, property }))]);
      } else {
        rows.push([tr("Property"), this.text(key + ":property", value.property, property => commit({ ...value, property }))]);
      }
    } else if (kind === "input") {
      rows.push([tr("Input"), this.select(key + ":input", value.key, Object.entries(scope.inputs ?? {}).map(([name, input]) => ({ value: name, label: name + " · " + typeName(input.type), disabled: expected !== "any" && input.type !== expected })), next => commit({ ref: "input", key: next }))]);
    } else if (kind === "item") {
      rows.push([tr("Field"), this.select(key + ":item", value.key, Object.entries(itemFields).map(([name, type]) => ({ value: name, label: name + " · " + typeName(type), disabled: expected !== "any" && type !== expected })), next => commit({ ref: "item", key: next }))]);
    } else if (kind === "state") {
      rows.push([tr("State"), this.select(key + ":state", value.key, Object.entries(scope.state ?? {}).map(([name, declaration]) => ({ value: name, label: name + " · " + typeName(declaration.type), disabled: expected !== "any" && declaration.type !== expected })), next => commit({ ref: "state", key: next }))]);
    } else if (kind === "entity") {
      const deviceProfile = this.profileOf(value.device, scope);
      rows.push([tr("Component"), this.componentPicker(key + ":entityDevice", value.device, scope, null, device => commit({ ...value, device }))]);
      const keys = deviceProfile ? catalog.siblingKeys(deviceProfile) : [];
      rows.push([tr("Entity"), keys.length ? this.select(key + ":entityKey", value.key, [...(keys.some(([name]) => name === value.key) ? [] : [{ value: value.key, label: tr("{0} (unknown)", value.key) }]), ...keys.map(([name, p]) => ({ value: name, label: name + (p ? " · " + p : "") }))], next => commit({ ...value, key: next }))
        : this.text(key + ":entityKey", value.key, next => commit({ ...value, key: next }))]);
    } else if (kind === "map") {
      element.append(this.binding({ key: key + ":mapValue", title: tr("Mapped value"), value: value.value, expected: "any", scope, commit: next => commit({ ...value, value: next }) }));
      const list = h("div", { class: "list-editor" }, h("strong", {}, tr("Cases (value → result)")));
      Object.entries(value.cases ?? {}).forEach(([from, to], i) => {
        list.append(h("div", { class: "list-item" },
          this.text(key + ":case:" + i, from, next => commit({ ...value, cases: renameKey(value.cases, from, next) })),
          this.text(key + ":result:" + i, typeof to === "string" ? to : JSON.stringify(to), next => commit({ ...value, cases: { ...value.cases, [from]: parseLoose(next) } })),
          h("span", { class: "tools" }, h("button", { type: "button", class: "icon-btn", title: tr("Delete the case"), onclick: () => commit({ ...value, cases: without(value.cases, from) }) }, icon("delete", 14)))));
      });
      list.append(h("button", { type: "button", class: "btn small", onclick: () => commit({ ...value, cases: { ...value.cases, [newCaseKey(value.cases, webText(this.env.index.site, "value"))]: "" } }) }, icon("plus", 14), tr("Add a case")));
      element.append(list);
      rows.push([tr("Otherwise"), this.text(key + ":default", value.default === undefined ? "" : typeof value.default === "string" ? value.default : JSON.stringify(value.default), next => commit(next === "" ? without(value, "default") : { ...value, default: parseLoose(next) }), { placeholder: tr("no value") })]);
      rows.push([tr("No data"), this.text(key + ":missing", value.missing === undefined ? "" : typeof value.missing === "string" ? value.missing : JSON.stringify(value.missing), next => commit(next === "" ? without(value, "missing") : { ...value, missing: parseLoose(next) }), { placeholder: tr("same as Otherwise") })]);
    } else if (kind === "all") {
      (value.of ?? []).forEach((part, i) => {
        const of = [...value.of];
        element.append(this.binding({ key: key + ":all:" + i, title: tr("Condition {0}", i + 1), value: part, expected: "boolean", scope, commit: next => { of[i] = next; commit({ ...value, of }); } }));
        if (value.of.length > 1) element.append(h("button", { type: "button", class: "btn small", onclick: () => commit({ ...value, of: value.of.filter((_, j) => j !== i) }) }, icon("delete", 14), tr("Remove condition {0}", i + 1)));
      });
      element.append(h("button", { type: "button", class: "btn small", onclick: () => commit({ ...value, of: [...(value.of ?? []), true] }) }, icon("plus", 14), tr("Add a condition")));
    } else if (kind === "count") {
      const profiles = [...catalog.profiles.values()];
      rows.push([tr("Profile"), this.select(key + ":count", value.query?.profile, profiles.map(item => ({ value: item.profile, label: item.title })), next => commit({ ref: "count", query: { profile: next } }))]);
      const contract = catalog.profile(value.query?.profile);
      if (contract) {
        rows.push([tr("Condition"), this.select(key + ":countProperty", value.property ?? "", [{ value: "", label: tr("(all)") }, ...Object.entries(contract.properties).filter(([, p]) => p.type === "boolean").map(([name]) => ({ value: name, label: name + " = true" }))],
          next => commit(next ? { ...value, property: next, equals: true } : { ref: "count", query: value.query }))]);
      }
    }
    for (const [label, editor] of rows) element.append(h("div", { class: "binding-row" }, h("span", {}, label), editor));
    // Shorthand: the same model in one line (=@Dum.svetla[0].on, =item.name …).
    const short = formatShorthand(value);
    const shortInput = this.text(key + ":short", short ?? "", text => {
      let expr;
      try {
        expr = text.startsWith("=") ? parseShorthand(text) : expected === "number" ? Number(text) : expected === "boolean" ? text === "true" : text;
      } catch (error) {
        return this.#problem(element, error.message);
      }
      const error = check(expr, expected, scope, catalog);
      if (error) return this.#problem(element, tr("The binding cannot be used: {0}", error));
      commit(expr);
    }, { placeholder: tr("=@component.property") });
    shortInput.classList.add("short");
    shortInput.title = tr("Short notation: =@Dum.svetla[0].on, =input.device.on, =item.name, =state.selected, =event, =count(light).on==true");
    element.append(h("div", { class: "binding-row" }, h("span", {}, tr("Notation")), shortInput));
    const preview = this.#preview(value, scope);
    if (preview !== null) element.append(h("div", { class: "preview" }, icon("simulation", 14), tr("In simulation:"), h("output", {}, preview)));
    if (problem) element.append(h("div", { class: "problem" }, problem));
    return element;
  }

  #problem(element, text) {
    element.classList.add("invalid");
    element.querySelector(".problem")?.remove();
    element.append(h("div", { class: "problem", role: "alert" }, text));
  }

  #preview(value, scope) {
    const kind = kindOf(value);
    if (kind === "constant") return null;
    if (kind === "property" && typeof value.device === "string") {
      const read = this.app.surface.read(value.device, value.property);
      return read === undefined ? "—" : String(read);
    }
    if (kind === "count" && !value.property) return String(this.env.catalog.query(value.query ?? {}).length);
    if (kind === "item") return tr("depends on the collection item");
    if (kind === "input") return tr("depends on the input of the instance");
    if (kind === "state") return tr("depends on the state ({0} at the start)", JSON.stringify(scope.state?.[value.key]?.initial ?? null));
    if (kind === "event") return tr("value from the control");
    return null;
  }

  #defaultFor(kind, expected, scope, profile) {
    const catalog = this.env.catalog;
    switch (kind) {
      case "constant":
        return expected === "boolean" ? false : expected === "number" ? 0 : expected === "component" ? catalog.query(profile ? { profile } : {})[0]?.id ?? "" : "";
      case "property": {
        const sources = componentSources(scope, catalog);
        const device = sources[0]?.expr ?? catalog.devices.find(item => propertyChoices(item.profile, expected, catalog).some(choice => !choice.reason))?.id ?? "";
        const p = this.profileOf(device, scope);
        return { ref: "property", device, property: p ? propertyChoices(p, expected, catalog).find(choice => !choice.reason)?.name ?? "" : "" };
      }
      case "input": return { ref: "input", key: Object.keys(scope.inputs ?? {})[0] ?? "" };
      case "item": return { ref: "item", key: expected === "component" ? "id" : "name" };
      case "state": return { ref: "state", key: Object.keys(scope.state ?? {})[0] ?? "" };
      case "count": return { ref: "count", query: { profile: [...catalog.profiles.keys()][0] ?? "light" } };
      case "event": return { ref: "event" };
      case "entity": {
        const source = componentSources(scope, catalog).find(item => item.profile && catalog.siblingKeys(item.profile).length);
        return { ref: "entity", device: source?.expr ?? "", key: source ? catalog.siblingKeys(source.profile)[0][0] : "main" };
      }
      case "map": return { ref: "map", value: componentSources(scope, catalog)[0] ? this.#defaultFor("property", "any", scope) : true, cases: { true: expected === "boolean" ? true : webText(this.env.index.site, "Yes") }, default: expected === "boolean" ? false : webText(this.env.index.site, "No") };
      case "all": return { ref: "all", of: [true] };
      default: return "";
    }
  }

  // ------------------------------------------------------------ action editor

  action({ key, title, value, scope, commit, eventType, allowed, required }) {
    const app = this.app;
    const catalog = this.env.catalog;
    const element = h("div", { class: "binding" });
    const kind = value?.kind ?? "";
    // Only kinds the property's schema accepts; emit only inside a widget.
    const kinds = actionKinds.filter(([id]) => id === kind || ((id === "" ? !required : !allowed || allowed.includes(id)) && (id !== "emit" || scope.widget)));
    element.append(h("div", { class: "binding-head" }, icon("play", 14), h("span", { class: "title" }, title)),
      h("div", { class: "binding-row" }, h("span", {}, tr("Action")), this.select(key + ":kind", kind, kinds.map(([id, label]) => ({ value: id, label })), next => commit(this.#defaultAction(next, scope, eventType)))));
    const add = (label, editor) => element.append(h("div", { class: "binding-row" }, h("span", {}, label), editor));
    const eventScope = { ...scope, eventType: eventType ?? scope.eventType };
    if (kind === "select") {
      const keys = Object.entries(scope.state ?? {}).filter(([, d]) => d.type === "component").map(([name]) => ({ value: name, label: name }));
      add(tr("To state"), this.select(key + ":key", value.key, keys.length ? keys : [{ value: value.key, label: tr("{0} (not declared)", value.key) }], next => commit({ ...value, key: next })));
      element.append(this.binding({ key: key + ":value", title: tr("Selected component"), value: value.value, expected: "component", scope: eventScope, commit: next => commit({ ...value, value: next }) }));
    } else if (kind === "navigate") {
      add(tr("Page"), this.select(key + ":page", value.page, this.env.index.pages.map(page => ({ value: page.id, label: page.page.title + " (" + page.id + ")" })), page => commit({ ...value, page })));
    } else if (kind === "write" || kind === "command") {
      add(tr("Component"), this.componentPicker(key + ":device", value.device, scope, null, device => commit({ ...value, device })));
      const profile = this.profileOf(value.device, scope);
      const contract = catalog.device(value.device) ?? catalog.profile(profile);
      if (kind === "write") {
        const choices = propertyChoices(profile, null, catalog, { writable: true, device: value.device });
        add(tr("Property"), this.select(key + ":property", value.property, [{ value: "", label: tr("(select)") }, ...choices.map(choice => ({ value: choice.name, disabled: Boolean(choice.reason), label: choice.name + " · " + typeName(choice.type) + (choice.reason ? " – " + choice.reason : "") }))], property => commit({ ...value, property })));
        const expected = contract?.properties[value.property]?.type ?? "any";
        element.append(this.binding({ key: key + ":value", title: tr("Written value"), value: value.value, expected, scope: eventScope, commit: next => commit({ ...value, value: next }) }));
      } else {
        const commands = Object.entries(contract?.commands ?? {});
        add(tr("Command"), this.select(key + ":command", value.command, [{ value: "", label: tr("(select)") }, ...commands.map(([name]) => ({ value: name, label: name }))], command => commit({ ...value, command, args: Object.fromEntries(Object.entries(contract.commands[command] ?? {}).map(([arg, type]) => [arg, type === "boolean" ? false : type === "number" ? 0 : ""])) })));
        for (const [arg, type] of Object.entries(contract?.commands[value.command] ?? {})) {
          element.append(this.binding({ key: key + ":arg:" + arg, title: tr("Parameter {0}", arg), value: value.args?.[arg], expected: type, scope: eventScope, commit: next => commit({ ...value, args: { ...value.args, [arg]: next } }) }));
        }
      }
      add(tr("Confirmation"), this.text(key + ":confirm", value.confirm ?? "", text => commit(text ? { ...value, confirm: text } : without(value, "confirm")), { placeholder: tr("no confirmation") }));
    } else if (kind === "emit") {
      const events = Object.keys(scope.widget?.definition.events ?? {});
      add(tr("Event"), this.select(key + ":event", value.event, events.map(name => ({ value: name, label: name })), event => commit({ ...value, event })));
      const declared = scope.widget?.definition.events?.[value.event];
      element.append(this.binding({ key: key + ":value", title: tr("Event value"), value: value.value, expected: declared?.type ?? "any", scope: eventScope, commit: next => commit({ ...value, value: next }) }));
    }
    if (value?.kind && app.env.index.site) {
      const problem = this.#actionProblem(value, scope);
      if (problem) { element.classList.add("invalid"); element.append(h("div", { class: "problem" }, problem)); }
    }
    return element;
  }

  #actionProblem(action, scope) {
    const catalog = this.env.catalog;
    if (action.kind === "write") {
      const profile = this.profileOf(action.device, scope);
      const property = (catalog.device(action.device) ?? catalog.profile(profile))?.properties[action.property];
      if (profile && !property) return tr("Select a writable property.");
      if (property && !property.writable) return tr("The property {0} is read-only.", action.property);
    }
    if (action.kind === "navigate" && !this.env.index.page(action.page)) return tr("The page {0} does not exist.", action.page);
    return null;
  }

  #defaultAction(kind, scope, eventType) {
    const catalog = this.env.catalog;
    const device = componentSources(scope, catalog)[0]?.expr ?? catalog.devices[0]?.id ?? "";
    switch (kind) {
      case "select": return { kind, key: Object.entries(scope.state ?? {}).find(([, d]) => d.type === "component")?.[0] ?? "selected", value: componentSources(scope, catalog)[0]?.expr ?? device };
      case "navigate": return { kind, page: this.env.index.site.defaultPage };
      case "write": {
        const profile = this.profileOf(device, scope);
        const property = profile ? propertyChoices(profile, eventType, catalog, { writable: true }).find(choice => !choice.reason)?.name ?? "" : "";
        return { kind, device, property, value: eventType ? { ref: "event" } : false };
      }
      case "command": return { kind, device, command: "", args: {} };
      case "emit": return { kind, event: Object.keys(scope.widget?.definition.events ?? {})[0] ?? "select", value: { ref: "input", key: "device" } };
      default: return undefined;
    }
  }

  // ------------------------------------------------------------ node inspector

  // A placed element shows the properties of its content, followed by its
  // own position on the canvas.
  #node(item) {
    const app = this.app;
    const content = contentOf(item);
    const node = content.node;
    const contract = app.contracts.get(node.type);
    const setter = ({ file, pointer }, type) => (name, value) => app.run(app.commands.setProperty([{ file, pointer }], name, value, { label: tr("Change {0}", (type?.property(name)?.title ?? name).toLowerCase()) }));
    const set = setter(content, contract);
    const scope = app.env.index.scope(item.file, item.pointer);
    this.title.replaceChildren(icon(node.type), h("span", {}, contract?.title ?? node.type), h("span", { class: "sub" }, node.id ?? item.node.id ? "· " + (node.id ?? item.node.id) : ""));
    const out = [];
    const instances = app.surface.instanceCount(item.node);
    if (scope.collection && instances !== 1) {
      out.push(h("div", { class: "ins-banner template" }, icon("repeat", 14), h("span", {}, tr("Template of a collection item. A change shows in the {0} item.|Template of a collection item. A change shows in all {0} items.", instances))));
    }
    if (item.file.startsWith("shared:")) {
      out.push(h("div", { class: "ins-banner" }, icon("widget", 14), h("span", {}, tr("Widget from a shared library. A change shows in all projects that use the library."))));
    }
    const diagnostics = app.diagnostics.filter(d => d.file === item.file && d.pointer.startsWith(item.pointer) && !d.pointer.slice(item.pointer.length).includes("/children/"));
    for (const d of diagnostics.slice(0, 3)) out.push(h("div", { class: "ins-banner error" }, icon(d.severity === "error" ? "error" : "warning", 14), h("span", {}, d.message)));

    const device = this.boundDevice(node);
    if (device && node.type !== "repeat" && node.type !== "table") out.push(this.#componentSection(item, device));
    if (node.type === "widget") out.push(this.#instanceSection(content, scope));

    const groups = new Map();
    for (const property of contract?.properties ?? []) {
      if (["children", "inputs", "events", "const"].includes(property.editor) || (node.type === "widget" && property.name === "widget")) continue;
      if (!groups.has(property.group)) groups.set(property.group, []);
      groups.get(property.group).push(property);
    }
    for (const group of [...groups.keys()].sort((a, b) => groupOrder.indexOf(a) - groupOrder.indexOf(b))) {
      const rows = [];
      for (const property of groups.get(group)) rows.push(this.#property(content, node, property, scope, set));
      out.push(this.section("node:" + group, groupTitles[group] ?? group, this.grid(rows)));
    }
    if (content.node !== item.node) {
      const place = app.contracts.get(item.node.type);
      const properties = place.properties.filter(property => !["slot", "const"].includes(property.editor))
        .map(property => property.name === "id" ? { ...property, title: tr("Placement ID") } : property);
      out.push(this.section("node:place", tr("Position on the canvas"), this.grid(properties.map(property => this.#property(item, item.node, property, scope, setter(item, place))))));
    }
    return out;
  }

  #property(item, node, property, scope, set) {
    const app = this.app;
    const name = property.name;
    const value = node[name];
    const explicit = Object.hasOwn(node, name);
    const reset = explicit && !property.required ? () => set(name, undefined) : null;
    const key = item.pointer + ":" + name;
    switch (property.editor) {
      case "binding": {
        const expected = app.contracts.valueType(node, name);
        return h("div", { class: "full" }, this.binding({ key, title: property.title, value, expected, scope, options: property.options, commit: next => set(name, next) }));
      }
      case "action": {
        const eventType = node.type === "field" ? app.contracts.valueType(node, "value") : undefined;
        return h("div", { class: "full" }, this.action({ key, title: property.title, value, scope, eventType, allowed: property.actions, required: property.required, commit: next => set(name, next) }));
      }
      case "query": return h("div", { class: "full" }, this.#query(key, value ?? {}, next => set(name, next)));
      case "slot":
        return this.row(property.title, h("button", { type: "button", class: "btn small", onclick: () => app.select([{ file: item.file, pointer: join(item.pointer, name) }]) }, icon(value?.type ?? "widget", 14), tr("Edit {0}", app.contracts.get(value?.type)?.title ?? tr("content"))));
      case "columns": return h("div", { class: "full" }, this.#columns(item, value ?? [], set));
      case "variants": return h("div", { class: "full" }, this.#variants(key, value ?? {}, next => set(name, next)));
      case "enum":
        return this.row(property.title, this.select(key, value ?? "", [...(property.required ? [] : [{ value: "", label: tr("(default)") }]), ...property.schema.enum.map(option => ({ value: option, label: String(option) }))], next => set(name, next === "" ? undefined : next)), { explicit, reset });
      case "number":
        return this.row(property.title, this.number(key, value, next => set(name, next ?? (property.required ? 0 : undefined)), { min: property.schema.minimum, max: property.schema.maximum }), { explicit, reset });
      case "boolean":
        return this.row(property.title, this.checkbox(key, value, next => set(name, next)), { explicit, reset });
      case "color": {
        const picker = h("input", { type: "color", dataset: { key: key + ":picker" } });
        picker.value = /^#[0-9a-f]{6}$/i.test(value) ? value : "#ffffff";
        picker.addEventListener("change", () => set(name, picker.value));
        return this.row(property.title, [picker, this.text(key, value, next => set(name, next || undefined), { placeholder: tr("from the theme") })], { explicit, reset });
      }
      case "string": {
        if (name === "page") return this.row(property.title, this.select(key, value, this.env.index.pages.map(page => ({ value: page.id, label: page.page.title })), next => set(name, next)), { explicit });
        if (name === "asset") return this.row(property.title, this.select(key, value, Object.entries(this.env.index.site.assets ?? {}).map(([id, path]) => ({ value: id, label: id + " – " + path })), next => set(name, next)), { explicit });
        if (name === "id") return this.row(property.title, this.text(key, value, next => set(name, next || undefined), { placeholder: tr("no ID") }), { explicit });
        return this.row(property.title, this.text(key, value, next => set(name, next === "" && !property.required ? undefined : next)), { explicit, reset });
      }
      default:
        return this.row(property.title, this.text(key, value === undefined ? "" : JSON.stringify(value), text => {
          try { set(name, text === "" ? undefined : JSON.parse(text)); } catch { /* keep */ }
        }), { explicit, reset });
    }
  }

  #componentSection(item, device) {
    const app = this.app;
    const catalog = this.env.catalog;
    const targets = [{ file: item.file, pointer: item.pointer }];
    const placed = app.contracts.get(item.node.type)?.placement === "canvas";
    const options = app.commands.representations(device, placed ? "canvas" : "flow");
    const others = (app.left.catalogSelection ?? []).filter(id => id !== device.id && catalog.device(id)?.profile === device.profile);
    return this.section("node:component", tr("Component"), this.grid(
      this.row(tr("Component"), this.select(item.pointer + ":device", "@" + device.id, this.deviceOptions(device.profile), raw => app.run(app.commands.changeDevice(targets, device.id, raw.slice(1))))),
      this.row(tr("Path in Takt"), h("code", { style: { userSelect: "text" } }, device.path)),
      this.row(tr("Name"), this.text(item.pointer + ":name", device.named ? device.name : "", name => app.run(app.commands.setComponents([device.id], { name })), { placeholder: device.path })),
      this.row(tr("Room"), this.text(item.pointer + ":group", device.group ?? "", group => app.run(app.commands.setComponents([device.id], { group })), { placeholder: tr("no room") })),
      options.length > 1 ? this.row(tr("Show as"), this.select(item.pointer + ":repr", "", [{ value: "", label: tr("(change the representation…)") }, ...options.map(option => ({ value: option.id, label: option.title }))], id => id && app.run(app.commands.changeRepresentation(targets, id)))) : null,
      h("div", { class: "full" }, h("button", {
        type: "button", class: "btn small", disabled: !others.length,
        title: tr("Creates a copy of the element for each component selected in the Components panel"),
        onclick: () => app.attempt(() => app.commands.duplicateFor(targets[0], others))
      }, icon("duplicate", 14), others.length ? tr("Duplicate for {0} selected component|Duplicate for {0} selected components", others.length) : tr("Duplicate for the components selected in the catalog")))));
  }

  #instanceSection(item, scope) {
    const app = this.app;
    const node = item.node;
    const widget = app.env.index.widgets.get(node.widget);
    const set = (path, value) => app.run(app.commands.setValue(item.file, join(item.pointer, ...path), value, tr("Edit the widget")));
    const all = [...app.env.index.widgets.values()].map(entry => ({ value: entry.qualified, label: (entry.definition.title ?? entry.name) + " (" + entry.qualified + ")" }));
    const rows = [this.row("Widget", this.select(item.pointer + ":widget", node.widget, all, qualified => {
      const definition = app.env.index.widgets.get(qualified).definition;
      const inputs = Object.fromEntries(Object.entries(definition.inputs ?? {}).map(([key, input]) => [key, node.inputs?.[key] ?? (input.type === "component" ? "" : "")]));
      app.run({ label: tr("Change the widget"), operations: [{ file: item.file, op: "replace", path: item.pointer, value: { ...node, widget: qualified, inputs } }] });
    })), widget ? this.row("", h("button", { type: "button", class: "btn small", onclick: () => app.openDocument({ kind: "widget", qualified: node.widget }) }, icon("edit", 14), tr("Edit the widget definition"))) : null];
    for (const [key, input] of Object.entries(widget?.definition.inputs ?? {})) {
      rows.push(h("div", { class: "full" }, this.binding({
        key: item.pointer + ":in:" + key, title: tr("Input {0}", key), value: node.inputs?.[key], expected: input.type, profile: input.profile, scope,
        commit: next => set(["inputs", key], next)
      })));
    }
    for (const [event, declaration] of Object.entries(widget?.definition.events ?? {})) {
      rows.push(h("div", { class: "full" }, this.action({
        key: item.pointer + ":on:" + event, title: tr("On event {0}", event), value: node.on?.[event], scope: { ...scope, eventType: declaration.type, eventProfile: declaration.profile }, eventType: declaration.type,
        commit: next => {
          const on = { ...(node.on ?? {}) };
          if (next) on[event] = next; else delete on[event];
          set(["on"], Object.keys(on).length ? on : undefined);
        }
      })));
    }
    return this.section("node:instance", tr("Widget and inputs"), this.grid(rows));
  }

  #query(key, query, commit) {
    const catalog = this.env.catalog;
    const element = h("div", { class: "binding" }, h("div", { class: "binding-head" }, icon("repeat", 14), h("span", { class: "title" }, tr("Component selection")), h("span", { class: "type" }, tr("{0} component|{0} components", catalog.query(query).length))));
    const add = (label, editor) => element.append(h("div", { class: "binding-row" }, h("span", {}, label), editor));
    const update = (name, value) => {
      const next = { ...query };
      if (value === "" || value === undefined) delete next[name]; else next[name] = value;
      commit(next);
    };
    add(tr("Profile"), this.select(key + ":profile", query.profile ?? "", [{ value: "", label: tr("(all)") }, ...[...catalog.profiles.values()].map(item => ({ value: item.profile, label: item.title }))], value => update("profile", value)));
    add(tr("Declaration"), this.select(key + ":path", query.path ?? "", [{ value: "", label: tr("(any)") }, ...catalog.declarations().filter(d => !query.profile || d.profile === query.profile).map(d => ({ value: d.path, label: d.path + " (" + d.count + ")" }))], value => update("path", value)));
    add(tr("Room"), this.select(key + ":group", query.group ?? "", [{ value: "", label: tr("(all)") }, ...catalog.groups(query.profile).map(group => ({ value: group, label: group }))], value => update("group", value)));
    return element;
  }

  #columns(item, columns, set) {
    const app = this.app;
    const element = h("div", { class: "list-editor" }, h("strong", {}, tr("Columns")));
    columns.forEach((column, i) => {
      element.append(h("div", { class: "list-item" },
        this.text(item.pointer + ":col:" + i, column.label, label => app.run(app.commands.setValue(item.file, join(item.pointer, "columns", i, "label"), label, tr("Edit the column")))),
        h("span", { class: "tools" },
          h("label", { class: "column-width", title: tr("Column width relative to the others (empty = 1)") },
            this.number(item.pointer + ":col-width:" + i, column.width, width => (width !== undefined || column.width !== undefined) &&
              app.run(app.commands.setValue(item.file, join(item.pointer, "columns", i, "width"), width, tr("Column width"))), { min: 0.1, max: 20, step: 0.05 })),
          h("button", { type: "button", class: "icon-btn", title: tr("Edit the cell"), onclick: () => app.select([{ file: item.file, pointer: join(item.pointer, "columns", i, "cell") }]) }, icon("edit", 14)),
          h("button", { type: "button", class: "icon-btn", title: tr("Delete the column"), onclick: () => set("columns", columns.filter((_, j) => j !== i)) }, icon("delete", 14)))));
    });
    element.append(h("button", { type: "button", class: "btn small", onclick: () => set("columns", [...columns, { label: webText(app.env.index.site, "Column"), cell: { type: "text", text: { ref: "item", key: "name" } } }]) }, icon("plus", 14), tr("Add a column")));
    return element;
  }

  // Variants by profile, plus more specific ones by device class
  // ("takt.cover#garage") or declaration path ("@Dum.fans").
  #variants(key, variants, commit) {
    const catalog = this.env.catalog;
    const element = h("div", { class: "list-editor" }, h("strong", {}, tr("Widget by component")));
    const widgetsFor = profile => [...this.env.index.widgets.values()].filter(widget => Object.values(widget.definition.inputs ?? {}).some(input => input.type === "component" && profileAccepts(input.profile, profile)));
    const choose = (variant, profile, label, removable) => element.append(h("div", { class: "list-item" }, h("span", { title: variant }, label),
      this.select(key + ":" + variant, variants[variant] ?? "", [{ value: "", label: removable ? tr("(remove the variant)") : tr("(do not show)") }, ...widgetsFor(profile).map(widget => ({ value: widget.qualified, label: widget.definition.title ?? widget.qualified })),
        ...(variants[variant] && !widgetsFor(profile).some(widget => widget.qualified === variants[variant]) ? [{ value: variants[variant], label: tr("{0} (incompatible)", variants[variant]) }] : [])], value => {
        const next = { ...variants };
        if (value) next[variant] = value; else delete next[variant];
        commit(next);
      })));
    for (const profile of catalog.profiles.values()) choose(profile.profile, profile.profile, profile.title, false);
    for (const variant of Object.keys(variants).filter(name => name.startsWith("@") || name.includes("#"))) {
      const profile = variant.startsWith("@") ? catalog.query({ path: variant.slice(1) })[0]?.profile : variant;
      const base = variant.split("#")[0];
      choose(variant, profile, variant.startsWith("@") ? tr("Path {0}", variant.slice(1)) : tr("{0} · class {1}", catalog.profile(base)?.title ?? base, variant.split("#")[1]), true);
    }
    element.append(h("button", {
      type: "button", class: "btn small", onclick: async () => {
        const classes = [...catalog.profiles.keys()].flatMap(profile => catalog.deviceClasses(profile).map(name => profile + "#" + name));
        const paths = catalog.declarations().map(item => "@" + item.path);
        const variant = await prompt(tr("New detail variant"), tr("A profile with a class (e.g. {0}) or a declaration path (e.g. {1})", classes[0] ?? "takt.cover#garage", paths[0] ?? "@Dum.fans"), classes[0] ?? paths[0] ?? "", {
          validate: value => /^(?:@[A-Za-z_][A-Za-z0-9_.\[\]]*|[a-z][a-z0-9_-]*(?:\.[a-z][a-z0-9_]*)*#[a-z_]+)$/.test(value) ? (Object.hasOwn(variants, value) ? tr("The variant already exists.") : null) : tr("Enter profile#class or @path.")
        });
        if (!variant) return;
        const profile = variant.startsWith("@") ? catalog.query({ path: variant.slice(1) })[0]?.profile : variant;
        const widget = widgetsFor(profile)[0];
        if (!widget) return notify(tr("There is no widget with a matching device input for the profile {0}.", profile ?? "?"), "warning");
        commit({ ...variants, [variant]: widget.qualified });
      }
    }, icon("plus", 14), tr("Add a variant by class or path…")));
    return element;
  }

  // ------------------------------------------------------------ multi selection

  #multi(items) {
    const app = this.app;
    const contents = items.map(contentOf);
    const types = new Set(contents.map(item => item.node.type));
    this.title.replaceChildren(icon("layers"), h("span", {}, tr("{0} selected element|{0} selected elements", items.length)));
    const contracts = [...types].map(type => app.contracts.get(type));
    const rows = this.#common(contents, "multi:");
    const out = [h("div", { class: "ins-banner" }, icon("info", 14), h("span", {}, types.size === 1 ? tr("The edit applies to all selected elements of the type {0}.", contracts[0].title) : tr("Only the properties common to all selected types are shown.")))];
    if (rows.length) out.push(this.section("multi", tr("Common properties"), this.grid(rows)));
    if (contents.some((content, i) => content.node !== items[i].node)) {
      const placement = this.#common(items, "multi:place:");
      if (placement.length) out.push(this.section("multi:place", tr("Position on the canvas"), this.grid(placement)));
    }
    return out;
  }

  // Editors of the simple properties all the nodes share.
  #common(items, prefix) {
    const app = this.app;
    const targets = items.map(({ file, pointer }) => ({ file, pointer }));
    const contracts = [...new Set(items.map(item => item.node.type))].map(type => app.contracts.get(type));
    const common = contracts[0].properties.filter(property => ["string", "number", "boolean", "enum", "color"].includes(property.editor) && property.name !== "id" &&
      contracts.every(contract => contract.property(property.name)?.editor === property.editor));
    return common.map(property => {
      const values = items.map(item => item.node[property.name]);
      const mixed = values.some(value => JSON.stringify(value) !== JSON.stringify(values[0]));
      const key = prefix + property.name;
      const set = value => app.run(app.commands.setProperty(targets, property.name, value, { label: tr("Change {0}", property.title.toLowerCase()) }));
      if (property.editor === "enum") return this.row(property.title, this.select(key, values[0] ?? "", [{ value: "", label: tr("(default)") }, ...property.schema.enum.map(option => ({ value: option, label: String(option) }))], value => set(value || undefined), { mixed }));
      if (property.editor === "number") return this.row(property.title, this.number(key, values[0], set, { mixed }));
      if (property.editor === "boolean") return this.row(property.title, this.checkbox(key, !mixed && values[0], set));
      return this.row(property.title, this.text(key, values[0], value => set(property.editor === "color" ? value || undefined : value), { mixed }));
    });
  }

  // ------------------------------------------------------------ page, site, widget definition

  #page(entry) {
    const app = this.app;
    const page = entry.page;
    const file = entry.path;
    const set = (name, value) => app.run(app.commands.setValue(file, "/" + name, value, tr("Edit the page")));
    const headers = app.contracts.schema.$defs.headerMode.enum;
    this.title.replaceChildren(icon("page"), h("span", {}, page.title), h("span", { class: "sub" }, tr("· page")));
    const state = Object.entries(page.state ?? {});
    return [
      h("div", { class: "ins-banner" }, icon("info", 14), h("span", {}, tr("Select an element on the canvas or in the element tree of the page. An empty part of the canvas selects the page."))),
      this.section("page:general", tr("Page"), this.grid(
        this.row(tr("Name"), this.text("page:title", page.title, value => value && set("title", value))),
        this.row(tr("ID (address)"), h("span", { style: { display: "flex", gap: "4px", flex: 1, alignItems: "center" } }, h("code", {}, page.id),
          h("button", { type: "button", class: "btn small", onclick: () => this.app.left.renamePage(page.id) }, tr("Change…")))),
        this.row(tr("Description"), this.text("page:description", page.description, value => set("description", value), { multiline: true })),
        this.row(tr("Header"), this.select("page:header", page.header ?? "", [{ value: "", label: tr("(same as the web)") }, ...headers.map(value => ({ value, label: value }))], value => set("header", value || undefined)), { explicit: Object.hasOwn(page, "header") }),
        this.row(tr("Parent"), this.select("page:parent", page.parent ?? "", [{ value: "", label: tr("(none)") }, ...this.env.index.pages.filter(p => p.id !== page.id).map(p => ({ value: p.id, label: p.page.title }))], value => set("parent", value || undefined))),
        this.row(tr("File"), h("code", {}, file)))),
      this.section("page:state", tr("Page state"), this.grid(
        state.length ? state.map(([key, declaration]) => this.row(key, h("span", { style: { display: "flex", gap: "4px", alignItems: "center", flex: 1 } }, h("span", { style: { flex: 1 } }, tr("{0}, initial: {1}", typeName(declaration.type), JSON.stringify(declaration.initial))),
          h("button", { type: "button", class: "icon-btn", title: tr("Delete the state"), onclick: () => set("state/" + key, undefined) }, icon("delete", 14))))) : h("p", { class: "full inherited" }, tr("The page has no state of its own.")),
        h("div", { class: "full" }, h("button", {
          type: "button", class: "btn small", onclick: async () => {
            const key = await prompt(tr("New page state"), tr("State name (e.g. selected)"), "selected", { validate: value => /^[a-z][a-zA-Z0-9]*$/.test(value) ? null : tr("Invalid name.") });
            if (!key) return;
            app.run({ label: tr("Add a state"), operations: [...(page.state ? [] : [{ file, op: "add", path: "/state", value: {} }]), { file, op: "add", path: "/state/" + key, value: { type: "component", initial: null } }] });
          }
        }, icon("plus", 14), tr("Add a component selection state")))))
    ];
  }

  #site() {
    const app = this.app;
    const site = this.env.index.site;
    const set = (path, value, label = tr("Edit the web")) => app.run(app.commands.setValue(SITE, path, value, label));
    this.title.replaceChildren(icon("settings"), h("span", {}, "Web"), h("span", { class: "sub" }, "· " + site.title));
    const defaults = { accent: "#426656", canvas: "#f2f3ed", surface: "#fffefa", ink: "#242d27", sidebar: "#192b25" };
    const color = name => {
      const explicit = Object.hasOwn(site.theme, name);
      const value = site.theme[name] ?? defaults[name];
      const picker = h("input", { type: "color", value: /^#[0-9a-f]{6}$/i.test(value) ? value : "#000000", dataset: { key: "theme:" + name + ":picker" } });
      picker.addEventListener("change", () => set("/theme/" + name, picker.value, tr("Change the color")));
      const text = this.text("theme:" + name, explicit ? value : "", next => set("/theme/" + name, next || undefined, tr("Change the color")), { placeholder: tr("inherited {0}", defaults[name]) });
      const required = ["accent", "canvas"].includes(name);
      return this.row({ accent: tr("Accent"), canvas: tr("Background"), surface: tr("Card surface"), ink: "Text", sidebar: tr("Sidebar") }[name], [picker, text], { explicit, reset: explicit && !required ? () => set("/theme/" + name, undefined) : null });
    };
    return [
      this.section("site:general", "Web", this.grid(
        this.row(tr("Name"), this.text("site:title", site.title, value => value && set("/title", value))),
        this.row(tr("Web language"), this.select("site:language", webLanguage(site), [{ value: "en", label: "English" }, { value: "cs", label: "Čeština" }],
        value => set("/language", value, tr("Change the web language"))), { explicit: Object.hasOwn(site, "language"), title: tr("The language of messages, numbers and dates that the web adds by itself. Your own texts are not translated.") }),
      this.row(tr("Home page"), this.select("site:default", site.defaultPage, this.env.index.pages.map(p => ({ value: p.id, label: p.page.title })), value => set("/defaultPage", value))),
        this.row(tr("Brand"), this.text("site:brand", site.frame.brand, value => value && set("/frame/brand", value))),
        this.row(tr("Subtitle"), this.text("site:caption", site.frame.caption, value => value && set("/frame/caption", value))),
        this.row(tr("Source badge"), this.text("site:badge", site.frame.providerBadge, value => value && set("/frame/providerBadge", value))))),
      this.section("site:theme", tr("Theme"), this.grid(
        ["accent", "canvas", "surface", "ink", "sidebar"].map(color),
        this.row(tr("Density"), this.select("site:density", site.theme.density ?? "", [{ value: "", label: tr("(default: compact)") }, { value: "standard", label: "standard" }, { value: "compact", label: "compact" }], value => set("/theme/density", value || undefined)), { explicit: Object.hasOwn(site.theme, "density") }),
        this.row(tr("Page header"), this.select("site:header", site.theme.header ?? "", [{ value: "", label: tr("(default: none)") }, ...app.contracts.schema.$defs.headerMode.enum.map(value => ({ value, label: value }))], value => set("/theme/header", value || undefined)), { explicit: Object.hasOwn(site.theme, "header") }))),
      this.section("site:nav", tr("Navigation"), h("div", { class: "ins-grid" }, h("div", { class: "list-editor" }, site.navigation.map((item, i) => h("div", { class: "list-item" },
        this.text("nav:" + i, item.label, label => label && set("/navigation/" + i + "/label", label)),
        h("span", { class: "tools" },
          this.select("nav:icon:" + i, item.icon, app.contracts.schema.$defs.site.properties.navigation.items.properties.icon.enum.map(value => ({ value, label: value })), value => set("/navigation/" + i + "/icon", value)),
          h("button", { type: "button", class: "icon-btn", title: tr("Move up"), disabled: i === 0, onclick: () => app.run({ label: tr("Change the navigation order"), operations: [{ file: SITE, op: "move", from: "/navigation/" + i, path: "/navigation/" + (i - 1) }] }) }, icon("arrowUp", 14)),
          h("button", { type: "button", class: "icon-btn", title: tr("Remove from the navigation"), disabled: site.navigation.length === 1, onclick: () => set("/navigation/" + i, undefined) }, icon("delete", 14)))))))),
      this.section("site:displays", tr("Displays"), this.#displays(site)),
      this.section("site:components", tr("Component names"), this.grid(h("p", { class: "full inherited" }, tr("{0} component has a name or a room in this web. Edit it in the Components panel.|{0} components have a name or a room in this web. Edit them in the Components panel.", Object.keys(site.components ?? {}).length))))
    ];
  }

  // Displays offered on the View tab. The first change writes the whole list,
  // so the project stops depending on the defaults.
  #displays(site) {
    const app = this.app;
    const displays = displaysOf(site);
    const commit = (next, label = tr("Edit displays")) => app.run({ ...app.commands.setValue(SITE, "/displays", next, label), coalesce: undefined });
    const change = (i, values) => commit(displays.map((display, j) => j === i ? { ...display, ...values } : display));
    const limits = { min: MIN_DISPLAY, max: MAX_DISPLAY, step: 1 };
    // An unusable number changes nothing, so the field has to be put back here.
    const size = (i, name, title) => {
      const value = displays[i][name];
      const input = this.number("display:" + name + ":" + i, value, next => {
        const valid = displaySize(next, value);
        input.value = valid;
        if (valid !== value) change(i, { [name]: valid });
      }, limits);
      input.title = title;
      input.setAttribute("aria-label", title + " – " + displays[i].label);
      return input;
    };
    return this.grid(
      h("p", { class: "full inherited" }, tr("The size of the visible page area in the browser of the device, in CSS pixels. It is usually smaller than the display resolution: it is divided by the system scale and reduced by the browser bars.")),
      h("div", { class: "list-editor" }, displays.map((display, i) => h("div", { class: "display-item" },
        this.text("display:label:" + i, display.label, label => label && change(i, { label })),
        this.select("display:kind:" + i, display.kind, DISPLAY_KINDS.map(kind => ({ value: kind.id, label: kind.label })), kind => change(i, { kind })),
        h("div", { class: "display-row" }, size(i, "width", tr("Width")), "×", size(i, "height", tr("Height")), "px",
          h("span", { class: "tools" },
            h("button", { type: "button", class: "icon-btn", title: tr("Show {0}", display.label), onclick: () => app.setDisplay(display.id) }, icon(display.kind, 14)),
            h("button", { type: "button", class: "icon-btn", title: tr("Move up"), disabled: i === 0, onclick: () => commit(displays.map((item, j) => j === i - 1 ? display : j === i ? displays[i - 1] : item)) }, icon("arrowUp", 14)),
            h("button", { type: "button", class: "icon-btn", title: tr("Remove the display"), disabled: displays.length === 1, onclick: () => commit(displays.filter((_, j) => j !== i), tr("Remove the display")) }, icon("delete", 14)))))),
        h("div", { class: "display-actions" },
          h("button", { type: "button", class: "btn small", onclick: () => commit([...displays, newDisplay(displays)], tr("Add a display")) }, icon("plus", 14), tr("Add a display")),
          displays === DEFAULT_DISPLAYS ? null : h("button", { type: "button", class: "btn small", onclick: () => commit(undefined, tr("Restore the default displays")) }, icon("reset", 14), tr("Defaults")))));
  }

  #widgetDefinition(doc) {
    const app = this.app;
    const widget = app.env.index.widgets.get(doc.qualified);
    const definition = widget.definition;
    const base = widget.pointer;
    const set = (path, value, label = tr("Edit the widget")) => app.run(app.commands.setValue(widget.path, base + path, value, label));
    this.title.replaceChildren(icon("widget"), h("span", {}, definition.title ?? widget.name), h("span", { class: "sub" }, "· " + doc.qualified));
    const usages = app.env.index.roots().flatMap(root => [...app.env.index.nodesIn(root.file)]).filter(entry => entry.node.type === "widget" && entry.node.widget === doc.qualified).length;
    const representations = app.contracts.representations();
    const profiles = [...app.env.catalog.profiles.keys()];
    const out = [
      h("div", { class: "ins-banner" }, icon("info", 14), h("span", {}, tr("{0}Instances in this project: {1}.", widget.path.startsWith("shared:") ? tr("Shared widget library, file {0} in the library folder. ", widget.path.slice(7)) : tr("Project library, file {0}. ", widget.path), usages))),
      this.section("widget:general", "Widget", this.grid(
        this.row(tr("Name"), this.text("w:title", definition.title ?? "", value => set("/title", value || undefined))),
        this.row(tr("Name##identifier"), h("span", { style: { display: "flex", gap: "6px", alignItems: "center" } }, h("code", {}, widget.name),
          h("button", { type: "button", class: "btn small", onclick: () => app.left.renameWidget(doc.qualified) }, tr("Rename…")))),
        this.row(tr("Representation"), this.select("w:repr", definition.representation ?? "", [{ value: "", label: tr("(not specified)") }, ...representations.map(value => ({ value, label: value }))], value => set("/representation", value || undefined))))),
      this.section("widget:inputs", tr("Inputs"), this.grid(
        Object.entries(definition.inputs ?? {}).map(([key, input]) => this.row(key, h("span", { style: { display: "flex", gap: "4px", flex: 1 } },
          this.select("w:in:" + key, input.type, ["component", "string", "number", "boolean"].map(value => ({ value, label: typeName(value) })), type => set("/inputs/" + key, type === "component" ? { type, profile: profiles[0] ?? "light" } : { type })),
          input.type === "component" ? this.select("w:inp:" + key, input.profile, profiles.map(value => ({ value, label: app.env.catalog.profile(value).title })), profile => set("/inputs/" + key + "/profile", profile)) : null,
          h("button", { type: "button", class: "icon-btn", title: tr("Delete the input"), onclick: () => set("/inputs/" + key, undefined) }, icon("delete", 14))))),
        h("div", { class: "full" }, h("button", {
          type: "button", class: "btn small", onclick: async () => {
            const key = await prompt(tr("New widget input"), tr("Input name"), "label", { validate: value => /^[a-z][a-zA-Z0-9]*$/.test(value) && !definition.inputs?.[value] ? null : tr("The name is invalid or already used.") });
            if (key) app.run(app.commands.addWidgetInput(widget.path, key, { type: "string" }));
          }
        }, icon("plus", 14), tr("Add an input"))))),
      this.section("widget:sample", tr("Sample data in the design"), this.grid(
        Object.entries(definition.inputs ?? {}).map(([key, input]) => this.row(key, input.type === "component" ?
          this.select("w:sample:" + key, "@" + doc.sample[key], this.deviceOptions(input.profile), raw => { doc.sample[key] = raw.slice(1); app.render(); }) :
          this.text("w:sample:" + key, String(doc.sample[key] ?? ""), value => { doc.sample[key] = input.type === "number" ? Number(value) : input.type === "boolean" ? value === "true" : value; app.render(); }))),
        h("p", { class: "full inherited" }, tr("Sample data is not saved; it only serves to draw the widget in the design."))))
    ];
    if (definition.events) {
      out.push(this.section("widget:events", tr("Events"), this.grid(Object.entries(definition.events).map(([name, event]) => this.row(name, h("span", {}, typeName(event.type) + (event.profile ? " (" + event.profile + ")" : "")))))));
    }
    return out;
  }
}

function without(object, key) {
  const copy = { ...object };
  delete copy[key];
  return copy;
}

function renameKey(object, from, to) {
  if (!to || to === from || Object.hasOwn(object, to)) return object;
  return Object.fromEntries(Object.entries(object).map(([key, value]) => [key === from ? to : key, value]));
}

function newCaseKey(cases = {}, stem) {
  for (const candidate of ["true", "false"]) if (!Object.hasOwn(cases, candidate)) return candidate;
  let i = 1;
  while (Object.hasOwn(cases, stem + i)) i++;
  return stem + i;
}

function parseLoose(text) {
  try {
    return JSON.parse(text);
  } catch {
    return text;
  }
}

export { get };
