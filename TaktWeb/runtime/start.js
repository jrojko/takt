import { Runtime } from "./app.js";
import { loadProject } from "./model.js";
import { MockProvider } from "./mock-provider.js";
import { CatalogProvider, readCatalog } from "./catalog-provider.js";
import { PlcProvider, readIdentity } from "./plc-provider.js";
import { initScheme } from "./theme.js";
import { el } from "./ui.js";
import { setLanguage, tr, webLanguage } from "./i18n.js";

initScheme();

// PLC packages start live from their plain address. The unpacked runtime
// shows the sample house from ../demo unless the caller selects another project mode.
// ?project=edited shows the web project open in the Designer server, with a
// simulation built from that Takt project's component catalog.
const root = document.querySelector("#app");
const mode = globalThis.TaktWebProject ? "live" : new URLSearchParams(location.search).get("project");

function parseBindings(source) {
  const assignment = /^(?:\s*\/\/[^\n]*\n)*\s*window\.TaktExport\s*=\s*(\{[\s\S]*\})\s*;\s*$/.exec(source);
  if (!assignment) throw new Error(tr("Invalid file TKBIND.JS."));
  return JSON.parse(assignment[1]);
}

// The PLC server does not compress, so the build also writes TKBIND.GZ.
// A server that unpacked it already (Content-Encoding) delivers plain text.
async function unpack(response) {
  const bytes = new Uint8Array(await response.arrayBuffer());
  if (bytes[0] !== 0x1f || bytes[1] !== 0x8b) return new TextDecoder().decode(bytes);
  return new Response(new Blob([bytes]).stream().pipeThrough(new DecompressionStream("gzip"))).text();
}

async function fetchBindings(url, cache, compressed = false) {
  const response = await fetch(url, { cache });
  const name = url.pathname.split("/").pop();
  if (!response.ok) throw new Error(tr("The file {0} is not available (HTTP {1}).", name, response.status));
  return parseBindings(compressed ? await unpack(response) : await response.text());
}

// TKREV.JS (small, never cached) names the content hash of the bindings (the
// revision in older builds, whose addresses can differ); the large bindings
// then come from the browser cache, gzip first,
// TKBIND.JS when the browser cannot unpack it or TKBIND.GZ is missing. A copy
// with another hash (a half-finished upload) is fetched again.
// Builds without TKREV.JS load TKBIND.JS uncached as before.
async function loadBindings(base) {
  const response = await fetch(new URL("TKREV.JS", base), { cache: "no-store" });
  const text = response.ok ? await response.text() : "";
  const hash = /window\.TaktBindings\s*=\s*"([0-9a-f]{16})"/.exec(text)?.[1];
  const revision = /window\.TaktRevision\s*=\s*"([0-9a-f]{8})"/.exec(text)?.[1];
  if (!revision) return fetchBindings(new URL("TKBIND.JS", base), "no-store");
  const sources = globalThis.DecompressionStream ? [["TKBIND.GZ", true], ["TKBIND.JS", false]] : [["TKBIND.JS", false]];
  let failure;
  for (const [file, compressed] of sources) {
    const url = new URL(file + "?v=" + (hash ?? revision), base);
    try {
      const cached = await fetchBindings(url, "force-cache", compressed);
      return cached.revision === revision && (!hash || cached.contentHash === hash) ? cached : await fetchBindings(url, "reload", compressed);
    } catch (error) {
      failure = error;
    }
  }
  throw failure;
}

// Another program in the PLC needs the bindings of that program. The files may
// still be on their way, so the page loads again at most every 30 seconds.
function reloadLater() {
  if (reloadLater.timer) return;
  reloadLater.timer = setTimeout(() => location.reload(), Math.max(0, 30_000 - performance.now()));
}

async function start() {
  if (mode === "live") {
    const base = new URL("./", location.href);
    const stored = globalThis.TaktWebProject;
    if (stored) setLanguage(webLanguage(stored.site));
    const liveProject = stored
      ? { site: stored.site, pages: new Map(stored.pages), widgets: new Map(stored.widgets), base }
      : loadProject(base, new URL("shared/", base));
    // The program is identified before its bindings are read: bindings that
    // belong to a later or an earlier program are then never used for a write.
    const [project, [identity, bindings]] = await Promise.all([liveProject, (async () => {
      const identity = await readIdentity(base).catch(() => undefined);   // builds before D-107 have no TKRUN.XML
      return [identity, await loadBindings(base)];
    })()]);
    setLanguage(webLanguage(project.site));
    if (bindings.program && identity === undefined) throw new Error(tr("Cannot read the fingerprint of the program in the PLC."));
    const provider = new PlcProvider(bindings, project.site.components, { base, identity, programChanged: reloadLater });
    const runtime = new Runtime(root, project, provider);
    runtime.mount();
    provider.start();
    addEventListener("pagehide", () => provider.stop());
    addEventListener("pageshow", () => provider.start());
    return;
  }
  if (mode !== "edited") return new Runtime(root, await loadProject(new URL("../demo/", import.meta.url)), new MockProvider()).mount();
  const base = new URL("/project/", location.href);
  const [project, catalog] = await Promise.all([
    loadProject(base, new URL("/shared/", location.href)),
    fetch("/api/catalog").then(response => {
      if (!response.ok) throw new Error(tr("The component catalog of the project is missing. Build the project."));
      return response.json();
    })
  ]);
  setLanguage(webLanguage(project.site));
  const provider = new CatalogProvider(readCatalog(catalog), project.site.components);
  new Runtime(root, project, provider).mount();
}

start().catch(error => {
  const message = el("p", "loading", tr("The web project cannot be opened. {0}", error.message));
  message.setAttribute("role", "alert");
  root.replaceChildren(message);
});
