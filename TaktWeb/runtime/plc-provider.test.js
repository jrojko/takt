import assert from "node:assert/strict";
import test from "node:test";
import { PlcProvider, decodeContractValue, encodeContractValue, readIdentity } from "./plc-provider.js";
import { bindings, directBindings, fakePlc, identity } from "./plc-provider.fixture.mjs";

test("providers without Web Locks serialize group commands from the ACK read", async t => {
  const old = Object.getOwnPropertyDescriptor(globalThis, "navigator");
  Object.defineProperty(globalThis, "navigator", { value: {}, configurable: true });
  t.after(() => {
    if (old) Object.defineProperty(globalThis, "navigator", old);
    else delete globalThis.navigator;
  });
  const config = structuredClone(bindings);
  config.contractCatalog.groups.push({ id: "both", members: ["a", "b"], commands: [
    { contractId: "house.board", entityKey: "main", name: "Push", commandId: 3,
      parameters: [{ name: "level", type: "integer", iecType: "DINT" }] }
  ] });
  const plc = fakePlc();
  const provider = () => new PlcProvider(config, {}, { base: "http://offline.invalid/", fetchPage: plc.fetchPage });
  const push = (client, level) => client.dispatch({
    kind: "command", device: "group:both", command: "house.board:main:Push", args: { level }
  });
  const a = provider(), b = provider();
  const results = await Promise.all([push(a, 21), push(b, 42)]);
  assert.deepEqual(results.map(r => r.outcome), ["accepted", "accepted"]);
  assert.deepEqual(plc.writes.map(w => [w.seq, w.arg1]), [["1", "21"], ["2", "42"]]);
  assert.equal((await push(a, 1.5)).outcome, "rejected");
  assert.equal((await push(b, 25)).outcome, "accepted");
  assert.equal(plc.writes.at(-1).seq, "3");
});

test("live provider reads DATA and posts the checked command using the next sequence", async () => {
  const plc = fakePlc();
  const provider = new PlcProvider(bindings, {}, { base: "http://127.0.0.1/", fetchPage: plc.fetchPage });
  const id = "contract:limit:";
  await provider.poll();
  assert.equal(provider.read(id, "Value"), 5);
  assert.equal((await provider.dispatch({ kind: "write", device: id, property: "Value", value: 25 })).outcome, "accepted");
  assert.equal(provider.read(id, "Value"), 25);
  assert.deepEqual(plc.writes, [{ epoch: "123", grant: "1", token: plc.writes[0].token, rev: String(plc.revision), cmd: "3", arg1: "25", seq: "1" }]);
  assert.equal((await provider.dispatch({ kind: "write", device: id, property: "Value", value: 25.5 })).outcome, "rejected");
  plc.busy = true;
  assert.equal((await provider.dispatch({ kind: "write", device: id, property: "Value", value: 30 })).outcome, "rejected");
  plc.revision++;
  assert.equal((await provider.dispatch({ kind: "write", device: id, property: "Value", value: 30 })).outcome, "rejected");
  assert.equal(provider.read(id, "Value"), undefined);
  assert.equal(plc.writes.length, 1);
});

test("stop and restart retire in-flight polls, queued polls and their timers", async t => {
  const timers = new Map();
  let next = 0;
  t.mock.method(globalThis, "setTimeout", callback => { timers.set(++next, callback); return next; });
  t.mock.method(globalThis, "clearTimeout", key => timers.delete(key));
  const takeTick = () => {
    assert.equal(timers.size, 1);
    const [key, tick] = timers.entries().next().value;
    timers.delete(key);
    return tick;
  };
  const plc = fakePlc();
  const waiting = Promise.withResolvers();
  let reads = 0;
  const provider = new PlcProvider(bindings, {}, { base: "http://127.0.0.1/", fetchPage: async (...args) => {
    if (++reads === 1) await waiting.promise;
    return plc.fetchPage(...args);
  } });
  provider.start();
  provider.start();
  const first = takeTick()();
  await Promise.resolve();
  assert.equal(reads, 1);
  provider.stop();
  provider.start();
  const queued = takeTick()(); // waiting for the first poll in the serial queue
  provider.stop();
  provider.start();
  waiting.resolve();
  await Promise.all([first, queued]);
  assert.equal(reads, 1);
  assert.equal(provider.read("contract:limit:", "Value"), undefined);
  await takeTick()();
  assert.equal(reads, 2);
  assert.equal(provider.read("contract:limit:", "Value"), 5);
  assert.equal(timers.size, 1);
  const stale = timers.values().next().value;
  provider.stop();
  assert.equal(timers.size, 0);
  await stale(); // callback already dequeued by the browser at stop
  assert.equal(timers.size, 0);
  assert.equal(reads, 2);
});

