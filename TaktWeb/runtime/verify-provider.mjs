import assert from "node:assert/strict";
import { MockProvider, mockDevices } from "./mock-provider.js";
import { evaluate } from "./model.js";

const devices = mockDevices();
const provider = new MockProvider(devices);
const lights = { profile: "light" };
assert.equal(provider.query(lights).length, 60);
assert.equal(provider.query({ profile: "cover" }).length, 30);
assert.equal(provider.query({ profile: "irrigation" }).length, 9);
const expanded = new MockProvider([...devices, {
  id: "light-61", profile: "light", name: "Nové světlo", group: "Vstup", values: { on: false }
}]);
assert.equal(evaluate({ ref: "count", query: lights }, {}, expanded), 61);

const received = [];
const unsubscribe = provider.subscribe(change => received.push(change));
const toggle = value => provider.dispatch({ kind: "write", device: "light-01", property: "on", value });
assert.equal((await toggle(true)).outcome, "accepted");
assert.deepEqual(received, []);
const results = await Promise.all([toggle(false), toggle(true)]);
assert(results.every(result => result.outcome === "accepted"));
assert.deepEqual(received, Array.from({ length: 2 }, () => ({ device: "light-01", properties: ["on"] })));
assert.equal(provider.read("light-01", "on"), true);
unsubscribe();

const rejected = await provider.dispatch({ kind: "write", device: "zone-01", property: "start", value: "25:31" });
assert.equal(rejected.outcome, "rejected");
assert.equal(provider.read("zone-01", "start"), "06:00");
assert.throws(() => evaluate({ ref: "property", device: "removed", property: "on" }, {}, provider), /Invalid binding/);
console.log("MockProvider: kolekce a přidání položky, změnové notifikace, serializace a odmítnutí chybné hodnoty i vazby.");
