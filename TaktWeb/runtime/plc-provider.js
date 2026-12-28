import { CatalogProvider, readCatalog } from "./catalog-provider.js";
import { tr } from "./i18n.js";

const integers = new Set(["SINT", "USINT", "BYTE", "INT", "UINT", "WORD", "DINT", "UDINT", "DWORD"]);
const storage = {
  SINT: "getInt8", USINT: "getUint8", BYTE: "getUint8", BOOL: "getUint8",
  INT: "getInt16", UINT: "getUint16", WORD: "getUint16",
  DINT: "getInt32", UDINT: "getUint32", DWORD: "getUint32", REAL: "getFloat32", LREAL: "getFloat64",
  TIME: "getInt32", TIME_OF_DAY: "getUint32", TOD: "getUint32", DATE: "getFloat64", DATE_AND_TIME: "getFloat64", DT: "getFloat64"
};
const widths = { getUint8: 1, getInt8: 1, getUint16: 2, getInt16: 2, getUint32: 4, getInt32: 4, getFloat32: 4, getFloat64: 8 };
const localTime = /^\d{2}:\d{2}:\d{2}(?:\.\d{3})?$/;
const localDate = /^\d{4}-\d{2}-\d{2}$/;
const pause = delay => new Promise(resolve => setTimeout(resolve, delay));

