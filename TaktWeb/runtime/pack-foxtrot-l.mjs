import { copyFile, mkdir, readFile, writeFile } from "node:fs/promises";
import { extname, join, resolve, sep } from "node:path";
import { pathToFileURL } from "node:url";
import { gzipSync } from "node:zlib";
import { assembleProject, localFile } from "./model.js";
import { setLanguage, webLanguage } from "./i18n.js";
import { buildRuntime, withProject, withVersion } from "./runtime-package.mjs";

// takt mosaic-verify packs the web of a Takt project during the Mosaic compile (WebPackage.cs, the same output). This script serves the
// Web Designer, which packs with the runtime sources as they are now, and webs without a Takt project.
// --index also writes INDEX.HTM, so the PLC web server opens this web after login instead of WebMaker pages.
const options = process.argv.slice(2).filter(arg => arg.startsWith("--"));
const [projectDirectory, outputDirectory, sharedDirectory] = process.argv.slice(2).filter(arg => !arg.startsWith("--"));
if (!projectDirectory || !outputDirectory || options.some(option => option !== "--index")) {
  throw new Error("Usage: node pack-foxtrot-l.mjs [--index] <web project> <output> [shared library root]");
}
setLanguage(process.env.TAKT_DESIGNER_LANGUAGE);   // messages of the Designer window
const directoryUrl = path => pathToFileURL(resolve(path) + sep);
const base = directoryUrl(projectDirectory);
const shared = directoryUrl(sharedDirectory ?? join(projectDirectory, "shared"));
const output = resolve(outputDirectory);
const project = await assembleProject(async path => {
  const file = path.startsWith("shared:") ? localFile(path.slice(7), shared) : localFile(path, base);
  return JSON.parse(await readFile(file, "utf8"));
}, base);

await mkdir(output, { recursive: true });
const assets = {};
for (const [key, path] of Object.entries(project.site.assets ?? {})) {
  const extension = extname(path).slice(1).toUpperCase().replace(/^JPEG$/, "JPG");
  if (!/^[A-Z0-9]{1,3}$/.test(extension)) throw new Error(`CP-1001 asset extension: ${path}`);
  const file = `A${String(Object.keys(assets).length + 1).padStart(7, "0")}.${extension}`;
  await copyFile(localFile(path, base), join(output, file));
  assets[key] = file;
}
// Files load in any order; sorted, the same web always packs to the same bytes.
const sorted = map => [...map].sort(([a], [b]) => a < b ? -1 : a > b ? 1 : 0);
// The displays only serve the preview in the Designer.
const { displays, ...site } = project.site;
const packed = { site: { ...site, assets }, pages: sorted(project.pages), widgets: sorted(project.widgets) };
const scriptData = JSON.stringify(packed).replace(/[^\x20-\x7e]/g, char => "\\u" + char.charCodeAt(0).toString(16).padStart(4, "0"));
const runtime = await buildRuntime();
const script = withProject(scriptData, runtime.script);
await writeFile(join(output, "TKLIVE.JS"), script);
await writeFile(join(output, "TKLIVE.GZ"), gzipSync(script, { level: 9 }));
await writeFile(join(output, "TKLIVE.HTM"), withVersion(runtime.pages[webLanguage(site)], script));
await writeFile(join(output, "TKSTYLE.CSS"), runtime.style);
if (options.includes("--index")) await writeFile(join(output, "INDEX.HTM"), runtime.redirect);
