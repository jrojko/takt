// Logical component catalog as the Designer sees it. Source: the
// takt-export catalog written by the Takt compiler into the project's output
// folder (<output>/<name>.export.json). Only devices exported for the web
// are usable. Display names and room groups come from the web model
// (site.components) until the catalog provides them.

import { readCatalog } from "../../../runtime/catalog-provider.js";
import { profileAccepts } from "../../../runtime/model.js";
import { locale, tr } from "../i18n.js";

export { profileAccepts };

const profileTitles = { light: tr("Lights"), cover: tr("Blinds") };

// Fields every collection item offers to {"ref": "item"} bindings.
export const itemFields = {
  id: "component",
  name: "string",
  group: "string",
  path: "string",
  profile: "string"
};

export class Catalog {
  static fromExport(json, components) {
    return new Catalog(readCatalog(json), components, json);
  }

  constructor(devices, components = {}, source = null) {
    this.source = source;
    this.devices = devices.map(device => {
      const overlay = components?.[device.id] ?? {};
      return {
        ...device,
        name: overlay.name ?? device.catalogName ?? device.path,
        named: Boolean(overlay.name ?? device.catalogName),
        group: overlay.group ?? device.area ?? null
      };
    });
    this.byId = new Map(this.devices.map(device => [device.id, device]));
    this.profiles = new Map();
    for (const device of this.devices) {
      if (!this.profiles.has(device.profile)) {
        this.profiles.set(device.profile, {
          profile: device.profile,
          title: device.profileTitle ?? profileTitles[device.profile] ?? device.profile,
          devices: [],
          properties: device.properties,
          commands: device.commands
        });
      }
      this.profiles.get(device.profile).devices.push(device);
    }
    // A device class narrows a contract ("takt.cover#garage" has fewer
    // properties than the blinds): widget inputs may name one.
    this.classProfiles = new Map();
    for (const device of this.devices) {
      if (!device.deviceClass || !device.contractId) continue;
      const key = device.profile + "#" + device.deviceClass;
      if (!this.classProfiles.has(key)) {
        const base = this.profiles.get(device.profile);
        this.classProfiles.set(key, { profile: key, title: base.title + " · " + device.deviceClass, devices: [], properties: device.properties, commands: device.commands });
      }
      this.classProfiles.get(key).devices.push(device);
    }
    for (const profile of [...this.profiles.values(), ...this.classProfiles.values()]) {
      if (!profile.devices[0].contractId && !profile.devices[0].members) continue;
      profile.properties = Object.fromEntries(Object.entries(profile.properties)
        .filter(([name, value]) => profile.devices.every(device => device.properties[name]?.type === value.type))
        .map(([name, value]) => [name, { ...value, writable: profile.devices.every(device => device.properties[name].writable) }]));
      profile.commands = Object.fromEntries(Object.entries(profile.commands).filter(([name, value]) =>
        profile.devices.every(device => JSON.stringify(device.commands[name]) === JSON.stringify(value))));
    }
  }

  get empty() {
    return this.devices.length === 0;
  }

  device(id) {
    return typeof id === "string" ? this.byId.get(id) : undefined;
  }

  profile(name) {
    return this.profiles.get(name) ?? this.classProfiles.get(name);
  }

  // Same selection rules as the Runtime's collection query.
  query(criteria = {}) {
    return this.devices.filter(device =>
      (!criteria.profile || profileAccepts(criteria.profile, device.profile, device.deviceClass)) &&
      (!criteria.path || device.path === criteria.path || device.path.startsWith(criteria.path + "[") || device.path.startsWith(criteria.path + ".")) &&
      (!criteria.group || device.group === criteria.group) &&
      (!criteria.ids || criteria.ids.includes(device.id)));
  }

  // Entities with the given key on the contract instances of the devices.
  siblings(devices, key) {
    return devices.map(device => device.instanceId === undefined ? undefined :
      this.byId.get("contract:" + encodeURIComponent(device.instanceId) + ":" + key)).filter(Boolean);
  }

  // Entity keys found next to the devices of a profile, with their profile
  // (null when the instances disagree).
  siblingKeys(profile) {
    const devices = this.query({ profile }).filter(device => device.instanceId !== undefined);
    const own = new Set(devices.map(device => device.entityKey));
    const instances = new Set(devices.map(device => device.instanceId));
    const keys = new Map();
    for (const device of this.devices) {
      if (!instances.has(device.instanceId) || own.has(device.entityKey) || !device.entityKey) continue;
      keys.set(device.entityKey, keys.has(device.entityKey) && keys.get(device.entityKey) !== device.profile ? null : device.profile);
    }
    return [...keys].sort((a, b) => a[0].localeCompare(b[0]));
  }

  // Device classes the catalog has for a profile ("garage" for takt.cover).
  deviceClasses(profile) {
    return [...new Set(this.query({ profile }).map(device => device.deviceClass).filter(Boolean))].sort();
  }

  groups(profile) {
    return [...new Set(this.query({ profile }).map(device => device.group).filter(Boolean))].sort((a, b) => a.localeCompare(b, locale()));
  }

  // Declarations that hold device arrays, e.g. "Dum.svetla" (for collections).
  declarations() {
    const result = new Map();
    for (const device of this.devices) {
      const match = /^(.*)\[\d+\]$/.exec(device.path);
      if (!match) continue;
      if (!result.has(match[1])) result.set(match[1], { path: match[1], profile: device.profile, count: 0 });
      result.get(match[1]).count++;
    }
    return [...result.values()];
  }

  search(text, profile) {
    const term = normalize(text.trim());
    return this.devices.filter(device => (!profile || profileAccepts(profile, device.profile, device.deviceClass)) &&
      (!term || normalize(device.name + " " + device.id + " " + device.path + " " + (device.group ?? "")).includes(term)));
  }

  // Hierarchy of logical paths: Dum > svetla > [0].
  tree(devices = this.devices) {
    const root = { name: "", children: new Map(), devices: [] };
    for (const device of devices) {
      const parts = device.path.replace(/\[(\d+)\]/g, ".[$1]").split(".");
      parts.pop();
      let node = root;
      for (const part of parts) {
        if (!node.children.has(part)) node.children.set(part, { name: part, children: new Map(), devices: [] });
        node = node.children.get(part);
      }
      node.devices.push(device);
    }
    return root;
  }
}

export function normalize(value) {
  return value.normalize("NFD").replace(/\p{Diacritic}/gu, "").toLowerCase();
}
