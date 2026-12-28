// Simulation over a real takt-export catalog. It knows nothing about
// profiles: values come from the member types and ranges of the catalog,
// writes follow the access rules, and a command whose parameters share a
// name with readable properties sets them. Used by the Designer preview and
// by the standalone Runtime when it shows an edited project.

import { tr } from "./i18n.js";

const pause = delay => new Promise(resolve => setTimeout(resolve, delay));
const kinds = { bool: "boolean", integer: "number", real: "number", number: "number", duration: "number" };

// Compact web bindings (TKBIND.JS) leave out nulls and empty options.
function contractValue(value) {
  return { ...value, options: value.options ?? [], logicalType: value.type, type: kinds[value.type] ?? "string" };
}

function commandParameters(parameters = []) {
  return Object.fromEntries(parameters.map(value => [value.name, contractValue(value)]));
}

function signature(parameters) {
  return Object.fromEntries(Object.entries(parameters).map(([name, value]) => [name, value.type]));
}

function forWeb(entity) {
  return !Array.isArray(entity.clients) || entity.clients.includes("web");
}

function contractComponents(catalog) {
  if (!catalog) return [];
  // Entities limited to other clients (Clients = "ha", D-100) are neither
  // shown nor offered on the web. Catalogs without the field are for all.
  const entities = catalog.instances.flatMap(instance => instance.entities.filter(forWeb).map(entity => {
    const definition = catalog.contracts[entity.contractId];
    if (!definition) throw new Error(tr("The definition of contract {0} is missing", entity.contractId));
    const commandDetails = Object.fromEntries(Object.entries(entity.commands ?? {}).map(([name, command]) => [name, {
      parameters: commandParameters(command.parameters),
      commandId: command.commandId, direct: command.direct,
      write: command.binding === "method" ? null : definition.commands?.[name]?.write
    }]));
    return {
      id: "contract:" + encodeURIComponent(instance.id) + ":" + entity.key,
      instanceId: instance.id, entityKey: entity.key, contractId: entity.contractId,
      deviceId: instance.deviceId, area: instance.area, features: entity.features ?? [], deviceClass: entity.deviceClass ?? null,
      path: entity.key && entity.key !== "main" ? instance.path + "." + entity.key : instance.path,
      profile: entity.contractId, profileTitle: definition.name ?? definition.attribute,
      catalogName: entity.name, description: entity.description,
      properties: Object.fromEntries(Object.entries(entity.properties ?? {}).map(([name, property]) => [name, {
        ...contractValue(property.value), period: property.period, writable: property.access === "readWrite",
        placement: property.placement, writeCommand: property.writeCommand, direct: property.direct
      }])),
      commands: Object.fromEntries(Object.entries(commandDetails).map(([name, command]) => [name, signature(command.parameters)])),
      commandDetails
    };
  }));
  const groups = (catalog.groups ?? []).map(group => {
    const commandDetails = Object.fromEntries(group.commands.map(command => [
      [command.contractId, command.entityKey, command.name].join(":"),
      { ...command, parameters: commandParameters(command.parameters) }
    ]));
    return { id: "group:" + encodeURIComponent(group.id), path: group.id, area: group.area,
      profile: "takt-group", profileTitle: tr("Groups"), catalogName: group.name, members: group.members,
      properties: {}, commands: Object.fromEntries(Object.entries(commandDetails).map(([name, command]) => [name, signature(command.parameters)])),
      commandDetails };
  });
  return [...entities, ...groups];
}

export function readCatalog(catalog) {
  if (catalog?.schema !== "takt-export" || catalog.schemaVersion !== 1) {
    throw new Error(tr("Unsupported component catalog (takt-export version 1 expected)."));
  }
  const legacy = catalog.devices
    .filter(device => device.web)
    .map(device => {
      // Catalogs written before the rename from roles to members still parse.
      const members = (device.members ?? device.roles ?? []).map(member => ({ ...member, name: member.name ?? member.role }));
      const properties = {};
      const commands = {};
      for (const member of members) {
        if (member.kind === "command") {
          commands[member.name] = Object.fromEntries((member.parameters ?? []).map(p => [p.name, kinds[p.value] ?? "string"]));
        } else {
          properties[member.name] = {
            type: kinds[member.value] ?? "string", writable: member.kind === "control" && member.write,
            unit: member.unit, min: member.min, max: member.max
          };
        }
      }
      return { id: device.web.id, path: device.path, type: device.type, profile: device.profile, catalogName: device.web.name, properties, commands };
    });
  return [...legacy, ...contractComponents(catalog.contractCatalog)];
}

export class CatalogProvider {
  constructor(devices, components = {}) {
    this.devices = new Map();
    devices.forEach((device, index) => {
      const overlay = components[device.id] ?? {};
      const values = {};
      // Booleans of one device start apart (a blind never opens and closes at once).
      Object.entries(device.properties).forEach(([name, property], order) => { values[name] = initial(property, index + order); });
      this.devices.set(device.id, {
        id: device.id, path: device.path, profile: device.profile,
        name: overlay.name ?? device.catalogName ?? device.path,
        group: overlay.group ?? device.area ?? null, contract: device, values
      });
    });
    this.listeners = new Set();
    this.tail = Promise.resolve();
    this.simulation = "normal";
  }

