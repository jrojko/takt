// Stores the web runtime for takt, which embeds it and packs the web during the Mosaic compile. Run it after a change of the runtime:
//   node TaktWeb/runtime/build-runtime.mjs
// The build of takt compares sources.txt with the runtime sources and fails when this step was forgotten.
import { createHash } from "node:crypto";
import { mkdir, readFile, writeFile } from "node:fs/promises";
import { buildRuntime } from "./runtime-package.mjs";

const output = new URL("../../TaktCompiler/src/Takt.Interop.Mosaic/WebRuntime/", import.meta.url);
const runtime = await buildRuntime();
await mkdir(output, { recursive: true });
await writeFile(new URL("runtime.js", output), runtime.script);
await writeFile(new URL("style.css", output), runtime.style);
await writeFile(new URL("page-cs.html", output), runtime.pages.cs);
await writeFile(new URL("page-en.html", output), runtime.pages.en);
await writeFile(new URL("redirect.html", output), runtime.redirect);
const lines = [];
for (const name of runtime.sources) {
  lines.push(name + " " + createHash("sha256").update(await readFile(new URL(name, import.meta.url))).digest("hex"));
}
await writeFile(new URL("sources.txt", output), lines.join("\n") + "\n");