test("a bad mailbox read invalidates data before POST, unlike a valid busy response", async () => {
  const device = "contract:limit:";
  const action = { kind: "write", device, property: "Value", value: 25 };
  for (const fault of ["offline", "revision", "ack", "seq", "cmd", "rev", "busy"]) {
    const plc = fakePlc();
    const fetchPage = async (url, init) => {
      if (!url.pathname.endsWith(bindings.commands.template) || init.method === "POST") return plc.fetchPage(url, init);
      if (fault === "offline") throw new Error("offline");
      if (fault === "revision") plc.revision++;
      plc.busy = fault === "busy" || fault === "cmd"; // malformed fields take precedence over busy
      const response = await plc.fetchPage(url, init);
      if (fault === "revision") plc.revision--;
      return new Response((await response.text()).replace('NAME="' + fault + '" VALUE="0"', 'NAME="' + fault + '" VALUE=""'));
    };
    const provider = new PlcProvider(bindings, {}, { base: "http://127.0.0.1/", fetchPage });
    await provider.poll();
    const reply = await provider.dispatch(action);
    assert.equal(reply.outcome, "rejected", fault);
    assert.equal(plc.writes.length, 0, fault);
    if (fault === "busy") {
      assert.equal(reply.reason, "busy");
    } else {
      assert.equal(reply.reason, "unavailable", fault);
      assert.equal(provider.connection, "PLC unavailable", fault);
      assert.equal(provider.read(device, "Value"), undefined, fault);
      await provider.poll(); // no forced refresh or change to the PLC segment marker
    }
    assert.equal(provider.connection, "Live from the PLC", fault);
    assert.equal(provider.read(device, "Value"), 5, fault);
  }
});

test("a matching ACK without a valid result invalidates state and refreshes without retrying the POST", async () => {
  for (const result of [null, "invalid", "65536", "0", "999", "5"]) {
    const plc = fakePlc();
    const config = structuredClone(bindings);
    config.commands.results = { none: 0, ok: 1, range: 5 };
    const fetchPage = async (url, init) => {
      const response = await plc.fetchPage(url, init);
      if (init.method !== "POST") return response;
      const replacement = result === null ? "" : '<INPUT NAME="result" VALUE="' + result + '" />';
      return new Response((await response.text()).replace('<INPUT NAME="result" VALUE="1" />', replacement));
    };
    const provider = new PlcProvider(config, {}, { base: "http://127.0.0.1/", fetchPage });
    const device = "contract:limit:";
    await provider.poll();
    const reply = await provider.dispatch({ kind: "write", device, property: "Value", value: 25 });
    if (result === "5") {
      assert.equal(reply.outcome, "rejected");
      assert.match(reply.message, /range/);
    } else {
      assert.equal(reply.outcome, "unknown");
      assert.equal(provider.read(device, "Value"), undefined);
      await provider.poll(); // the fake PLC applied the write, but its segment marker did not change
      assert.equal(provider.read(device, "Value"), 25);
    }
    assert.equal(plc.writes.length, 1);
  }
});

test("losing a claim falls through to the next slot before sending one command", async () => {
  const config = structuredClone(bindings);
  const slot = config.commands.mailboxes[0];
  const first = Object.fromEntries(Object.entries(slot).map(([k, v]) => [k, k === "args" ? ["firstArg"] : "first" + v]));
  config.commands.mailboxes.unshift(first);
  const plc = fakePlc();
  const claims = [];
  let taken = false;
  const fetchPage = async (url, init) => {
    if (init.body?.has(first.claim)) {
      claims.push(first.claim);
      taken = true;
      init = { method: "GET" };
    } else if (init.body?.has(slot.claim)) claims.push(slot.claim);
    const response = await plc.fetchPage(url, init);
    const extra = ["boot", "owner", "claim", "ack", "seq", "cmd", "rev"].map(key =>
      '<INPUT NAME="' + first[key] + '" VALUE="' + (key === "boot" ? 123 : key === "owner" && taken ? 17 : 0) + '" />');
    return new Response((await response.text()).replace("</PAGE>", extra.join("") + "</PAGE>"));
  };
  const provider = new PlcProvider(config, {}, { base: "http://127.0.0.1/", fetchPage });
  const reply = await provider.dispatch({ kind: "write", device: "contract:limit:", property: "Value", value: 25 });
  assert.equal(reply.outcome, "accepted");
  assert.deepEqual(claims, [first.claim, slot.claim]);
  assert.equal(plc.writes.length, 1);
});

