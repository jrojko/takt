// Packs the web of the open project into the folder Mosaic sends to the PLC
// ("export.webDirectory" of the .taktproj, for example SendRoot/WWW). The
// work is done by pack-foxtrot-l.mjs, the same script as on the command line.

import { spawn } from "node:child_process";
import { existsSync } from "node:fs";
import { readFile } from "node:fs/promises";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { language, tr } from "../src/i18n.js";

const script = fileURLToPath(new URL("../../runtime/pack-foxtrot-l.mjs", import.meta.url));

// INDEX.HTM is written only when there is none or it is our redirect; the
// start page of another web (WebMaker) stays.
async function ownsIndex(directory) {
  const file = join(directory, "INDEX.HTM");
  return !existsSync(file) || (await readFile(file, "latin1")).includes("url=TKLIVE.HTM");
}

function run(args) {
  return new Promise(done => {
    const child = spawn(process.execPath, args, { windowsHide: true, env: { ...process.env, TAKT_DESIGNER_LANGUAGE: language() } });
    let output = "";
    child.stdout.on("data", chunk => { output += chunk; });
    child.stderr.on("data", chunk => { output += chunk; });
    child.on("error", error => done({ ok: false, output: error.message }));
    child.on("close", code => done({ ok: code === 0, output: output.trim() }));
  });
}

export async function packWeb(host) {
  const project = host.require();
  if (!project.packDirectory) return { ok: false, output: tr("The .taktproj file has no web folder for the PLC (\"export\": { \"webDirectory\": \"SendRoot/WWW\" }).") };
  if (!host.describe().hasWeb) return { ok: false, output: tr("The project has no web.") };
  const index = await ownsIndex(project.packDirectory);
  const result = await run([script, ...(index ? ["--index"] : []), project.webDirectory, project.packDirectory, host.sharedLibrary]);
  return {
    ...result, folder: host.describe().pack, foreignIndex: !index,
    // The bindings come from the compiler; without them the web cannot start.
    missingBindings: !existsSync(join(project.packDirectory, "TKBIND.JS"))
  };
}
