import assert from "node:assert/strict";

const value = { name: "Value", type: "number", iecType: "USINT", taktType: "byte", min: 5, max: 100, options: [] };
export const bindings = {
  schema: "takt-web", schemaVersion: 1, revision: "76543210", revisionField: "revision",
  devices: [], templates: [{ file: "TKD1.XML", segments: ["fast"] }],
  segments: [{ name: "fast", field: "data", headerSize: 8, size: 9, period: 0 }],
  commands: {
    template: "TKCMD.XML", protocol: 2, leaseMilliseconds: 3000,
    mailboxes: [{ rev: "rev", cmd: "cmd", seq: "seq", ack: "ack", result: "result", args: ["arg1"],
      boot: "boot", ticket: "ticket", owner: "owner", claim: "claim", epoch: "epoch", grant: "grant",
      token: "token", ackTicket: "ackTicket", ackToken: "ackToken" }],
    results: { ok: 1 }
  },
  contractCatalog: {
    contracts: { "takt.number": { attribute: "Number" } },
    instances: [{ id: "limit", path: "limit", entities: [{ key: "", contractId: "takt.number", name: "Limit",
      properties: { Value: { access: "readWrite", value, writeCommand: 3,
        placement: { type: "USINT", address: 108, segment: "fast", offset: 0, bit: null, size: 1 } } },
      commands: {} }] }],
    groups: []
  }
};

// D-107: the same page with a value written directly and a program that the page checks first.
export const identity = 0x4517a481;
export const directBindings = structuredClone(bindings);
directBindings.contentHash = "0123456789abcdef";
directBindings.program = { template: "TKRUN.XML", run: "__S2_USINT_u", runMask: 4, identity: "__S70_UDINT_u", cycle: "__S4_USINT_u" };
{
  const entity = directBindings.contractCatalog.instances[0].entities[0];
  delete entity.properties.Value.writeCommand;
  entity.properties.Value.direct = [{ field: "__R108_USINT_u", parameter: "value" }];
  const percent = { name: "position", type: "integer", iecType: "USINT", min: 0, max: 100 };
  const number = (name, type, iecType, min, max) => ({ name, type, iecType, min, max });
  entity.commands = {
    SetPosition: { parameters: [percent], direct: [{ field: "__R200_USINT_u", value: 5 }, { field: "__R201_USINT_u", parameter: "position" }] },
    TurnOn: { parameters: [], direct: [{ field: "__Y45.3_BOOL_i", value: 1 }] },
    Lamp: { parameters: [{ name: "on", type: "bool", iecType: "BOOL" }], direct: [{ field: "__R9.7_BOOL_i", parameter: "on" }] },
    Level: { parameters: [number("level", "number", "REAL")], direct: [{ field: "__R12_REAL_f", parameter: "level" }] },
    Wide: { parameters: [number("level", "integer", "SINT")], direct: [{ field: "__R16_SINT_d", parameter: "level" }] },
    Start: { parameters: [{ name: "at", type: "time", iecType: "TIME_OF_DAY" }], direct: [{ field: "__R20_UDINT_u", parameter: "at" }] },
    When: { parameters: [{ name: "at", type: "datetime", iecType: "DATE_AND_TIME" }], direct: [{ field: "__R24_LREAL_f", parameter: "at" }] },
    Checked: { commandId: 3, parameters: [percent] }
  };
}

export function fakePlc() {
  let state = 5, ack = 0, result = 0, owner = 0, ackToken = 0, ticket = 1;
  const writes = [];
  const plc = { revision: parseInt(bindings.revision, 16), busy: false, writes, identity, status: 0x24, cycle: 250, direct: [] };
  plc.fetchPage = async (url, init) => {
    const input = (name, value) => `<INPUT NAME="${name}" VALUE="${value}" />`;
    plc.cycle = (plc.cycle + 1) % 256;
    let fields;
    if (url.pathname.endsWith("TKD1.XML")) {
      const segment = Buffer.from([1, 0, 5, 0, 1, 2, 5, 0, state]);
      fields = `<DATA NAME="data" VALUE="${segment.toString("base64")}" />`;
    } else if (url.pathname.endsWith("TKRUN.XML")) {
      if (init.method === "POST") {
        plc.direct.push([...init.body]);
        if (init.body.has("__R108_USINT_u")) state = Number(init.body.get("__R108_USINT_u"));
      }
      fields = "";
    } else {
      if (init.body?.has("claim")) {
        owner = Number(init.body.get("claim"));
      } else if (init.method === "POST") {
        assert.equal(Number(init.body.get("epoch")), 123);
        assert.equal(Number(init.body.get("grant")), ticket++);
        assert.equal(Number(init.body.get("token")), owner);
        ackToken = owner;
        owner = 0;
        assert.equal(init.headers["x-tecomat"], "data");
        writes.push(Object.fromEntries(init.body));
        ack = Number(init.body.get("seq"));
        state = Number(init.body.get("arg1"));
        result = 1;
      }
      fields = input("boot", 123) + input("claim", 0) + input("owner", owner) + input("ticket", ticket) +
        input("ackToken", ackToken) + input("ackTicket", ticket - 1) + input("ack", ack) + input("seq", plc.busy ? ack + 1 : ack) + input("result", result) + input("cmd", 0) + input("rev", 0);
    }
    const program = input("revision", plc.revision) + input("__S2_USINT_u", plc.status) +
      input("__S70_UDINT_u", plc.identity) + input("__S4_USINT_u", plc.cycle);
    return new Response(`<PAGE>${fields}${program}</PAGE>`);
  };
  return plc;
}