test("expired lease or foreign receipt never confirms a command or causes resubmission", async () => {
  for (const field of ["boot", "ackToken", "ackTicket"]) {
    const plc = fakePlc();
    const fetchPage = async (url, init) => {
      const response = await plc.fetchPage(url, init);
      if (!plc.writes.length) return response;
      return new Response((await response.text()).replace('NAME="' + field + '"', 'NAME="lost"') +
        '<INPUT NAME="' + field + '" VALUE="0" />');
    };
    const provider = new PlcProvider(bindings, {}, { base: "http://127.0.0.1/", fetchPage });
    const reply = await provider.dispatch({ kind: "write", device: "contract:limit:", property: "Value", value: 25 });
    assert.equal(reply.outcome, "unknown");
    assert.equal(plc.writes.length, 1);
  }
});

const limit = "contract:limit:";
const command = (name, args = {}) => ({ kind: "command", device: limit, command: name, args });

function direct(plc = fakePlc(), options = {}) {
  const requests = [];
  const provider = new PlcProvider(directBindings, {}, { base: "http://127.0.0.1/", identity, ...options, fetchPage: (url, init) => {
    requests.push((init.method ?? "GET") + " " + url.pathname.slice(1));
    return plc.fetchPage(url, init);
  } });
  return { plc, provider, requests };
}

test("a direct command is one check and one POST without the mailbox", async () => {
  const { plc, provider, requests } = direct();
  await provider.poll();
  requests.length = 0;
  assert.equal((await provider.dispatch({ kind: "write", device: limit, property: "Value", value: 25 })).outcome, "accepted");
  assert.deepEqual(requests, ["GET TKRUN.XML", "POST TKRUN.XML", "GET TKD1.XML"]);
  assert.equal(provider.read(limit, "Value"), 25);
  for (const [name, args] of [["SetPosition", { position: 40 }], ["TurnOn"], ["Lamp", { on: true }], ["Lamp", { on: false }],
    ["Level", { level: 2.5e-7 }], ["Wide", { level: -128 }], ["Start", { at: "06:07:08.123" }], ["When", { at: "2026-12-13T21:59:32.001" }]]) {
    assert.equal((await provider.dispatch(command(name, args))).outcome, "accepted", name);
  }
  assert.deepEqual(plc.direct.slice(1), [
    [["__R200_USINT_u", "5"], ["__R201_USINT_u", "40"]], [["__Y45.3_BOOL_i", "1"]], [["__R9.7_BOOL_i", "1"]], [["__R9.7_BOOL_i", "0"]],
    [["__R12_REAL_f", "0.00000025"]], [["__R16_SINT_d", "-128"]], [["__R20_UDINT_u", "22028123"]],
    [["__R24_LREAL_f", String(Date.parse("2026-12-13T21:59:32.001Z") / 1000)]]
  ]);
  assert.equal(plc.writes.length, 0);
  assert.equal((await provider.dispatch(command("Checked", { position: 40 }))).outcome, "accepted");
  assert.equal(plc.writes.length, 1);
  assert.equal(plc.direct.length, 9);
});

test("the page refuses a value the server would skip before it asks the PLC", async () => {
  const { plc, provider, requests } = direct();
  for (const [name, args] of [["SetPosition", { position: 101 }], ["SetPosition", { position: 2.5 }], ["SetPosition", {}],
    ["Wide", { level: 128 }], ["Wide", { level: 1.5 }], ["Level", { level: 1e39 }], ["Level", { level: NaN }], ["Lamp", { on: 1 }], ["Missing"]]) {
    assert.equal((await provider.dispatch(command(name, args))).outcome, "rejected", name);
  }
  assert.deepEqual([requests, plc.direct], [[], []]);
});

