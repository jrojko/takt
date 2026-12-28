// Optional real-browser smoke. It uses a fresh project and browser profile, no PLC.
// node TaktWeb/designer/test-browser.mjs (Node 22+, built Takt CLI, Edge/Chrome)
// TAKT_CLI and TAKT_DESIGNER_BROWSER can select alternate executables.
import assert from "node:assert/strict";
import { spawn, execFileSync } from "node:child_process";
import { existsSync } from "node:fs";
import { copyFile, mkdir, mkdtemp, readFile, realpath, rm, writeFile } from "node:fs/promises";
import { tmpdir } from "node:os";
import { isAbsolute, join, relative, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";
import { setTimeout as sleep } from "node:timers/promises";

const here = fileURLToPath(new URL(".", import.meta.url));
const root = resolve(here, "../..");
const tempRoot = await realpath(tmpdir());
const temporary = await mkdtemp(join(tempRoot, "takt-designer-smoke-"));
const projectDir = join(temporary, "project");
const profileDir = join(temporary, "browser");
const example = join(root, "examples", "contracts");
const cliDir = join(root, "TaktCompiler", "src", "Takt.Cli", "bin");
const cli = process.env.TAKT_CLI || ["Debug", "Release"].map(c => join(cliDir, c, "net10.0", "takt.exe")).find(existsSync);
const browserExe = process.env.TAKT_DESIGNER_BROWSER || [
  "C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe",
  "C:/Program Files/Microsoft/Edge/Application/msedge.exe",
  "C:/Program Files/Google/Chrome/Application/chrome.exe",
  "C:/Program Files (x86)/Google/Chrome/Application/chrome.exe",
  "/usr/bin/chromium", "/usr/bin/google-chrome"
].find(existsSync);
const children = [];
let ws, success = false;

function child(file, args, options = {}) {
  const proc = spawn(file, args, { windowsHide: true, stdio: ["ignore", "pipe", "pipe"], ...options });
  children.push(proc);
  proc.log = "";
  for (const stream of [proc.stdout, proc.stderr]) stream.on("data", bytes => { proc.log += bytes; });
  proc.on("error", err => { proc.log += err.message; });
  return proc;
}

async function until(description, fn, timeout = 12000) {
  const deadline = Date.now() + timeout;
  let error;
  while (Date.now() < deadline) {
    try {
      const result = await fn();
      if (result) return result;
    } catch (e) { error = e; }
    await sleep(100);
  }
  throw new Error(description + (error ? ": " + error.message : ""));
}

const put = (path, data) => writeFile(path, JSON.stringify(data, null, 2) + "\n");
try {
  assert(cli && existsSync(cli), "Sestavte Takt CLI nebo nastavte TAKT_CLI.");
  assert(browserExe && existsSync(browserExe), "Je potřeba Edge/Chrome nebo TAKT_DESIGNER_BROWSER.");
  await mkdir(join(projectDir, "web"), { recursive: true });
  for (const file of ["ContractDemo.taktproj", "ContractDemo.takt", "WaterTank.contract.json", "Message.contract.json"])
    await copyFile(join(example, file), join(projectDir, file));
  const project = join(projectDir, "ContractDemo.taktproj");
  await put(join(projectDir, "web", "site.json"), {
    schemaVersion: 1, id: "smoke", title: "Designer smoke", defaultPage: "main",
    frame: { brand: "Takt", caption: "Designer smoke", providerBadge: "Simulace" },
    pages: ["main.json"], navigation: [{ page: "main", label: "Hlavní", icon: "overview" }],
    libraries: [], theme: { accent: "#21675e", canvas: "#edf4f2" }, assets: { plan: "assets/plan.svg" }, state: {}
  });
  await mkdir(join(projectDir, "web", "assets"));
  await writeFile(join(projectDir, "web", "assets", "plan.svg"), '<svg xmlns="http://www.w3.org/2000/svg" width="400" height="300"/>\n');
  const pageFile = join(projectDir, "web", "main.json");
  await put(pageFile, { id: "main", title: "Hlavní", description: "Test vazby na katalog", header: "full", body: { type: "column", children: [] } });
  execFileSync(cli, ["build", project], { timeout: 60000, windowsHide: true, stdio: "pipe" });
  const host = child(process.execPath, [join(here, "server.mjs"), "--no-window", "--port", "0", "--project", project, "--shared-library", temporary], {
    env: { ...process.env, LOCALAPPDATA: join(temporary, "local") }
  });
  const base = await until("Designer nenastartoval", () => host.log.match(/http:\/\/127\.0\.0\.1:\d+/)?.[0]);
  const browser = child(browserExe, [
    "--headless=new", "--disable-gpu", "--no-first-run", "--disable-extensions", "--disable-background-networking",
    "--remote-debugging-address=127.0.0.1", "--remote-debugging-port=0", "--user-data-dir=" + profileDir,
    "about:blank"
  ]);
  const port = await until("Prohlížeč neposkytl ladicí port", async () =>
    (await readFile(join(profileDir, "DevToolsActivePort"), "utf8")).split(/\r?\n/)[0]);
  const tab = await until("Prohlížeč neotevřel kartu", async () => {
    const res = await fetch("http://127.0.0.1:" + port + "/json/list", { signal: AbortSignal.timeout(1000) });
    return (await res.json()).find(t => t.type === "page" && t.webSocketDebuggerUrl);
  });
  ws = new WebSocket(tab.webSocketDebuggerUrl);
  await new Promise((ok, fail) => {
    ws.addEventListener("open", ok, { once: true });
    ws.addEventListener("error", fail, { once: true });
    setTimeout(() => fail(new Error("Nelze připojit prohlížeč.")), 3000).unref();
  });
  let next = 0;
  function cdp(method, params = {}) {
    const id = ++next;
    return new Promise((ok, fail) => {
      const timer = setTimeout(() => finish(null, new Error("Timeout " + method)), 8000);
      function finish(result, error) {
        clearTimeout(timer);
        ws.removeEventListener("message", receive);
        if (error) fail(error); else ok(result);
      }
      function receive(event) {
        const answer = JSON.parse(event.data);
        if (answer.id !== id) return;
        finish(answer.result, answer.error && new Error(answer.error.message));
      }
      ws.addEventListener("message", receive);
      ws.send(JSON.stringify({ id, method, params }));
    });
  }
  async function js(expression) {
    const response = await cdp("Runtime.evaluate", { expression, returnByValue: true });
    if (response.exceptionDetails) throw new Error(response.exceptionDetails.exception?.description ?? response.exceptionDetails.text);
    return response.result.value;
  }
  await cdp("Page.navigate", { url: base + "/designer/?lang=en" });
  await until("Projekt a katalog se nenačetly", () => js("window.designer?.active?.id === 'main' && window.designer.env.catalog.devices.some(d => d.id.startsWith('contract:limit:'))"));
  await js("Array.from(document.querySelectorAll('[role=tab]')).find(e => e.textContent.trim() === 'Components').click()");
  await js("(() => { const input = document.querySelector('[data-key=\"catalog-search\"]'); input.value = 'limit'; input.dispatchEvent(new Event('input',{bubbles:true})); })()");
  const row = "Array.from(document.querySelectorAll('[role=treeitem]')).find(e => e.title.startsWith('contract:limit:'))";
  await until("Kontrakt limitu se neukázal v katalogu", () => js("Boolean(" + row + ")"));
  await js("(" + row + ").dispatchEvent(new MouseEvent('dblclick',{bubbles:true}))");
  await until("Vložení nevytvořilo změnu", () => js("window.designer.workspace.dirtyFiles().length === 1"));
  assert.deepEqual(await js("window.designer.diagnostics.filter(d => d.severity === 'error')"), []);
  await js("document.querySelector('.qat [title=\"Save (Ctrl+S)\"]').click()");
  await until("Uložení stránky nedokončeno", () => js("!window.designer.saving && window.designer.workspace.dirtyFiles().length === 0"));
  const persisted = await readFile(pageFile, "utf8");
  assert.match(persisted, /contract:limit:/);
  await cdp("Page.reload");
  await until("Uložená vazba se z projektu znovu nenačetla", () =>
    js("JSON.stringify(window.designer?.activeRoot()?.node ?? {}).includes('contract:limit:')"));
  // The page's colour scheme in the surface follows the ribbon and changes no project file.
  const surfaceTheme = "document.querySelector('.sheet iframe').contentDocument.documentElement.dataset.theme";
  await until("Plocha po obnovení nenaběhla", () => js("Boolean(window.designer?.surface.window?.taktSurface && " + surfaceTheme + ")"));
  await js("window.designer.setPageScheme('dark')");
  await until("Plocha nepřešla do tmavého režimu", () => js(surfaceTheme + " === 'dark'"));
  assert.equal(await js("JSON.parse(localStorage.getItem('takt-designer')).pageScheme"), "dark");
  await js("window.designer.setPageScheme('light')");
  await until("Plocha nepřešla do světlého režimu", () => js(surfaceTheme + " === 'light'"));
  assert.equal(await js("window.designer.workspace.dirtyFiles().length"), 0);
  // The displays belong to the web; the surface shows where the chosen one ends.
  const fold = "(() => { const f = document.querySelector('.display-fold'); return f.hidden ? null : f.offsetTop; })()";
  const caption = "document.querySelector('.sheet-caption').textContent";
  const surfaceView = "document.querySelector('.sheet iframe').contentWindow";
  await js("window.designer.setDisplay('tablet-large')");
  await until("Stránka se má vejít na displej", () => js(fold + " === null && " + caption + ".includes('1280 × 800 px · the page fits')"));
  await js("window.designer.setDisplaySize(1280, 240)");
  await js(`window.designer.run({ label: "Texty", operations: [{ file: "main.json", op: "add", path: "/body/children/-", value: { type: "column", children: Array.from({ length: 30 }, (_, i) => ({ type: "text", text: "Řádek " + i })) } }] })`);
  await until("Chybí čára konce displeje", () => js(fold + " === 240 && " + caption + ".includes('the page exceeds the display by')"));
  assert.equal(await js(surfaceView + ".document.querySelector('.sidebar').offsetHeight"), 240);
  await js("window.designer.setMode('preview')");
  await until("Náhled nemá výšku displeje", () => js(surfaceView + ".innerHeight === 240 && " + fold + " === null && " + surfaceView + ".document.documentElement.scrollHeight > 240"));
  await js("window.designer.setMode('design')");
  await js("window.designer.undo()");
  await js("window.designer.editDisplays()");
  await until("Oddíl s displeji není vidět", () => js("(() => { const f = document.querySelector('[data-key=\"display:width:0\"]')?.getBoundingClientRect(); return Boolean(f && f.top > 0 && f.bottom < innerHeight); })()"));
  await js("(() => { const i = document.querySelector('[data-key=\"display:width:2\"]'); i.value = 1100; i.dispatchEvent(new Event('change', { bubbles: true })); })()");
  await until("Velikost displeje se nezapsala do webu", () => js("window.designer.workspace.files.get('site.json').displays?.[2].width === 1100"));
  await js("window.designer.setDisplay('tablet-small')");
  await until("Plocha nemá upravenou šířku", () => js(surfaceView + ".innerWidth === 1100"));
  await js("window.designer.undo()");
  await js("window.designer.setDisplay('desktop'), window.designer.inspectSite = false, window.designer.render()");
  assert.equal(await js("window.designer.workspace.dirtyFiles().length"), 0);
  // The focused zoom slider stays in place and the value next to it follows.
  const zoomText = "document.querySelector('.statusbar').innerText";
  await js("(() => { const s = window.zoomSlider = document.querySelector('.statusbar input'); s.focus(); s.value = 75; s.dispatchEvent(new Event('input', { bubbles: true })); })()");
  await until("Hodnota lupy nesleduje posuvník", () => js(zoomText + ".includes('75 %')"));
  assert.equal(await js("document.activeElement === window.zoomSlider && window.zoomSlider.isConnected"), true);
  await js("window.designer.setZoom(1.5)");
  await until("Posuvník nesleduje změnu lupy", () => js(zoomText + ".includes('150 %') && window.zoomSlider.value === '150'"));
  await js("(() => { const b = document.querySelector('.statusbar [title^=\"Fit\"]'); b.focus(); b.click(); })()");
  await until("Tlačítko nepřizpůsobilo lupu oknu", () => js("window.designer.fit && " + zoomText + ".includes('Fit') && document.activeElement.title.startsWith('Fit')"));
  // A placed element is one row in the tree; mouse, arrows and Delete work on it as a whole.
  await js(`window.designer.run({ label: "Plocha", operations: [{ file: "main.json", op: "add", path: "/body/children/-", value: {
    type: "canvas", asset: "plan", label: "Plocha", width: 400, height: 300, children: [{ type: "place", x: 100, y: 100, w: 80, h: 60, child: { type: "text", text: "Umístěný text" } }] } }] })`);
  const canvas = "window.designer.activeRoot().node.children.at(-1)";
  const placed = canvas + ".children[0]";
  const textRow = "Array.from(document.querySelectorAll('[role=treeitem]')).filter(e => e.textContent.includes('Umístěný'))";
  await js("Array.from(document.querySelectorAll('[role=tab]')).find(e => e.textContent.trim() === 'Elements').click()");
  await until("Umístěný prvek není ve stromu jedním řádkem", () => js(textRow + ".length === 1 && " + textRow + "[0].textContent.includes('Umístěný text')"));
  await js(textRow + "[0].click()");
  const box = await until("Umístěný prvek není vybraný na ploše", () => js(`(() => {
    const r = document.querySelector(".ov-select")?.getBoundingClientRect();
    return window.designer.selection[0]?.node === ${placed} && r && { x: r.x + r.width / 2, y: r.y + r.height / 2 };
  })()`));
  const mouse = (type, x, y, buttons) => cdp("Input.dispatchMouseEvent", { type, x, y, button: "left", buttons, clickCount: 1 });
  const key = async (name, modifiers = 0) => { for (const type of ["keyDown", "keyUp"]) await cdp("Input.dispatchKeyEvent", { type, key: name, code: name, modifiers, windowsVirtualKeyCode: { ArrowLeft: 37, ArrowUp: 38, ArrowRight: 39, ArrowDown: 40, Delete: 46 }[name] }); };
  await mouse("mousePressed", box.x, box.y, 1);
  for (const step of [10, 20, 30]) await mouse("mouseMoved", box.x + step, box.y + step, 1);
  await mouse("mouseReleased", box.x + 30, box.y + 30, 0);
  await until("Tažení myší prvek neposunulo", () => js(placed + ".x > 100 && " + placed + ".y > 100"));
  const x = await js(placed + ".x");
  await key("ArrowRight");
  await until("Šipka prvek neposunula", () => js(placed + ".x === " + (x + 1)));
  // A strip 4 units wide keeps its handles outside: they resize it, its middle moves it.
  await js("window.designer.run(window.designer.commands.geometry(window.designer.selectedTargets(), [{ w: 4, h: 60 }]))");
  const at = selector => js(`(() => { const r = document.querySelector("${selector}")?.getBoundingClientRect(); return r && { x: r.x + r.width / 2, y: r.y + r.height / 2, w: r.width }; })()`);
  const strip = await until("Úzký prvek nemá úchyty", async () => {
    const box = await at(".ov-select");
    return box?.w < 12 && await js("document.querySelectorAll('.ov-handle').length === 4") && box;
  });
  const drag = async (from, dx, dy) => {
    await mouse("mousePressed", from.x, from.y, 1);
    for (const part of [0.4, 0.7, 1]) await mouse("mouseMoved", from.x + dx * part, from.y + dy * part, 1);
    await mouse("mouseReleased", from.x + dx, from.y + dy, 0);
  };
  const size = () => js("[" + placed + ".w, " + placed + ".h]");
  const left = await js(placed + ".x");
  await drag(strip, 30, 0);
  await until("Tažení za střed úzký prvek neposunulo", () => js(placed + ".x > " + (left + 5)));
  assert.deepEqual(await size(), [4, 60]);
  await sleep(300);
  await drag(await at(".ov-handle[data-corner=se]"), 6, 0);
  await until("Úchyt nezměnil šířku", async () => (await size())[0] !== 4);
  assert((await size())[0] < 15 && (await size())[1] === 60, "velikost " + await size());
  // Ctrl+arrows resize from the top left corner, Shift makes the step 10.
  const edges = () => js("(n => [n.x - n.w / 2, n.y - n.h / 2, n.w, n.h])(" + placed + ")");
  await js("window.designer.run(window.designer.commands.geometry(window.designer.selectedTargets(), [{ x: 100, y: 100, w: 20, h: 60 }]))");
  await key("ArrowRight", 2);
  await key("ArrowUp", 2 + 8);
  assert.deepEqual(await edges(), [90, 70, 21, 50]);
  for (let i = 0; i < 3; i++) await key("ArrowLeft", 2 + 8);
  assert.deepEqual(await edges(), [90, 70, 2, 50]);
  await key("Delete");
  await until("Delete prvek neodstranil", () => js(canvas + ".children.length === 0"));
  await js("window.designer.save()");
  await until("Uložení plochy nedokončeno", () => js("!window.designer.saving && window.designer.workspace.dirtyFiles().length === 0"));
  await cdp("Page.navigate", { url: base + "/runtime/?project=edited" });
  await until("Náhled nevykreslil vložený ovládací prvek", () => js(
    "(() => { const reading=document.querySelector('#app .reading')?.textContent.trim(); return Boolean(reading && Number.isFinite(Number.parseFloat(reading))); })()"
  ));
  // The editor is English without any Czech left; the web keeps its own language.
  await cdp("Page.navigate", { url: base + "/designer/" });
  await until("The Designer did not start again", () => js("window.designer?.active?.id === 'main'"));
  await js("window.designer.setLanguage('en')");
  const tabs = "Array.from(document.querySelectorAll('[role=tab]')).map(e => e.textContent.trim())";
  const pageLanguage = "document.querySelector('.sheet iframe').contentDocument.documentElement.lang";
  const surfaceReady = "Boolean(document.querySelector('.sheet iframe').contentDocument.querySelector('main'))";
  const showsLanguage = (language, tab) => js("document.documentElement.lang === '" + language + "' && window.designer?.active?.id === 'main' && " + tabs + ".includes('" + tab + "')");
  await until("The Designer is not in English", () => showsLanguage("en", "Components"));
  await until("The surface did not start", () => js(surfaceReady));
  assert.equal(await js(pageLanguage), "cs", "a web without the key is Czech");
  const czech = "(document.body.innerText + Array.from(document.querySelectorAll('[title],[aria-label],[placeholder]')).map(e => [e.title, e.ariaLabel, e.placeholder].join(' ')).join(' ')).match(/[^\\s]*[ěščřžýáíéúůťďň][^\\s]*/gi)";
  const allowed = ["Čeština", "Hlavní", "Číselné", "nastavení"];   // the language itself and texts of the project
  for (const tab of ["Home", "Insert", "Arrange", "View", "Simulation"]) {
    await js("Array.from(document.querySelectorAll('.ribbon [role=tab], [role=tab]')).find(e => e.textContent.trim() === '" + tab + "').click()");
    await sleep(100);
    assert.deepEqual((await js(czech) ?? []).filter(word => !allowed.some(text => word.includes(text))), [], "Czech texts on the tab " + tab);
  }
  // The switch reloads the editor in Czech.
  await js("window.designer.setLanguage('cs')");
  await until("The Designer did not switch to Czech", () => showsLanguage("cs", "Komponenty"));
  await until("The surface did not start in Czech", () => js(surfaceReady));
  await js("window.designer.run({ label: 'Language', operations: [{ file: 'site.json', op: 'add', path: '/language', value: 'en' }] })");
  await until("Plocha nepřešla do jazyka webu", () => js(pageLanguage + " === 'en'"));
  assert.deepEqual(await js("window.designer.diagnostics.filter(d => d.severity === 'error')"), []);
  await js("window.designer.save()");
  await until("Uložení jazyka nedokončeno", () => js("!window.designer.saving && window.designer.workspace.dirtyFiles().length === 0"));
  assert.equal(JSON.parse(await readFile(join(projectDir, "web", "site.json"), "utf8")).language, "en");
  await cdp("Page.navigate", { url: base + "/runtime/?project=edited" });
  await until("Anglický web nemá anglické texty", () => js("document.documentElement.lang === 'en' && Boolean(document.querySelector('[aria-label=\"Site navigation\"]'))"));
  success = true;
  console.log("Designer: browser PASS (project → catalog binding → save → reload → page scheme → displays → zoom → placed element → resize → runtime preview → English and Czech editor → English web).");
} finally {
  // Edge may hand over to a process of its own, which kill() below cannot reach.
  if (ws?.readyState === WebSocket.OPEN) {
    const closed = new Promise(ok => ws.addEventListener("close", ok, { once: true }));
    ws.send(JSON.stringify({ id: 0, method: "Browser.close" }));
    await Promise.race([closed, sleep(5000)]);
  }
  ws?.close();
  for (const proc of children.reverse()) {
    if (proc.pid && proc.exitCode === null && proc.signalCode === null) proc.kill();
    if (!success && proc.log) console.error(proc.log.trim().slice(-3000));
  }
  if (success) {
    const actual = await realpath(temporary);
    const under = relative(tempRoot, actual);
    if (under && !isAbsolute(under) && !under.startsWith(".." + sep) && under.startsWith("takt-designer-smoke-"))
      await rm(actual, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 });
  } else console.error("Dočasný adresář zůstal pro kontrolu: " + temporary);
}
