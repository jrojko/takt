// Bundles the extension and the page of the dependency graph into dist/.
import { copyFileSync, mkdirSync, rmSync } from "node:fs";
import { createRequire } from "node:module";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { build } from "esbuild";

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const dist = path.join(root, "dist");
rmSync(dist, { recursive: true, force: true });
mkdirSync(dist);
const common = { absWorkingDir: root, bundle: true, sourcemap: true, logLevel: "warning" };
await Promise.all([
  build({ ...common, entryPoints: ["src/extension.ts"], outfile: "dist/extension.js", platform: "node", format: "cjs", target: "node20", external: ["vscode"] }),
  build({ ...common, entryPoints: ["src/webview/graph.ts"], outfile: "dist/webview.js", platform: "browser", format: "iife", target: "es2022" }),
]);
// ELK.js stays a separate unmodified file with its licence (THIRD-PARTY-NOTICES.md).
const elk = path.dirname(createRequire(import.meta.url).resolve("elkjs/package.json"));
copyFileSync(path.join(elk, "lib", "elk.bundled.js"), path.join(dist, "elk.bundled.js"));
copyFileSync(path.join(elk, "LICENSE.md"), path.join(dist, "elk-LICENSE.md"));
// The licence of Takt is kept once, in the root of the repository; vsce packs only files of this folder.
for (const name of ["LICENSE", "LICENSE-EXCEPTION.md", "NOTICE"]) copyFileSync(path.join(root, "..", name), path.join(root, name));
