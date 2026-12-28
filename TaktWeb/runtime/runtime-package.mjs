// The runtime part of a PLC web: everything except the pages and widgets of one project. pack-foxtrot-l.mjs adds the project;
// build-runtime.mjs stores the result for takt, which packs the web during the Mosaic compile without Node.js.
import { createHash } from "node:crypto";
import { readFile } from "node:fs/promises";
import { fileURLToPath } from "node:url";
import { build } from "esbuild";
import { translate } from "./i18n.js";

const runtime = new URL("./", import.meta.url);

// Foxtrot sends static JS and CSS with a long cache lifetime.
export const version = bytes => createHash("sha256").update(bytes).digest("hex").slice(0, 12);

// TKLIVE.JS is the project data in one line followed by the bundled runtime.
export const withProject = (json, script) => `globalThis.TaktWebProject = ${json};\n${script}`;

export const withVersion = (html, script) => html.replace("{{script}}", version(script));

// The PLC server does not compress: TKLIVE.GZ is the script in gzip. The
// loader unpacks it with DecompressionStream and runs it once the document is
// parsed (as defer would); without that API or the file it loads TKLIVE.JS.
const loader = `<script>
  (function () {
    var v = "{{script}}";
    var parsed = new Promise(function (done) {
      if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", done); else done();
    });
    function run(script) { parsed.then(function () { document.head.appendChild(script); }); }
    function plain() { var s = document.createElement("script"); s.src = "TKLIVE.JS?v=" + v; run(s); }
    if (!window.DecompressionStream) return plain();
    fetch("TKLIVE.GZ?v=" + v, { cache: "force-cache" }).then(function (r) {
      if (!r.ok) throw new Error("HTTP " + r.status);
      return r.arrayBuffer();
    }).then(function (buffer) {
      var bytes = new Uint8Array(buffer);
      if (bytes[0] !== 0x1f || bytes[1] !== 0x8b) return new TextDecoder().decode(bytes);
      return new Response(new Blob([bytes]).stream().pipeThrough(new DecompressionStream("gzip"))).text();
    }).then(function (text) { var s = document.createElement("script"); s.text = text; run(s); }, plain);
  })();
  </script>`;

// A redirect, not a copy: one entry point, and the page anchor (#page) survives.
const redirect = `<!doctype html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta http-equiv="refresh" content="0; url=TKLIVE.HTM">
  <title>Takt</title>
  <script>location.replace("TKLIVE.HTM" + location.hash);</script>
</head>
<body><p><a href="TKLIVE.HTM">TKLIVE.HTM</a></p></body>
</html>
`;

export async function buildRuntime() {
  const bundle = await build({
    entryPoints: [fileURLToPath(new URL("start.js", runtime))], bundle: true, format: "iife", target: "es2022",
    define: { "import.meta.url": "location.href" }, absWorkingDir: fileURLToPath(runtime), write: false, metafile: true
  });
  const style = await readFile(new URL("style.css", runtime));
  const page = (await readFile(new URL("index.html", runtime), "utf8"))
    .replace('href="style.css"', `href="TKSTYLE.CSS?v=${version(style)}"`)
    .replace('<script type="module" src="start.js"></script>', loader);
  const pages = { en: page, cs: page.replace('<html lang="en">', '<html lang="cs">').replace("Loading the web project…", translate("cs", "Loading the web project…")) };
  if (/lang="en"|Loading/.test(pages.cs)) throw new Error("index.html: the text for the Czech page was not found");
  if (!page.includes("TKLIVE.GZ")) throw new Error("index.html: the start.js script element was not found");
  return {
    script: bundle.outputFiles[0].text, style, pages, redirect,
    sources: [...Object.keys(bundle.metafile.inputs), "index.html", "style.css", "runtime-package.mjs"].sort()
  };
}
