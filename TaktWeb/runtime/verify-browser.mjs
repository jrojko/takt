import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { createServer } from "node:http";
import { mkdtemp, readFile, realpath, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { basename, dirname, join, resolve, sep } from "node:path";
import { setTimeout as delay } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import { gzipSync } from "node:zlib";
import { bindings, directBindings, fakePlc } from "./plc-provider.fixture.mjs";

const browser = process.argv[2];
if (!browser) throw new Error("Usage: node verify-browser.mjs <path to Edge or Chrome> [screenshot directory]");
const captures = process.argv[3];
const root = fileURLToPath(new URL("..", import.meta.url));   // TaktWeb: the runtime and the demo
const types = { html: "text/html", css: "text/css", js: "text/javascript", json: "application/json", svg: "image/svg+xml" };
const plc = fakePlc();
const property = { ref: "property", device: "contract:limit:", property: "Value" };
const liveFiles = new Map([
  ["/site.json", [types.json, JSON.stringify({ schemaVersion: 1, title: "PLC", defaultPage: "limit",
    frame: { brand: "Takt", caption: "PLC" }, theme: {}, navigation: [], libraries: [], pages: ["limit.json"] })]],
  ["/limit.json", [types.json, JSON.stringify({ id: "limit", title: "Nastavení PLC", body: {
    type: "field", kind: "number", label: "Limit", value: property,
    action: { kind: "write", device: property.device, property: property.property, value: { ref: "event" } }
  } })]],
  ["/TKBIND.JS", [types.js, "window.TaktExport = " + JSON.stringify(bindings) + ";"]],
  ["/TKBIND.GZ", ["application/octet-stream", gzipSync("window.TaktExport = " + JSON.stringify(bindings) + ";")]],
  ["/TKREV.JS", [types.js, "window.TaktRevision = " + JSON.stringify(bindings.revision) + ";"]]
]);
// The build of D-107: the bindings carry a content hash and the limit is written directly.
function useDirectBindings() {
  const source = "window.TaktExport = " + JSON.stringify(directBindings) + ";";
  liveFiles.set("/TKBIND.JS", [types.js, source]);
  liveFiles.set("/TKBIND.GZ", ["application/octet-stream", gzipSync(source)]);
  liveFiles.set("/TKREV.JS", [types.js, `window.TaktRevision = "${directBindings.revision}";\nwindow.TaktBindings = "${directBindings.contentHash}";\n`]);
}
// How long the fake PLC holds back the reply to TKRUN.XML.
let runDelay = 0;
// Requests of the bindings that reached the server (not served from the browser cache).
const bindingRequests = [];
const server = createServer(async (req, res) => {
  const url = new URL(req.url, "http://127.0.0.1");
  const live = url.pathname.startsWith("/live/");
  const name = live ? url.pathname.slice("/live".length) : url.pathname;
  if (live && liveFiles.has(name)) {
    if (name.startsWith("/TKBIND.")) bindingRequests.push(name + url.search);
    const [contentType, body] = liveFiles.get(name);
    res.writeHead(200, { "Content-Type": contentType + (typeof body === "string" ? "; charset=utf-8" : "") }).end(body);
    return;
  }
  if (live && (name === "/TKD1.XML" || name === "/TKCMD.XML" || name === "/TKRUN.XML")) {
    try {
      if (name === "/TKRUN.XML" && runDelay) await delay(runDelay);
      const init = { method: req.method, headers: req.headers };
      if (req.method === "POST") {
        const chunks = [];
        for await (const chunk of req) chunks.push(chunk);
        init.body = new URLSearchParams(Buffer.concat(chunks).toString());
      }
      const response = await plc.fetchPage(url, init);
      res.writeHead(response.status, { "Content-Type": "text/xml" }).end(await response.text());
    } catch (error) {
      res.writeHead(500).end(error.message);
    }
    return;
  }
  const file = live ? "/runtime" + name : name;
  const path = resolve(root, "." + (file.endsWith("/") ? file + "index.html" : file));
  const contentType = types[path.split(".").at(-1)];
  if (!path.startsWith(root.endsWith(sep) ? root : root + sep) || !contentType) {
    res.writeHead(404).end();
    return;
  }
  try {
    res.writeHead(200, { "Content-Type": contentType + "; charset=utf-8" }).end(await readFile(path));
  } catch {
    res.destroy();
  }
});
const tempRoot = await realpath(tmpdir());
const profile = await mkdtemp(join(tempRoot, "takt-web-test-"));
let processHandle;
let socket;
let browserSocketUrl;

async function eventually(check, reason) {
  for (let i = 0; i < 180; i++) {
    try {
      const result = await check();
      if (result) return result;
    } catch (error) {
      if (i === 179) throw error;
    }
    await delay(50);
  }
  throw new Error(reason);
}

try {
  server.listen(0, "127.0.0.1");
  await once(server, "listening");
  processHandle = spawn(browser, [
    "--headless=new", "--disable-gpu", "--no-first-run", "--no-default-browser-check",
    "--disable-background-networking", "--disable-background-mode", "--remote-debugging-port=0",
    "--user-data-dir=" + profile, "about:blank"
  ], { windowsHide: true, stdio: "ignore" });
  processHandle.on("error", error => console.error(error.message));
  const port = await eventually(async () => (await readFile(join(profile, "DevToolsActivePort"), "utf8")).split(/\r?\n/)[0], "Browser did not start");
  const version = await (await fetch("http://127.0.0.1:" + port + "/json/version")).json();
  browserSocketUrl = version.webSocketDebuggerUrl;
  const targets = await (await fetch("http://127.0.0.1:" + port + "/json/list")).json();
  const target = targets.find(item => item.type === "page" && item.url === "about:blank")
    ?? targets.find(item => item.type === "page");
  assert(target, JSON.stringify(targets));
  socket = new WebSocket(target.webSocketDebuggerUrl);
  await once(socket, "open");
  const responses = new Map();
  const exceptions = [];
  const requests = [];
  let sequence = 0;
  socket.addEventListener("message", event => {
    const message = JSON.parse(event.data);
    if (message.method === "Runtime.exceptionThrown") exceptions.push(message.params.exceptionDetails);
    if (message.method === "Network.requestWillBeSent") requests.push(message.params.request.url);
    const callback = responses.get(message.id);
    if (callback) {
      responses.delete(message.id);
      if (message.error) callback.reject(new Error(message.error.message));
      else callback.resolve(message.result);
    }
  });
  const call = (method, params = {}) => new Promise((resolve, reject) => {
    const id = ++sequence;
    responses.set(id, { resolve, reject });
    socket.send(JSON.stringify({ id, method, params }));
  });
  const evaluate = async expression => {
    const result = await call("Runtime.evaluate", { expression, returnByValue: true });
    if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description ?? result.exceptionDetails.text);
    return result.result.value;
  };
  const page = async (id, heading) => {
    await evaluate("location.hash = " + JSON.stringify(id));
    await eventually(() => evaluate("document.querySelector('h1')?.textContent === " + JSON.stringify(heading)), "Missing page " + id);
  };
  const fit = () => evaluate("document.documentElement.scrollWidth <= window.innerWidth");
  const view = (width, height, mobile = false) => call("Emulation.setDeviceMetricsOverride", { width, height, mobile, deviceScaleFactor: 1 });
  const screenshot = async name => {
    if (!captures) return;
    const { data } = await call("Page.captureScreenshot", { format: "png" });
    await writeFile(join(captures, name + ".png"), Buffer.from(data, "base64"));
  };
  const click = selector => evaluate("document.querySelector(" + JSON.stringify(selector) + ").click()");
  const change = (selector, value, event = "change") => evaluate(
    "(() => { const input = document.querySelector(" + JSON.stringify(selector) + "); input.value = " +
    JSON.stringify(value) + "; input.dispatchEvent(new Event(" + JSON.stringify(event) + ", { bubbles: true })); })()");
  // Every text the message line has shown since watchToast().
  const watchToast = () => evaluate("(() => { const toast = document.querySelector('.toast'); window.toastTexts = []; " +
    "new MutationObserver(() => window.toastTexts.push(toast.textContent)).observe(toast, { childList: true, characterData: true, subtree: true }); })()");
  const toastTexts = () => evaluate("window.toastTexts.filter(text => text)");
  const settled = (selector, value) => evaluate(`document.querySelector(${JSON.stringify(selector)})?.value === ${JSON.stringify(value)} && !document.querySelector('[aria-busy=true]') && document.querySelector('.toast').textContent === ''`);
  const origin = "http://127.0.0.1:" + server.address().port;
  await call("Page.enable");
  await call("Runtime.enable");
  await call("Network.enable");
  await view(1440, 1000);
  const response = await fetch(origin + "/runtime/");
  assert.equal(response.status, 200);
  assert.match(await response.text(), /Takt Web Designer/);
  const navigated = await call("Page.navigate", { url: origin + "/runtime/" });
  assert(!navigated.errorText, JSON.stringify({ navigated, target }));
  try {
    await eventually(() => evaluate("document.querySelector('h1')?.textContent === 'Přehled domu'"), "Missing default page");
  } catch (error) {
    throw new Error(error.message + ": " + await evaluate("document.body.innerText.slice(0, 600)") +
      "\nRequests: " + requests.join(", ") + "\nExceptions: " + JSON.stringify(exceptions));
  }
  assert.equal(await evaluate("location.hash"), "#prehled");
  assert.equal(await evaluate("document.querySelectorAll('nav a').length"), 5);
  assert(await evaluate("document.querySelector('.topbar').hidden && document.querySelector('.page-title-none')"));
  assert.match(await evaluate("document.querySelector('.energy').innerText"), /3,6[\s\S]*1,2[\s\S]*72/);
  assert(await fit());
  await screenshot("prehled-desktop");
  await click(".energy + .indicator + button");
  await eventually(() => evaluate("document.querySelector('main').innerText.includes('Baterie se nenabíjí')"), "Composite widget not updated");

  await page("pudorys", "Půdorys přízemí");
  assert.equal(await evaluate("document.querySelectorAll('.canvas .marker').length"), 10);
  assert.match(await evaluate("document.querySelector('.detail h2').textContent"), /Obývací pokoj/);
  await screenshot("pudorys-desktop");
  await click(".marker-blind:nth-of-type(2)");
  assert.match(await evaluate("document.querySelector('.detail h2').textContent"), /Kuchyň/);
  await click(".detail .control-row button:last-child");
  await eventually(() => evaluate("document.querySelector('.detail .indicator')?.textContent === 'V pohybu'"), "Missing simulated motion");
  await click(".detail .control-row button:nth-child(2)");
  await eventually(() => evaluate("document.querySelector('.detail .indicator')?.textContent === 'V klidu'"), "Stop did not end motion");
  await change(".detail input[aria-label^='Lamely']", "66");
  await eventually(() => evaluate("document.querySelector('.blind-caption').innerText.includes('66 %')"), "Tilt action not applied");
  await change(".detail input[aria-label^='Poloha']", "58");
  await eventually(() => evaluate("document.querySelector('.blind-caption').innerText.includes('58 %')"), "Position action not applied");
  assert.equal(await evaluate("document.querySelector('.marker-blind[aria-pressed=true] .marker-value').textContent"), "58 %");
  await click(".marker-light:nth-of-type(5)");
  assert.match(await evaluate("document.querySelector('.detail h2').textContent"), /Obývací pokoj/);

  // Colour scheme: the system's by default, then light and dark from the button, kept over a reload.
  const scheme = () => evaluate("[document.documentElement.dataset.theme, document.querySelector('.scheme-button').dataset.scheme, localStorage.getItem('takt-web-scheme'), getComputedStyle(document.querySelector('#app')).backgroundColor, getComputedStyle(document.querySelector('.plan-background')).filter]");
  assert.deepEqual((await scheme()).slice(0, 3), ["light", "system", null]);
  await call("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value: "dark" }] });
  await eventually(async () => (await scheme())[0] === "dark", "System dark scheme not followed");
  await click(".scheme-button");
  const light = await scheme();
  assert.deepEqual(light.slice(0, 3), ["light", "light", "light"]);
  assert.equal(light[4], "none");
  await click(".scheme-button");
  const dark = await scheme();
  assert.deepEqual(dark.slice(0, 3), ["dark", "dark", "dark"]);
  assert.notEqual(dark[3], light[3]);
  assert.match(dark[4], /invert/);
  await call("Emulation.setEmulatedMedia", { features: [{ name: "prefers-color-scheme", value: "light" }] });
  await call("Page.reload");
  await eventually(() => evaluate("document.querySelector('h1')?.textContent === 'Půdorys přízemí'"), "Missing page after reload");
  assert.deepEqual((await scheme()).slice(0, 3), ["dark", "dark", "dark"]);
  await screenshot("pudorys-tmavy");
  await click(".scheme-button");
  assert.deepEqual((await scheme()).slice(0, 3), ["light", "system", "system"]);
  await call("Emulation.setEmulatedMedia", { features: [] });

  await page("osvetleni", "Osvětlení");
  assert.equal(await evaluate("document.querySelectorAll('.device-row').length"), 60);
  // A page higher than the display scrolls as a whole; the navigation stays in place.
  await view(1024, 600);
  assert(await fit());
  assert(await evaluate("document.documentElement.scrollHeight > innerHeight && scrollY === 0"));
  await evaluate("window.scrollTo(0, document.documentElement.scrollHeight)");
  const scrolled = await evaluate("(() => { const last = document.querySelector('.device-group:last-child .device-row:last-child').getBoundingClientRect(); const bar = document.querySelector('.sidebar').getBoundingClientRect(); return { last: last.top >= 0 && last.bottom <= innerHeight, bar: [bar.top, bar.height] }; })()");
  assert.deepEqual(scrolled, { last: true, bar: [0, 600] });
  await screenshot("osvetleni-tablet-konec");
  await page("zaluzie", "Žaluzie");
  assert.equal(await evaluate("scrollY"), 0);
  await page("osvetleni", "Osvětlení");
  await view(1440, 1000);
  await change("input[type=search]", "Kuchyn", "input");
  assert.equal(await evaluate("document.querySelectorAll('.device-row').length"), 6);
  const lightSelector = await evaluate("document.querySelector('.device-row input').getAttribute('aria-label')");
  const lightInput = "input[aria-label=" + JSON.stringify(lightSelector) + "]";
  const prior = await evaluate("document.querySelector(" + JSON.stringify(lightInput) + ").checked");
  await click(lightInput);
  await eventually(() => evaluate("document.querySelector(" + JSON.stringify(lightInput) + ").checked === " + !prior), "Light action not applied");

  await page("zaluzie", "Žaluzie");
  assert.equal(await evaluate("document.querySelectorAll('.device-row').length"), 30);
  await click(".device-group:nth-child(2) .device-row button");
  assert.match(await evaluate("document.querySelector('.detail h2').textContent"), /Kuchyň/);
  await evaluate("history.back()");
  await eventually(() => evaluate("location.hash === '#osvetleni' && document.querySelectorAll('.device-row').length === 60"), "Back navigation did not restore the page");
  await evaluate("history.forward()");
  await eventually(() => evaluate("location.hash === '#zaluzie' && document.querySelectorAll('.device-row').length === 30"), "Forward navigation did not restore the page");

  await page("zavlaha", "Závlaha");
  assert.equal(await evaluate("document.querySelectorAll('tbody tr').length"), 9);
  await change("tbody tr:first-child input[type=time]", "08:10");
  await change("tbody tr:first-child input[type=number]", "33");
  await click("tbody tr:first-child input[type=checkbox]");
  await eventually(() => evaluate("document.querySelector('tbody tr:first-child input[type=number]').value === '33' && document.querySelector('tbody tr:first-child input[type=time]').value === '08:10' && !document.querySelector('tbody tr:first-child input[type=checkbox]').checked && !document.querySelector('tbody tr:first-child input[type=checkbox]').hasAttribute('aria-busy')"), "Irrigation changes not applied");
  await screenshot("zavlaha-desktop");

  await view(390, 844, true);
  await page("pudorys", "Půdorys přízemí");
  assert(await fit());
  const layout = await evaluate("(() => { const plan = document.querySelector('.canvas').getBoundingClientRect(); const detail = document.querySelector('.detail').getBoundingClientRect(); const marker = document.querySelector('.marker').getBoundingClientRect(); return { stacked: detail.top > plan.bottom, anchor: (marker.left + marker.width / 2 - plan.left) / plan.width }; })()");
  assert(layout.stacked);
  assert(Math.abs(layout.anchor - 206 / 800) < 0.01);
  await screenshot("pudorys-mobil");
  await click(".menu-button");
  assert.equal(await evaluate("document.querySelector('.menu-button').getAttribute('aria-expanded')"), "true");
  await click("nav a[href='#zavlaha']");
  await eventually(() => evaluate("document.querySelector('h1')?.textContent === 'Závlaha'"), "Mobile navigation failed");
  assert(await fit());
  assert(await evaluate("(() => { const table = document.querySelector('.table-viewport'); return table.scrollWidth <= table.clientWidth && getComputedStyle(table.querySelector('.cell-caption')).display !== 'none'; })()"));
  await evaluate("window.scrollTo(0, document.documentElement.scrollHeight)");
  assert(await evaluate("scrollY > 0 && document.querySelector('.sidebar').getBoundingClientRect().top === 0"));
  await click(".menu-button");
  assert(await evaluate("(() => { const link = document.querySelector('nav a').getBoundingClientRect(); return document.elementFromPoint(link.left + 5, link.top + 5)?.closest('nav') !== null; })()"));
  await screenshot("zavlaha-mobil-menu");

  await call("Page.navigate", { url: origin + "/live/index.html?project=live" });
  const limit = 'input[aria-label="Limit"]';
  try {
    await eventually(() => evaluate(`document.querySelector(${JSON.stringify(limit)})?.value === '5'`), "Live PLC value did not load");
    await watchToast();
    await change(limit, "25");
    await eventually(() => settled(limit, "25"), "Live PLC command was not confirmed");
  } catch (error) {
    throw new Error(error.message + ": " + await evaluate("document.body.innerText.slice(0, 600)") +
      "\nRequests: " + [...new Set(requests.filter(url => url.includes("/live/")))].join(", ") +
      "\nExceptions: " + JSON.stringify(exceptions));
  }
  // Command protocol 2: the fake PLC itself checks epoch, grant and the owner token.
  assert.deepEqual(plc.writes, [{ epoch: "123", grant: "1", token: plc.writes[0]?.token, rev: String(plc.revision), cmd: "3", arg1: "25", seq: "1" }]);
  // TKREV.JS names the revision; the page unpacks TKBIND.GZ and a second visit takes it from the cache.
  await call("Page.navigate", { url: origin + "/live/index.html?project=live" });
  await eventually(() => evaluate(`document.querySelector(${JSON.stringify(limit)})?.value === '25'`), "Live PLC value did not load again");
  assert.deepEqual(bindingRequests, ["/TKBIND.GZ?v=" + bindings.revision]);
  // The same revision with other bindings: the content hash fetches the new file and the write needs no mailbox.
  useDirectBindings();
  await call("Page.navigate", { url: origin + "/live/index.html?project=live" });
  await eventually(() => evaluate(`document.querySelector(${JSON.stringify(limit)})?.value === '25'`), "The direct bindings did not load");
  await watchToast();
  await change(limit, "30");
  await eventually(() => settled(limit, "30"), "The direct command was not confirmed");
  assert.deepEqual(plc.direct, [[["__R108_USINT_u", "30"]]]);
  assert.equal(plc.writes.length, 1);
  assert.deepEqual(await toastTexts(), [], "An accepted command must not show a message");
  // A slow reply shows that the command waits; the message goes away with the reply.
  runDelay = 1500;
  await change(limit, "31");
  await eventually(() => evaluate("document.querySelector('.toast').textContent === 'Povel čeká na potvrzení…'"), "The slow command was not reported");
  runDelay = 0;
  await eventually(() => settled(limit, "31"), "The slow command was not confirmed");
  assert.deepEqual(await toastTexts(), ["Povel čeká na potvrzení…"]);
  assert.equal(plc.direct.length, 2);
  assert.deepEqual(bindingRequests, ["/TKBIND.GZ?v=" + bindings.revision, "/TKBIND.GZ?v=" + directBindings.contentHash]);
  // Another program in the PLC: the open page writes nothing.
  plc.identity++;
  await change(limit, "35");
  await eventually(() => evaluate(`document.querySelector('.toast')?.textContent.includes('Povel nebyl odeslán.')`), "The page of another program was not refused");
  // A refusal stays until the next command or page.
  await delay(1500);
  assert(await evaluate("document.querySelector('.toast.error').textContent.includes('Povel nebyl odeslán.')"));
  assert.equal(plc.direct.length, 2);
  assert.deepEqual(exceptions, []);
  assert(requests.every(url => url.startsWith(origin + "/") || url.startsWith("data:")), requests.join("\n"));
  console.log("Ověřeno v prohlížeči: pět stránek, navigace a historie, 10 značek, 60 světel, 30 žaluzií, 9 okruhů, povely, tři nezávislé vstupy, světlý, tmavý a systémový barevný režim, posouvání stránky a dostupnost poslední položky.");
  console.log("Ověřen také režim ?project=live: načtení hodnoty, odeslání zápisu a potvrzení přes HTTP, TKBIND.GZ podle TKREV.JS rozbalený a z cache.");
} finally {
  const exited = processHandle && processHandle.exitCode === null && processHandle.pid ? once(processHandle, "exit") : undefined;
  if (browserSocketUrl) {
    const control = new WebSocket(browserSocketUrl);
    try {
      await Promise.race([once(control, "open"), delay(1000)]);
      if (control.readyState === WebSocket.OPEN) {
        const closed = once(control, "close");
        control.send(JSON.stringify({ id: 1, method: "Browser.close" }));
        await Promise.race([closed, delay(4000)]);
      }
    } finally {
      if (control.readyState === WebSocket.OPEN) control.close();
    }
  }
  socket?.close();
  if (processHandle?.exitCode === null) processHandle.kill();
  if (exited) await exited;
  server.close();
  const ownProfile = await realpath(profile);
  if (dirname(ownProfile) !== tempRoot || !basename(ownProfile).startsWith("takt-web-test-")) {
    throw new Error("Unexpected browser profile path: " + ownProfile);
  }
  await rm(ownProfile, { force: true, recursive: true, maxRetries: 10, retryDelay: 250 });
}
