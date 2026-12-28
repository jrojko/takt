// Local host of the Designer prototype. Serves the Designer and the Runtime,
// exposes the open Takt project through a small JSON API, shows the native
// Windows file dialog for .taktproj and opens the Designer as an application window
// (Edge --app). Listens on 127.0.0.1 only.
//
//   node TaktWeb/designer/server.mjs [--project <.taktproj|folder>]
//        [--shared-library <folder>] [--port <n>] [--no-window]

import { AsyncLocalStorage } from "node:async_hooks";
import { spawn } from "node:child_process";
import { existsSync } from "node:fs";
import { cp, mkdir, readdir, readFile, writeFile } from "node:fs/promises";
import { createServer } from "node:http";
import { homedir } from "node:os";
import { dirname, extname, join, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";
import { packWeb } from "./host/pack-web.mjs";
import { ProjectHost } from "./host/project-host.mjs";
import { planUpload, suggestedAddress, upload } from "./host/upload-web.mjs";
import { readPort } from "./launch-port.mjs";
import { LANGUAGES, setLanguageSource, tr } from "./src/i18n.js";

// Answers follow the language of the window that asks; the console and files
// made without a window follow TAKT_DESIGNER_LANGUAGE or the system.
const systemLanguage = /^(cs|sk)\b/i.test(Intl.DateTimeFormat().resolvedOptions().locale) ? "cs" : "en";
const defaultLanguage = LANGUAGES.includes(process.env.TAKT_DESIGNER_LANGUAGE) ? process.env.TAKT_DESIGNER_LANGUAGE : systemLanguage;
const requestLanguage = new AsyncLocalStorage();
setLanguageSource(() => requestLanguage.getStore() ?? defaultLanguage);

const args = process.argv.slice(2);
const option = name => {
  const index = args.indexOf(name);
  return index >= 0 ? args[index + 1] : undefined;
};
const root = fileURLToPath(new URL("..", import.meta.url));            // TaktWeb
const repository = resolve(root, "..");
const settingsFile = join(process.env.LOCALAPPDATA ?? homedir(), "Takt", "WebDesigner", "settings.json");
const settings = await readFile(settingsFile, "utf8").then(JSON.parse).catch(() => ({ recent: [] }));
const host = new ProjectHost({ sharedLibrary: option("--shared-library") ?? settings.sharedLibrary ?? defaultLibrary() });

// An existing folder wins, so another language never hides a library in use.
function defaultLibrary() {
  const folders = [["cs", "Knihovna widgetů"], ["en", "Widget library"]].map(([id, name]) => ({ id, path: join(homedir(), "Documents", "Takt", name) }));
  return (folders.find(folder => existsSync(folder.path)) ?? folders.find(folder => folder.id === defaultLanguage)).path;
}

const samples = join(root, "designer", "fixtures", "shared-widgets");
const types = {
  ".html": "text/html", ".css": "text/css", ".js": "text/javascript", ".mjs": "text/javascript", ".json": "application/json",
  ".svg": "image/svg+xml", ".png": "image/png", ".jpg": "image/jpeg", ".jpeg": "image/jpeg", ".webp": "image/webp", ".ico": "image/x-icon"
};
const clients = new Set();
let uploadPlan = null;      // what the user is asked to confirm
let uploading = false;

host.subscribe(event => {
  for (const client of clients) client.write("data: " + JSON.stringify(event) + "\n\n");
});

function uploadProgress(text) {
  for (const client of clients) client.write("data: " + JSON.stringify({ kind: "upload", text }) + "\n\n");
}

async function saveSettings() {
  await mkdir(resolve(settingsFile, ".."), { recursive: true });
  await writeFile(settingsFile, JSON.stringify(settings, null, 2) + "\n");
}

async function openProject(target) {
  const project = await host.open(target);
  // Recent entries are .taktproj files; folder entries of older versions are
  // replaced by the file they opened.
  settings.recent = [project.path, ...(settings.recent ?? []).filter(item => item !== project.path && item !== project.folder)].slice(0, 8);
  await saveSettings();
  return project;
}

// Sample libraries shipped with the prototype: one folder per namespace.
async function sampleLibraries() {
  try {
    return (await readdir(samples, { withFileTypes: true })).filter(entry => entry.isDirectory() && /^[a-z][a-z0-9-]*$/.test(entry.name)).map(entry => entry.name);
  } catch {
    return [];
  }
}

// Modern Windows folder picker (IFileOpenDialog via .NET FolderBrowserDialog
// in PowerShell 7). The owner window keeps it above the Designer.
function folderDialog(initial) {
  return windowsDialog(`
$dialog = New-Object System.Windows.Forms.FolderBrowserDialog
$dialog.Description = '${tr("Choose the folder of the shared widget library")}'
$dialog.UseDescriptionForTitle = $true
$dialog.ShowNewFolderButton = $true
if ($env:TAKT_INITIAL -and (Test-Path $env:TAKT_INITIAL)) { $dialog.InitialDirectory = $env:TAKT_INITIAL }
if ($dialog.ShowDialog($owner) -eq 'OK') { [Console]::Out.Write($dialog.SelectedPath) }`, initial);
}

function projectDialog(initial) {
  return windowsDialog(`
$dialog = New-Object System.Windows.Forms.OpenFileDialog
$dialog.Title = '${tr("Open a Takt project")}'
$dialog.Filter = '${tr("Takt project")} (*.taktproj)|*.taktproj'
$dialog.CheckFileExists = $true
$dialog.Multiselect = $false
if ($env:TAKT_INITIAL -and (Test-Path $env:TAKT_INITIAL)) { $dialog.InitialDirectory = $env:TAKT_INITIAL }
if ($dialog.ShowDialog($owner) -eq 'OK') { [Console]::Out.Write($dialog.FileName) }`, initial);
}

// Runs a Windows Forms dialog in PowerShell; the chosen path comes back on
// stdout as UTF-8, so folders with diacritics survive.
function windowsDialog(body, initial) {
  const script = `
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
Add-Type -AssemblyName System.Windows.Forms
[System.Windows.Forms.Application]::EnableVisualStyles()
$owner = New-Object System.Windows.Forms.Form -Property @{ TopMost = $true; ShowInTaskbar = $false; Width = 0; Height = 0; StartPosition = 'CenterScreen' }
$owner.Show(); $owner.Hide()${body}
$owner.Dispose()`;
  const shell = existsSync("C:/Program Files/PowerShell/7/pwsh.exe") ? "C:/Program Files/PowerShell/7/pwsh.exe" : "powershell.exe";
  return new Promise((resolvePath, reject) => {
    const child = spawn(shell, ["-NoProfile", "-STA", "-Command", script], {
      windowsHide: true, env: { ...process.env, TAKT_INITIAL: initial ?? "" }
    });
    const out = [];
    let err = "";
    child.stdout.on("data", chunk => out.push(chunk));
    child.stderr.on("data", chunk => { err += chunk; });
    child.on("error", reject);
    child.on("close", code => code === 0 ? resolvePath(Buffer.concat(out).toString("utf8").trim() || null) : reject(new Error(err.trim() || tr("The dialog failed."))));
  });
}

function taktExecutable() {
  const candidates = [option("--takt"), settings.takt, join(repository, "TaktCompiler/src/Takt.Cli/bin/Debug/net10.0/takt.exe"),
    join(repository, "TaktCompiler/src/Takt.Cli/bin/Release/net10.0/takt.exe")].filter(Boolean);
  return candidates.find(path => existsSync(path)) ?? null;
}

function runBuild() {
  const takt = taktExecutable();
  const project = host.require();
  if (!takt) return Promise.resolve({ ok: false, output: tr("The Takt compiler was not found. Build the project in Mosaic or with the command takt build.") });
  return new Promise(done => {
    const child = spawn(takt, ["build", project.file], { cwd: project.directory, windowsHide: true });
    let output = "";
    child.stdout.on("data", chunk => { output += chunk; });
    child.stderr.on("data", chunk => { output += chunk; });
    child.on("error", error => done({ ok: false, output: error.message }));
    child.on("close", code => done({ ok: code === 0, output: output.trim() }));
  });
}

async function body(request) {
  const chunks = [];
  for await (const chunk of request) chunks.push(chunk);
  return Buffer.concat(chunks);
}

function send(response, status, value) {
  response.writeHead(status, { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store" });
  response.end(JSON.stringify(value));
}

async function api(request, response, url) {
  const route = request.method + " " + url.pathname;
  const path = url.searchParams.get("path");
  switch (route) {
    case "GET /api/state":
      return send(response, 200, { project: host.describe(), recent: settings.recent ?? [], sharedLibrary: host.sharedLibrary, samples: await sampleLibraries(), takt: Boolean(taktExecutable()) });
    case "POST /api/open-dialog": {
      const last = settings.recent?.[0];
      const file = await projectDialog(last && /\.taktproj$/i.test(last) ? dirname(last) : last);
      if (!file) return send(response, 200, { cancelled: true });
      return send(response, 200, { project: await openProject(file) });
    }
    case "POST /api/open":
      return send(response, 200, { project: await openProject(JSON.parse(await body(request)).path) });
    case "POST /api/web-folder":
      return send(response, 200, { project: await host.setWebFolder(JSON.parse(await body(request)).folder) });
    case "POST /api/shared-folder": {
      // Without a folder in the request the Windows folder dialog asks for one.
      const requested = JSON.parse(await body(request) || "{}").folder;
      const folder = requested ?? await folderDialog(host.sharedLibrary);
      if (!folder) return send(response, 200, { cancelled: true });
      host.setSharedLibrary(folder);
      settings.sharedLibrary = host.sharedLibrary;
      await saveSettings();
      return send(response, 200, { folder: host.sharedLibrary });
    }
    case "POST /api/shared-sample": {
      // Copies a sample library shipped with the prototype into the shared folder.
      const { namespace } = JSON.parse(await body(request));
      if (!/^[a-z][a-z0-9-]*$/.test(namespace ?? "") || !existsSync(join(samples, namespace))) return send(response, 404, { error: tr("The sample library {0} does not exist.", namespace) });
      const target = join(host.sharedLibrary, namespace);
      if (existsSync(target)) return send(response, 409, { error: tr("The library {0} is already in the folder.", namespace) });
      await cp(join(samples, namespace), target, { recursive: true });
      return send(response, 200, { folder: host.sharedLibrary });
    }
    case "POST /api/close":
      host.close();
      return send(response, 200, {});
    case "GET /api/catalog": {
      const catalog = await host.catalog();
      if (catalog.status !== "ok") return send(response, 404, catalog);
      response.writeHead(200, { "Content-Type": "application/json; charset=utf-8", "Cache-Control": "no-store", "X-Catalog-Modified": catalog.modified });
      return response.end(catalog.text);
    }
    case "GET /api/catalog-status":
      return send(response, 200, await host.catalog().then(({ text, ...rest }) => rest));
    case "POST /api/build":
      return send(response, 200, await runBuild());
    case "POST /api/pack":
      return send(response, 200, await packWeb(host));
    case "GET /api/plc-address": {
      const project = host.require();
      return send(response, 200, { address: settings.plcAddresses?.[project.file] ?? await suggestedAddress(project) });
    }
    case "POST /api/plc-plan": {
      const { address } = JSON.parse(await body(request));
      const project = host.require();
      uploadPlan = null;
      const plan = await planUpload(project, host.describe().pack, address, uploadProgress);
      settings.plcAddresses = { ...settings.plcAddresses, [project.file]: address };
      await saveSettings();
      uploadPlan = { ...plan, id: String(Date.now()), project: project.file };
      return send(response, 200, { id: uploadPlan.id, address, revision: plan.revision, files: plan.files.map(file => ({ name: file.name, size: file.bytes.length })) });
    }
    case "POST /api/plc-upload": {
      // Exactly the files of the confirmed plan, once.
      const { id } = JSON.parse(await body(request));
      const plan = uploadPlan;
      if (uploading) return send(response, 400, { error: tr("An upload is already running.") });
      if (!plan || plan.id !== id || plan.project !== host.require().file) return send(response, 400, { error: tr("The upload is no longer valid. Start it again.") });
      uploadPlan = null;
      uploading = true;
      try {
        return send(response, 200, { files: await upload(plan, uploadProgress) });
      } finally {
        uploading = false;
      }
    }
    case "GET /api/web":
      if (!host.describe()?.hasWeb) return send(response, 404, { status: "missing" });
      return send(response, 200, await host.loadWeb());
    case "POST /api/web":
      return send(response, 200, { project: await host.createWeb(JSON.parse(await body(request)).title ?? host.require().name) });
    case "GET /api/shared":
      return send(response, 200, { files: await host.listShared(), folder: host.sharedLibrary });
    case "GET /api/file":
      return send(response, 200, await host.readOptional(path));
    case "PUT /api/file": {
      const { text, base } = JSON.parse(await body(request));
      const result = await host.write(path, text, base ?? null);
      return send(response, result.conflict ? 409 : 200, result);
    }
    case "DELETE /api/file": {
      const result = await host.remove(path, url.searchParams.get("base"));
      return send(response, result.conflict ? 409 : 200, result);
    }
    case "PUT /api/asset":
      return send(response, 200, await host.writeAsset(path, await body(request)));
    case "GET /api/events":
      response.writeHead(200, { "Content-Type": "text/event-stream", "Cache-Control": "no-store", Connection: "keep-alive" });
      response.write(": ok\n\n");
      clients.add(response);
      request.on("close", () => clients.delete(response));
      return;
    default:
      return send(response, 404, { error: tr("Unknown request") });
  }
}

async function serveFile(response, directory, relativePath) {
  const full = resolve(directory, "." + relativePath);
  const type = types[extname(full).toLowerCase()];
  if (!full.startsWith(directory.endsWith(sep) ? directory : directory + sep) || !type) {
    response.writeHead(404).end();
    return;
  }
  try {
    const bytes = await readFile(full);
    response.writeHead(200, { "Content-Type": type + (type.startsWith("text") || type.endsWith("json") ? "; charset=utf-8" : ""), "Cache-Control": "no-store" });
    response.end(bytes);
  } catch {
    response.writeHead(404).end();
  }
}

const server = createServer((request, response) => {
  const asked = request.headers["x-takt-language"];
  return requestLanguage.run(LANGUAGES.includes(asked) ? asked : undefined, () => handle(request, response));
});

async function handle(request, response) {
  response.setHeader("X-Takt-Web-Designer", "1");
  const url = new URL(request.url, "http://127.0.0.1");
  try {
    if (url.pathname.startsWith("/api/")) return await api(request, response, url);
    if (url.pathname === "/") {
      response.writeHead(302, { Location: "/designer/" }).end();
      return;
    }
    const name = decodeURIComponent(url.pathname);
    if (name.startsWith("/project/")) {
      const project = host.require();
      return await serveFile(response, project.webDirectory, name.slice("/project".length));
    }
    if (name.startsWith("/shared/")) return await serveFile(response, host.sharedLibrary, name.slice("/shared".length));
    if (name.endsWith("/")) return await serveFile(response, root, name + "index.html");
    return await serveFile(response, root, name);
  } catch (error) {
    if (!response.headersSent) send(response, error.status ?? 500, { error: error.message, code: error.code });
  }
}

const port = readPort(args, { ephemeral: true });
server.listen(port, "127.0.0.1", async () => {
  const address = "http://127.0.0.1:" + server.address().port + "/designer/";
  if (option("--project")) await openProject(option("--project"));
  console.log("Takt Web Designer: " + address);
  console.log(tr("Shared widget library: {0}", host.sharedLibrary));
  if (!args.includes("--no-window")) openWindow(address);
});

// An application window without browser chrome, so the Designer behaves
// like a desktop program. Falls back to the default browser.
function openWindow(address) {
  const edge = ["C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe", "C:/Program Files/Microsoft/Edge/Application/msedge.exe"].find(existsSync);
  if (edge) spawn(edge, ["--app=" + address, "--window-size=1600,1000"], { detached: true, stdio: "ignore" }).unref();
  else spawn("cmd", ["/c", "start", "", address], { detached: true, stdio: "ignore", windowsHide: true }).unref();
}
