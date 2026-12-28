import { tr } from "./i18n.js";

const rooms = ["Obývací pokoj", "Kuchyň", "Ložnice", "Pracovna", "Chodba", "Vstup", "Koupelna", "Terasa", "Garáž", "Technická místnost"];
const zones = ["Trávník u domu", "Předzahrádka", "Živý plot", "Terasa", "Záhon východ", "Záhon západ", "Ovocný sad", "Skleník", "Pás u garáže"];
const numbered = (prefix, index) => prefix + "-" + String(index + 1).padStart(2, "0");

export function mockDevices() {
  const lights = Array.from({ length: 60 }, (_, i) => {
    const group = rooms[i % rooms.length];
    const variant = ["Hlavní", "Strop", "Bodové", "Nástěnné", "Nepřímé", "Servisní"][Math.floor(i / rooms.length)];
    return { id: numbered("light", i), profile: "light", group, name: group + " · " + variant, values: { on: i % 4 === 0 } };
  });
  const blinds = Array.from({ length: 30 }, (_, i) => {
    const group = rooms[i % rooms.length];
    const orientation = ["Jih", "Východ", "Západ"][Math.floor(i / rooms.length)];
    return {
      id: numbered("blind", i), profile: "cover", group, name: group + " · " + orientation,
      values: { position: i === 0 ? 64 : ((i + 1) * 13) % 101, tilt: 42, moving: false }
    };
  });
  const irrigation = zones.map((name, i) => ({
    id: numbered("zone", i), profile: "irrigation", name,
    values: { enabled: i < 7, start: "06:" + String(i * 5).padStart(2, "0"), duration: 12 + i, running: i === 2 }
  }));
  return [...lights, ...blinds, ...irrigation,
    { id: "tank", profile: "tank", name: "Nádrž", values: { level: 76 } },
    { id: "weather", profile: "weather", name: "Meteostanice", values: { rain: 1.8 } },
    { id: "solar", profile: "solar", name: "Fotovoltaika", values: { power: 3.6 } },
    { id: "meter", profile: "meter", name: "Dům", values: { power: 1.2 } },
    { id: "battery", profile: "battery", name: "Baterie", values: { charge: 72, charging: true } }
  ];
}

const writable = {
  light: { on: value => typeof value === "boolean" },
  cover: { tilt: percent },
  irrigation: {
    enabled: value => typeof value === "boolean",
    start: value => typeof value === "string" && /^(?:[01]\d|2[0-3]):[0-5]\d$/.test(value),
    duration: value => Number.isInteger(value) && value >= 1 && value <= 60
  }
};

export const mockCommands = {
  cover: { open: {}, close: {}, stop: {}, set_position: { position: "number", tilt: "number" } },
  battery: { toggle_charge: {} }
};

export function mockContract(device) {
  return {
    properties: Object.fromEntries(Object.entries(device.values).map(([property, value]) => [
      property, { type: typeof value, writable: Object.hasOwn(writable[device.profile] ?? {}, property) }
    ])),
    commands: mockCommands[device.profile] ?? {}
  };
}

function percent(value) {
  return typeof value === "number" && value >= 0 && value <= 100;
}

const pause = delay => new Promise(resolve => setTimeout(resolve, delay));

export class MockProvider {
  constructor(devices = mockDevices()) {
    this.devices = new Map(devices.map(device => [device.id, { ...device, values: { ...device.values } }]));
    if (this.devices.size !== devices.length) throw new Error(tr("Duplicate identifier of a simulated component."));
    this.listeners = new Set();
    this.moves = new Map();
    this.tail = Promise.resolve();
    this.simulation = "normal";
  }

  setSimulation(mode) {
    this.simulation = mode;
    this.stale = mode === "stale" ?
      new Map(Array.from(this.devices, ([id, device]) => [id, { ...device.values }])) : null;
    for (const listener of this.listeners) listener({});
  }

  component(id) {
    return this.devices.get(id);
  }

  query(criteria) {
    return Array.from(this.devices.values()).filter(device =>
      (!criteria.profile || device.profile === criteria.profile) &&
      (!criteria.path || device.path?.startsWith(criteria.path)) &&
      (!criteria.group || device.group === criteria.group) &&
      (!criteria.ids || criteria.ids.includes(device.id)));
  }

  read(deviceId, property) {
    const device = this.component(deviceId);
    if (!device || !Object.hasOwn(device.values, property)) throw new Error(tr("Invalid binding {0}.{1}", deviceId, property));
    if (this.simulation === "offline") return undefined;
    return this.stale ? this.stale.get(deviceId)[property] : device.values[property];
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
      await pause(mode === "slow" ? 1400 : 125);
      if (mode === "offline" || mode === "rejected") {
        return { outcome: "rejected", message: mode === "offline" ? tr("Simulated communication failure") : tr("Simulated command rejection") };
      }
      const device = this.component(action.device);
      if (!device) return { outcome: "rejected", message: tr("Unknown device") };
      return this.execute(device, action);
    });
    this.tail = result.catch(() => {});
    return result;
  }

  execute(device, action) {
    const accepted = { outcome: "accepted" };
    const rejected = { outcome: "rejected", message: tr("Unsupported command or value") };
    if (action.kind === "write" && writable[device.profile]?.[action.property]?.(action.value)) {
      this.update(device, { [action.property]: action.value });
      return accepted;
    }
    if (action.kind !== "command") return rejected;
    if (device.profile === "battery" && action.command === "toggle_charge") {
      this.update(device, { charging: !device.values.charging });
      return accepted;
    }
    if (device.profile !== "cover") return rejected;
    const { position, tilt } = action.args;
    switch (action.command) {
      case "stop":
        clearInterval(this.moves.get(device.id));
        this.moves.delete(device.id);
        this.update(device, { moving: false });
        return accepted;
      case "open":
        this.move(device, 100);
        return accepted;
      case "close":
        this.move(device, 0);
        return accepted;
      case "set_position":
        if (!percent(position) || !percent(tilt)) return rejected;
        this.update(device, { tilt });
        this.move(device, position);
        return accepted;
      default:
        return rejected;
    }
  }

  move(device, target) {
    clearInterval(this.moves.get(device.id));
    this.moves.delete(device.id);
    this.update(device, { moving: device.values.position !== target });
    if (!device.values.moving) return;
    const timer = setInterval(() => {
      const remaining = target - device.values.position;
      if (Math.abs(remaining) <= 4) {
        clearInterval(timer);
        this.moves.delete(device.id);
        this.update(device, { position: target, moving: false });
      } else {
        this.update(device, { position: device.values.position + Math.sign(remaining) * 4 });
      }
    }, 75);
    this.moves.set(device.id, timer);
  }
}