  setSimulation(mode) {
    this.simulation = mode;
    this.stale = mode === "stale" ? new Map([...this.devices].map(([id, device]) => [id, { ...device.values }])) : null;
    for (const listener of this.listeners) listener({});
  }

  component(id) {
    return this.devices.get(id);
  }

  query(criteria = {}) {
    return [...this.devices.values()].filter(device =>
      (!criteria.profile || device.profile === criteria.profile) &&
      (!criteria.path || device.path === criteria.path || device.path.startsWith(criteria.path + "[") || device.path.startsWith(criteria.path + ".")) &&
      (!criteria.group || device.group === criteria.group) &&
      (!criteria.ids || criteria.ids.includes(device.id)));
  }

  read(id, property) {
    const device = this.devices.get(id);
    if (!device || !Object.hasOwn(device.values, property)) throw new Error(tr("Invalid binding {0}.{1}", id, property));
    if (this.simulation === "offline") return undefined;
    return this.stale ? this.stale.get(id)[property] : device.values[property];
  }

  subscribe(listener) {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  update(device, values) {
    const properties = Object.keys(values).filter(key => !Object.is(values[key], device.values[key]));
    if (!properties.length) return;
    Object.assign(device.values, values);
    for (const listener of this.listeners) listener({ device: device.id, properties });
  }

  dispatch(action) {
    const result = this.tail.then(async () => {
      const mode = this.simulation;
      await pause(mode === "slow" ? 1600 : 120);
      if (mode === "offline") return { outcome: "rejected", message: tr("Simulated communication failure") };
      if (mode === "rejected") return { outcome: "rejected", message: tr("Simulated command rejection") };
      const device = this.devices.get(action.device);
      if (!device) return { outcome: "rejected", message: tr("Unknown component") };
      return this.execute(device, action);
    });
    this.tail = result.catch(() => {});
    return result;
  }

  execute(device, action) {
    const rejected = message => ({ outcome: "rejected", message });
    if (action.kind === "write") {
      const property = device.contract.properties[action.property];
      if (!property?.writable) return rejected(tr("The property cannot be written"));
      if (!valid(property, action.value)) return rejected(tr("Value out of range"));
      this.update(device, { [action.property]: action.value });
      return { outcome: "accepted" };
    }
    if (action.kind !== "command") return rejected(tr("Unsupported action"));
    const signature = device.contract.commands[action.command];
    if (!signature) return rejected(tr("Unknown command"));
    const detail = device.contract.commandDetails?.[action.command];
    if (detail) {
      if (Object.keys(action.args ?? {}).length !== Object.keys(detail.parameters).length ||
          Object.entries(detail.parameters).some(([name, parameter]) => !valid(parameter, action.args?.[name]))) {
        return rejected(tr("Invalid command parameters"));
      }
      if (device.contract.members) {
        const targets = device.contract.members.map(id => this.devices.get("contract:" + encodeURIComponent(id) + ":" + detail.entityKey));
        if (targets.some(target => target?.contract.contractId !== detail.contractId ||
            !Object.hasOwn(target.contract.commands, detail.name))) return rejected(tr("Invalid group member"));
        for (const target of targets) this.execute(target, { ...action, command: detail.name });
      } else if (detail.write) {
        const value = detail.write.parameter ? action.args[detail.write.parameter] : detail.write.value;
        this.update(device, { [detail.write.property]: value });
      }
      return { outcome: "accepted" };
    }
    const changes = {};
    for (const [name, type] of Object.entries(signature)) {
      const value = action.args?.[name];
      if (typeof value !== type) return rejected(tr("Invalid parameter {0}", name));
      if (Object.hasOwn(device.values, name)) changes[name] = value;
    }
    this.update(device, changes);
    return { outcome: "accepted" };
  }
}

function initial(property, index) {
  if (property.type === "boolean") return index % 4 === 0;
  if (property.logicalType === "enum") return property.options[0]?.code;
  if (property.logicalType === "time") return "00:00:00";
  if (property.logicalType === "date") return "1970-01-01";
  if (property.logicalType === "datetime") return "1970-01-01T00:00:00";
  if (property.type === "number") {
    const min = property.min ?? 0, max = property.max ?? 100;
    if (property.logicalType) return Math.max(min, Math.min(0, max));
    return Math.round(min + ((index * 37) % 101) / 100 * (max - min));
  }
  return "";
}

function valid(property, value) {
  if (typeof value !== property.type) return false;
  if (property.logicalType === "enum") return property.options.some(option => option.code === value);
  if (property.type === "number" && (!Number.isFinite(value) ||
      (property.logicalType === "integer" || property.logicalType === "duration" ||
        ["byte", "sbyte", "short", "ushort", "int", "uint"].includes(property.taktType)) && !Number.isInteger(value))) return false;
  if (property.type !== "number") return true;
  return (property.min === null || property.min === undefined || value >= property.min) &&
    (property.max === null || property.max === undefined || value <= property.max);
}