test("a direct command writes nothing into another program or a stopped PLC", async () => {
  for (const [change, message, reloads] of [[plc => plc.identity++, /another program/i, 1], [plc => plc.revision++, /revision/i, 1], [plc => { plc.status = 0x20; }, /RUN/, 0]]) {
    let changed = 0;
    const { plc, provider } = direct(undefined, { programChanged: () => changed++ });
    await provider.poll();
    change(plc);
    for (const action of [command("TurnOn"), command("Checked", { position: 4 })]) {
      const reply = await provider.dispatch(action);
      assert.deepEqual([reply.outcome, reply.reason], ["rejected", "unavailable"]);
      assert.match(reply.message, message);
    }
    assert.deepEqual([plc.direct, plc.writes, changed], [[], [], 2 * reloads]);
    assert.equal(provider.read(limit, "Value"), undefined);
  }
  const { plc, provider } = direct(undefined, { identity: undefined });
  assert.equal((await provider.dispatch(command("TurnOn"))).outcome, "rejected");
  assert.deepEqual(plc.direct, []);
});

test("an uncertain direct write is unknown and is not repeated", async () => {
  for (const fault of ["lost", "identity", "run"]) {
    const plc = fakePlc();
    let posts = 0;
    const { provider } = direct({ fetchPage: async (url, init) => {
      if (init.method === "POST") {
        posts++;
        if (fault === "identity") plc.identity++;
        if (fault === "run") plc.status = 0;
        await plc.fetchPage(url, init);
        if (fault === "lost") throw new Error("timeout");
      }
      return plc.fetchPage(url, init);
    } });
    await provider.poll();
    assert.equal((await provider.dispatch(command("TurnOn"))).outcome, "unknown", fault);
    assert.equal(posts, 1);
    assert.equal(provider.read(limit, "Value"), undefined);
  }
});

test("the state is read again until the program has run after the write", async () => {
  const plc = fakePlc();
  let frozen = 0, reads = 0;
  const { provider } = direct({ fetchPage: async (url, init) => {
    if (init.method === "POST") frozen = 2;
    else if (url.pathname.endsWith("TKD1.XML")) reads++;
    const before = plc.cycle;
    const response = await plc.fetchPage(url, init);
    if (url.pathname.endsWith("TKD1.XML") && frozen) {
      frozen--;
      plc.cycle = before;
      return new Response((await response.text()).replace(/(__S4_USINT_u" VALUE=")\d+/, "$1" + before));
    }
    return response;
  } });
  assert.equal((await provider.dispatch(command("TurnOn"))).outcome, "accepted");
  assert.equal(reads, 3);
});

test("direct commands work without a mailbox and the identity is read from TKRUN.XML", async () => {
  const config = structuredClone(directBindings);
  delete config.commands;
  delete config.contractCatalog.instances[0].entities[0].commands.Checked;
  const plc = fakePlc();
  const found = await readIdentity("http://127.0.0.1/", plc.fetchPage);
  assert.equal(found, identity);
  const provider = new PlcProvider(config, {}, { base: "http://127.0.0.1/", fetchPage: plc.fetchPage, identity: found });
  assert.equal((await provider.dispatch(command("TurnOn"))).outcome, "accepted");
});

test("logical wire values round trip enum codes and dates, text is read-only", () => {
  const choice = { logicalType: "enum", options: [{ code: "heat", value: 20 }] };
  assert.deepEqual(encodeContractValue(choice, "heat"), [20]);
  assert.equal(decodeContractValue(new DataView(Uint8Array.of(20).buffer), 0, choice, { type: "USINT" }), "heat");
  assert.equal(decodeContractValue(new DataView(Uint8Array.of(21).buffer), 0, choice, { type: "USINT" }), undefined);
  assert.throws(() => encodeContractValue(choice, 20));
  assert.deepEqual(encodeContractValue({ logicalType: "time" }, "06:07:08.123"), [22028123]);
  const timestamp = "2026-12-13T21:59:32.001";
  const [stamp] = encodeContractValue({ logicalType: "datetime" }, timestamp);
  const rawTimestamp = new DataView(new ArrayBuffer(8));
  rawTimestamp.setFloat64(0, stamp / 1000, true);
  assert.equal(decodeContractValue(rawTimestamp, 0, { logicalType: "datetime" }, { type: "DATE_AND_TIME" }), timestamp);
  assert.throws(() => encodeContractValue({ logicalType: "date" }, "2026-02-31"));
  const map = Array(256).fill(null);
  map[142] = "Ž";
  map[65] = "A";
  assert.throws(() => encodeContractValue({ logicalType: "string" }, "ŽA"));
  assert.equal(decodeContractValue(new DataView(Uint8Array.of(142, 65, 0, 0).buffer), 0,
    { logicalType: "string" }, { size: 4 }, map), "ŽA");
});
