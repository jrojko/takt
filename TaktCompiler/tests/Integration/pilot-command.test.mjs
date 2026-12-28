import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import test from "node:test";
import vm from "node:vm";

const window = {};
vm.runInNewContext(readFileSync(new URL("../../examples/CP1001Projects/ExportPilot/SendRoot/WWW/TKCMD.JS", import.meta.url), "utf8"),
  { window, crypto, URLSearchParams, performance, setTimeout });

const slot = prefix => ({
  ...Object.fromEntries("ack seq cmd rev boot ticket owner claim epoch grant token ackTicket ackToken result"
    .split(" ").map(key => [key, prefix + key])), args: [prefix + "arg"]
});

test("pilot uses a second reservation after a collision and sends at most one command", async () => {
  for (const foreignReceipt of [false, true]) {
    const first = slot("a"), second = slot("b");
    const config = { protocol: 2, mailboxes: [first, second], leaseMilliseconds: 3000, template: "TKCMD.XML", results: { ok: 1 } };
    const inputs = { revision: 321 };
    for (const fields of config.mailboxes) {
      for (const key of ["ack", "seq", "cmd", "rev", "owner", "claim", "ackTicket", "ackToken", "result"]) inputs[fields[key]] = 0;
      inputs[fields.boot] = 123;
      inputs[fields.ticket] = 7;
    }
    const forms = [];
    async function request(url, body) {
      assert.equal(url, config.template);
      if (body) {
        const form = Object.fromEntries(new URLSearchParams(body));
        forms.push(form);
        if (form[first.claim]) inputs[first.owner] = Number(form[first.claim]) === 1 ? 2 : 1;
        else if (form[second.claim]) inputs[second.owner] = Number(form[second.claim]);
        else {
          assert.deepEqual(form, {
            [second.epoch]: "123", [second.grant]: "7", [second.token]: String(inputs[second.owner]),
            [second.rev]: "321", [second.cmd]: "4", [second.args[0]]: "6.25", [second.seq]: "1"
          });
          inputs[second.ack] = 1;
          inputs[second.ackTicket] = 7;
          inputs[second.ackToken] = foreignReceipt ? 0 : inputs[second.owner];
          inputs[second.ticket] += 1;
          inputs[second.result] = 1;
        }
      }
      return { inputs };
    }
    const run = window.sendTaktCommand(config, "revision", 321, request, 4, [6.25]);
    if (foreignReceipt) await assert.rejects(run, /Výsledek povelu není znám/);
    else assert.equal(await run, 1);
    assert.deepEqual(forms.map(form => Object.keys(form)[0]), [first.claim, second.claim, second.epoch]);
  }
});