function readPage(text) {
  if (!/<PAGE(?:\s|>)/i.test(text)) throw new Error(tr("Foxtrot did not return the data page."));
  const inputs = new Map(), data = new Map();
  for (const match of text.matchAll(/<(INPUT|DATA)\b([^>]*)>/gi)) {
    const attributes = new Map([...match[2].matchAll(/\b(NAME|VALUE)\s*=\s*"([^"]*)"/gi)].map(m => [m[1].toUpperCase(), m[2]]));
    if (attributes.has("NAME") && attributes.has("VALUE")) {
      (match[1].toUpperCase() === "DATA" ? data : inputs).set(attributes.get("NAME"), attributes.get("VALUE"));
    }
  }
  return { inputs, data };
}

function unsigned(page, field, limit) {
  const text = page.inputs.get(field);
  if (text === undefined || !/^\d+$/.test(text) || Number(text) > limit) throw new Error(tr("Invalid response from the PLC."));
  return Number(text);
}

function isoDate(ms, dateOnly = false) {
  const instant = new Date(ms);
  if (!Number.isFinite(instant.getTime()) || instant.getUTCFullYear() < 1 || instant.getUTCFullYear() > 9999) return undefined;
  const iso = instant.toISOString();
  if (dateOnly) return ms % 86_400_000 === 0 ? iso.slice(0, 10) : undefined;
  return iso.slice(0, ms % 1000 === 0 ? 19 : 23);
}

export function decodeContractValue(view, at, member, placement, characterMap) {
  const kind = member.logicalType;
  if (kind === "string") {
    if (at + placement.size > view.byteLength) return undefined;
    const bytes = new Uint8Array(view.buffer, view.byteOffset + at, placement.size);
    const end = bytes.indexOf(0);
    if (end < 0) return undefined;
    const text = bytes.subarray(0, end);
    try {
      if (!characterMap) return new TextDecoder("utf-8", { fatal: true }).decode(text);
      const characters = Array.from(text, byte => characterMap[byte]);
      return characters.some(c => c === null || c === undefined) ? undefined : characters.join("");
    } catch { return undefined; }
  }
  const reader = storage[placement.type];
  if (!reader || at + widths[reader] > view.byteLength) return undefined;
  const number = view[reader](at, true);
  if (!Number.isFinite(number)) return undefined;
  if (placement.type === "BOOL") return Boolean(number & 1 << placement.bit);
  if (kind === "enum") return member.options.find(option => option.value === number)?.code;
  if (kind === "time") return number >= 0 && number < 86_400_000 ? isoDate(number).slice(11) : undefined;
  if (kind === "date" || kind === "datetime") return isoDate(Math.round(number * 1000), kind === "date");
  return number;
}

export function encodeContractValue(parameter, value) {
  const invalid = () => { throw new Error(tr("Invalid value of {0}", parameter.name ?? tr("the parameter"))); };
  const kind = parameter.logicalType;
  if (kind === "enum") {
    const selected = parameter.options.find(option => option.code === value);
    if (!selected) invalid();
    return [selected.value];
  }
  if (kind === "bool") {
    if (typeof value !== "boolean") invalid();
    return [Number(value)];
  }
  if (kind === "string") invalid();
  if (kind === "time") {
    if (typeof value !== "string" || !localTime.test(value)) invalid();
    const ms = Date.parse("1970-01-01T" + value + "Z");
    if (!Number.isFinite(ms) || ms < 0 || ms >= 86_400_000) invalid();
    return [ms];
  }
  if (kind === "date" || kind === "datetime") {
    if (typeof value !== "string") invalid();
    const dateOnly = kind === "date";
    const [day, clock, extra] = value.split("T");
    if (!localDate.test(day) || extra !== undefined || (dateOnly ? clock !== undefined : !localTime.test(clock ?? ""))) invalid();
    const ms = Date.parse(day + "T" + (clock ?? "00:00:00") + "Z");
    const normalized = isoDate(ms, dateOnly);
    if (normalized !== value && normalized + ".000" !== value) invalid();
    return [ms];
  }
  if (typeof value !== "number" || !Number.isFinite(value) ||
      ((kind === "integer" || kind === "duration" || integers.has(parameter.iecType)) && !Number.isInteger(value)) ||
      (parameter.min != null && value < parameter.min) || (parameter.max != null && value > parameter.max)) invalid();
  return [value];
}

const ranges = {
  BOOL: [0, 1], SINT: [-128, 127], USINT: [0, 255], INT: [-32768, 32767], UINT: [0, 65535],
  DINT: [-2147483648, 2147483647], UDINT: [0, 4294967295]
};

// The web server skips a field it cannot read and still writes the others,
// so every value of a direct command is checked against the type of its field.
function directForm(targets, values) {
  return new URLSearchParams(targets.map(({ field, parameter, value }) => {
    const number = parameter === undefined || parameter === null ? value : values[parameter];
    const type = /^__[RY]\d+(?:\.[0-7])?_([A-Z]+)_[iudf]$/.exec(field)?.[1];
    const range = ranges[type];
    if (typeof number !== "number" || !(range ? Number.isInteger(number) && number >= range[0] && number <= range[1]
      : type === "REAL" ? Number.isFinite(Math.fround(number)) : type === "LREAL" && Number.isFinite(number))) {
      throw new Error(tr("Invalid value of field {0}", field));
    }
    const text = String(number);
    return [field, text.includes("e") ? number.toLocaleString("en-US", { useGrouping: false, maximumFractionDigits: 20 }) : text];
  }));
}

// S70 to S73 of the PLC change with every upload (D-107). Read before the
// bindings, so that bindings of an older program are recognized.
export async function readIdentity(base, fetchPage = globalThis.fetch.bind(globalThis)) {
  const response = await fetchPage(new URL("TKRUN.XML", base), { credentials: "same-origin", cache: "no-store",
    headers: { "x-tecomat": "data" }, signal: AbortSignal.timeout(3500) });
  if (!response.ok) throw new Error(tr("Foxtrot answered HTTP {0}", response.status));
  return unsigned(readPage(await response.text()), "__S70_UDINT_u", 0xffffffff);
}

function webComponents(bindings) {
  const contracts = readCatalog({ schema: "takt-export", schemaVersion: 1, devices: [], contractCatalog: bindings.contractCatalog });
  const legacy = bindings.devices.map(device => {
    const properties = {}, commands = {}, commandDetails = {};
    for (const member of device.members) {
      if (member.read) properties[member.name] = {
        type: member.value === "bool" ? "boolean" : "number", logicalType: member.value, iecType: member.type,
        min: member.min, max: member.max, unit: member.unit, writable: member.write, writeCommand: member.command,
        placement: { type: member.type, segment: member.segment, offset: member.offset, bit: member.bit }
      };
      if (member.kind === "command") {
        const parameters = Object.fromEntries((member.parameters ?? []).map(parameter => [parameter.name,
          { ...parameter, logicalType: parameter.value, iecType: parameter.type }]));
        commands[member.name] = Object.fromEntries(Object.entries(parameters).map(([name, p]) => [name, p.value === "bool" ? "boolean" : "number"]));
        commandDetails[member.name] = { parameters, commandId: member.command };
      }
    }
    return { ...device, catalogName: device.name, properties, commands, commandDetails };
  });
  return [...legacy, ...contracts];
}

// Even on plain HTTP (without Web Locks), providers in this page share a
// mailbox. Hold the queue from the first ACK read through the final result.
const mailboxQueues = new Map();

async function queueCommand(origin, send) {
  const prior = mailboxQueues.get(origin) ?? Promise.resolve();
  const current = prior.then(send, send);
  mailboxQueues.set(origin, current);
  try {
    return await current;
  } finally {
    if (mailboxQueues.get(origin) === current) mailboxQueues.delete(origin);
  }
}

export class PlcProvider extends CatalogProvider {
  constructor(bindings, components = {}, { base, fetchPage = globalThis.fetch.bind(globalThis), identity, programChanged } = {}) {
    if (bindings?.schema !== "takt-web" || bindings.schemaVersion !== 1 || !/^[0-9a-f]{8}$/.test(bindings.revision)) {
      throw new Error(tr("Invalid Foxtrot bindings."));
    }
    super(webComponents(bindings), components);
    this.bindings = bindings;
    this.live = true;
    this.connection = tr("Connecting to the PLC");
    this.base = base;
    this.fetchPage = fetchPage;
    this.identity = identity;
    this.programChanged = programChanged;
    this.characterMap = bindings.contractCatalog?.stringBytes;
    this.revision = Number.parseInt(bindings.revision, 16);
    this.segments = bindings.segments.map(segment => ({
      ...segment, last: -Infinity,
      template: bindings.templates.find(template => template.segments.length === 1 && template.segments[0] === segment.name)?.file
    }));
    this.clearValues();
  }

  clearValues() {
    for (const segment of this.segments) {
      segment.mark = undefined;
      segment.last = -Infinity;
    }
    for (const device of this.devices.values()) {
      this.update(device, Object.fromEntries(Object.keys(device.values).map(key => [key, undefined])));
    }
  }

  markUnavailable() {
    this.clearValues();
    this.setConnection(tr("PLC unavailable"));
  }

  setConnection(text) {
    if (this.connection === text) return;
    this.connection = text;
    for (const listener of this.listeners) listener({});
  }

  serial(operation) {
    const run = this.tail.then(operation);
    this.tail = run.catch(() => {});
    return run;
  }

  async request(file, body) {
    const headers = { "x-tecomat": "data" };
    const init = { credentials: "same-origin", cache: "no-store", headers, signal: AbortSignal.timeout(3500) };
    if (body) {
      init.method = "POST";
      init.body = body;
      headers["Content-Type"] = "application/x-www-form-urlencoded";
    }
    const response = await this.fetchPage(new URL(file, this.base), init);
    if (!response.ok) throw new Error(tr("Foxtrot answered HTTP {0}", response.status));
    const page = readPage(await response.text());
    if (unsigned(page, this.bindings.revisionField, 0xffffffff) !== this.revision) {
      this.programChanged?.();
      throw new Error(tr("The catalog revision differs from the program in the PLC."));
    }
    const program = this.bindings.program;
    if (program && this.identity !== undefined && unsigned(page, program.identity, 0xffffffff) !== this.identity) {
      this.programChanged?.();
      throw new Error(tr("Another program was uploaded to the PLC."));
    }
    return page;
  }

  checkRun(page) {
    const program = this.bindings.program;
    if (program && !(unsigned(page, program.run, 255) & program.runMask)) throw new Error(tr("The PLC is not in RUN."));
    return page;
  }

  async refreshSegment(segment, force = false, run) {
    const page = await this.request(segment.template);
    if (run && run !== this.run) return page;
    const text = page.data.get(segment.field);
    if (!text) throw new Error(tr("Data of segment {0} is missing", segment.name));
    const bytes = Uint8Array.from(atob(text), character => character.charCodeAt(0));
    const view = new DataView(bytes.buffer);
    if (bytes.length !== segment.size || view.getUint16(2, true) !== segment.size - 4 || view.getUint16(4, true) !== 0x0201) {
      throw new Error(tr("Invalid length or header of segment {0}", segment.name));
    }
    segment.last = performance.now();
    const mark = view.getUint16(0, true);
    if (!force && segment.mark === mark) return page;
    segment.mark = mark;
    for (const device of this.devices.values()) {
      const values = {};
      for (const [key, property] of Object.entries(device.contract.properties)) {
        const placement = property.placement;
        if (placement?.segment === segment.name) {
          values[key] = decodeContractValue(view, segment.headerSize + placement.offset, property, placement, this.characterMap);
        }
      }
      this.update(device, values);
    }
    return page;
  }

  poll(force = false, run) {
    return this.serial(async () => {
      if (run && run !== this.run) return; // stopped while queued behind a read or a command
      try {
        const now = performance.now();
        for (const segment of this.segments) {
          if (force || now - segment.last >= Math.max(segment.period, 100)) {
            await this.refreshSegment(segment, force, run);
            if (run && run !== this.run) return;
          }
        }
        this.setConnection(tr("Live from the PLC"));
      } catch (error) {
        if (run && run !== this.run) return;
        this.markUnavailable();
        throw error;
      }
    });
  }

  start() {
    if (this.run) return;
    // Each page lifetime owns its timer. Explicit reads and commands are independent.
    const run = {};
    this.run = run;
    const tick = async () => {
      if (run !== this.run) return;
      try { await this.poll(false, run); } catch { /* a later poll can restore the connection */ }
      if (run === this.run) run.timer = setTimeout(tick, 100);
    };
    run.timer = setTimeout(tick, 0);
  }

  stop() {
    if (!this.run) return;
    clearTimeout(this.run.timer);
    this.run = undefined;
  }

  dispatch(action) {
    return this.serial(async () => {
      try {
        const command = this.prepare(action);
        if (command.direct) return await this.writeDirect(command.direct);
        const send = () => this.send(command);
        const locks = globalThis.navigator?.locks;
        return locks ? await locks.request("takt-plc-mailbox", send)
          : await queueCommand(new URL(this.base ?? globalThis.location.href).origin, send);
      } catch (error) {
        return { outcome: "rejected", message: error.message };
      }
    });
  }

  prepare(action) {
    const device = this.devices.get(action.device);
    if (!device) throw new Error(tr("Unknown component."));
    const property = action.kind === "write" && device.contract.properties[action.property];
    const detail = action.kind === "command" && device.contract.commandDetails?.[action.command];
    const id = property ? property.writeCommand : detail?.commandId;
    const direct = property ? property.direct : detail?.direct;
    if (!direct?.length && (!this.bindings.commands || !Number.isInteger(id) || id < 1)) throw new Error(tr("This binding has no PLC command."));
    const argumentsByName = action.args ?? {};
    if (detail && (Object.keys(argumentsByName).length !== Object.keys(detail.parameters).length ||
        Object.keys(detail.parameters).some(name => !Object.hasOwn(argumentsByName, name)))) throw new Error(tr("Invalid command parameters."));
    if (device.contract.contractId === "takt.climate" && action.command === "SetTemperatureRange" && argumentsByName.low > argumentsByName.high) {
      throw new Error(tr("The lower temperature must not be above the upper one."));
    }
    const encoded = property ? [["value", property, encodeContractValue(property, action.value)[0]]]
      : Object.entries(detail.parameters).map(([name, parameter]) => [name, parameter, encodeContractValue(parameter, argumentsByName[name])[0]]);
    if (!direct?.length) return { id, payload: encoded.map(([, , value]) => value) };
    // The dispatcher converts dates to the seconds of the PLC; a direct write does it here.
    return { direct: directForm(direct, Object.fromEntries(encoded.map(([name, parameter, value]) =>
      [name, parameter.logicalType === "date" || parameter.logicalType === "datetime" ? value / 1000 : value]))) };
  }

  // One check of the program, then one POST that reaches the PLC whole between
  // two cycles. No mailbox, no confirmation by the program (D-107).
  async writeDirect(form) {
    const program = this.bindings.program;
    try {
      if (!program || this.identity === undefined) throw new Error(tr("The fingerprint of the program in the PLC is not known."));
      this.checkRun(await this.request(program.template));
    } catch (error) {
      this.markUnavailable();
      return { outcome: "rejected", reason: "unavailable", message: tr("The command was not sent. {0}", error.message) };
    }
    let cycle;
    // A failed POST can still have reached the PLC. Never submit the same action again automatically.
    try {
      cycle = unsigned(this.checkRun(await this.request(program.template, form)), program.cycle, 255);
    } catch (error) {
      this.clearValues();
      this.setConnection(tr("The result of the command is not known"));
      return { outcome: "unknown", message: tr("The result of the command is not known. {0}", error.message) };
    }
    await this.refreshAll(cycle);
    return { outcome: "accepted" };
  }

  // After a direct write the program has to run once before the segments show it.
  async refreshAll(cycle) {
    try {
      for (const segment of this.segments) {
        for (let attempt = 0; attempt < 5; attempt++) {
          const page = await this.refreshSegment(segment, true);
          if (cycle === undefined || unsigned(page, this.bindings.program.cycle, 255) !== cycle) break;
          await pause(20);
        }
      }
      this.setConnection(tr("Live from the PLC"));
    } catch {
      this.markUnavailable();
    }
  }

  async send({ id, payload }) {
    const box = this.bindings.commands;
    if (box.protocol !== 2 || !box.mailboxes?.length || payload.length > 6 ||
        box.mailboxes.some(slot => payload.length > slot.args.length)) throw new Error(tr("Invalid mailbox protocol."));
    const word = (page, field) => unsigned(page, field, 65535);
    const number = (page, field) => unsigned(page, field, 0xffffffff);
    let fields, ack, boot, ticket;
    const token = crypto.getRandomValues(new Uint32Array(1))[0] || 1;
    try {
      let head = this.checkRun(await this.request(box.template));
      for (const slot of box.mailboxes) {
        ack = word(head, slot.ack);
        const pending = word(head, slot.seq);
        const command = word(head, slot.cmd);
        const revision = number(head, slot.rev);
        boot = number(head, slot.boot);
        if (!boot || pending !== ack || command || revision || number(head, slot.owner) || number(head, slot.claim)) continue;
        const deadline = performance.now() + Math.min(box.leaseMilliseconds, 1000);
        head = await this.request(box.template, new URLSearchParams([[slot.claim, token]]));
        while (!number(head, slot.owner) && performance.now() < deadline) {
          await pause(40);
          head = await this.request(box.template);
        }
        if (number(head, slot.owner) !== token || number(head, slot.boot) !== boot) continue;
        ticket = number(head, slot.ticket);
        ack = word(head, slot.ack);
        fields = slot;
        break;
      }
      if (!fields) return { outcome: "rejected", reason: "busy", message: tr("No mailbox is free.") };
    } catch (error) {
      this.markUnavailable();
      return { outcome: "rejected", reason: "unavailable", message: tr("The command was not sent. {0}", error.message) };
    }
    const seq = ack % 65535 + 1;
    const form = new URLSearchParams([[fields.epoch, boot], [fields.grant, ticket], [fields.token, token],
      [fields.rev, this.revision], [fields.cmd, id]]);
    payload.forEach((value, index) => form.set(fields.args[index], value));
    form.set(fields.seq, seq);
    // A failed POST can still have reached the PLC. Never submit the same action again automatically.
    try {
      let reply = await this.request(box.template, form);
      const deadline = performance.now() + 2000;
      while (true) {
        if (number(reply, fields.boot) !== boot) throw new Error(tr("The PLC restarted."));
        if (word(reply, fields.ack) === seq && number(reply, fields.ackTicket) === ticket &&
            number(reply, fields.ackToken) === token) break;
        if (number(reply, fields.ticket) !== ticket || performance.now() >= deadline) throw new Error(tr("The PLC did not confirm the command."));
        await pause(40);
        reply = await this.request(box.template);
      }
      // ACK identifies the request, not the outcome. Only a known error proves rejection.
      const result = word(reply, fields.result);
      const status = Object.keys(box.results).find(name => box.results[name] === result);
      if (!status || status === "none") throw new Error(tr("The PLC did not return a valid result."));
      if (status !== "ok") return { outcome: "rejected", message: tr("The PLC rejected the command ({0}).", status) };
    } catch (error) {
      this.clearValues(); // invalidate markers too, so the next ordinary poll reloads every segment
      this.setConnection(tr("The result of the command is not known"));
      return { outcome: "unknown", message: tr("The result of the command is not known. {0}", error.message) };
    }
    await this.refreshAll();
    return { outcome: "accepted" };
  }
}
