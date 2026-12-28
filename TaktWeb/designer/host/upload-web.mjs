// Sends the packed web to the PLC over EPSNET, without the program and
// without a restart. Only files that differ are written, each is read back.
// The bindings (TKBIND, TKREV) belong to the program and stay: a PLC running
// another build, or another project, is refused.

import { readdir, readFile } from "node:fs/promises";
import { existsSync } from "node:fs";
import { join } from "node:path";
import { PlcFiles } from "./plc-files.mjs";
import { tr } from "../src/i18n.js";

const ADDRESS = /^(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)(?:\.(?!$|:)|(?=$|:))){4}(?::\d{1,5})?$/;
// The page that names the versions of the others goes last.
const ORDER = ["TKSTYLE.CSS", "TKLIVE.GZ", "TKLIVE.JS", "INDEX.HTM", "TKLIVE.HTM"];
const REVISION = /window\.TaktRevision\s*=\s*"([0-9a-f]{8})"/;

function plcDirectory(pack) {
  const path = /(?:^|\/)SendRoot\/(.+)$/i.exec(pack ?? "")?.[1];
  if (!path) throw new Error(tr("The web folder for the PLC is not in SendRoot (export.webDirectory in .taktproj)."));
  return "//" + path.toUpperCase() + "/";
}

// The address Mosaic uses for this project; a loopback one is the simulator.
export async function suggestedAddress(project) {
  try {
    const name = (await readdir(project.directory)).find(file => file.toLowerCase() === project.name.toLowerCase() + ".plc");
    const address = /^ipaddr="([^"]*)"/m.exec(await readFile(join(project.directory, name), "latin1"))?.[1];
    return address && !address.startsWith("127.") ? address : "";
  } catch {
    return "";
  }
}

async function localFiles(directory) {
  const names = (await readdir(directory)).map(name => name.toUpperCase());
  const wanted = [...names.filter(name => /^A\d{7}\.[A-Z0-9]{1,3}$/.test(name)).sort(), ...ORDER];
  const files = [];
  for (const name of wanted) {
    if (!existsSync(join(directory, name))) {
      if (name === "INDEX.HTM") continue;
      throw new Error(tr("The file {0} is missing. Pack the web.", name));
    }
    const bytes = await readFile(join(directory, name));
    // The start page of another web is not ours to send.
    if (name === "INDEX.HTM" && !bytes.includes("url=TKLIVE.HTM")) continue;
    files.push({ name, bytes });
  }
  return files;
}

async function connected(address, action) {
  if (!ADDRESS.test(address ?? "")) throw new Error(tr("Enter the address of the PLC, for example 192.0.2.22."));
  const plc = await new PlcFiles(address).connect();
  try {
    return await action(plc);
  } finally {
    plc.close();
  }
}

async function requireSameProgram(plc, target, revision) {
  const running = REVISION.exec(await plc.read(target + "TKREV.JS") ?? "")?.[1];
  if (!running) throw new Error(tr("The PLC {0} has no Takt web. Upload the program from Mosaic first.", plc.host));
  if (running !== revision) throw new Error(tr("The PLC {0} has another build of the program ({1}, the computer has {2}). Upload the program from Mosaic, it sends the web too.", plc.host, running, revision));
}

// Reads the PLC and says which files would be written. Writes nothing.
export async function planUpload(project, pack, address, progress = () => {}) {
  const target = plcDirectory(pack);
  const local = join(project.packDirectory, "TKREV.JS");
  const revision = existsSync(local) ? REVISION.exec(await readFile(local, "utf8"))?.[1] : null;
  if (!revision) throw new Error(tr("The bindings to the program (TKREV.JS) are missing. Build the project in Mosaic."));
  const files = await localFiles(project.packDirectory);
  return connected(address, async plc => {
    await requireSameProgram(plc, target, revision);
    const changed = [];
    for (const file of files) {
      progress(tr("Comparing {0}…", file.name));
      if (!(await plc.read(target + file.name))?.equals(file.bytes)) changed.push(file);
    }
    return { address, target, revision, files: changed };
  });
}

export async function upload(plan, progress = () => {}) {
  return connected(plan.address, async plc => {
    await requireSameProgram(plc, plan.target, plan.revision);
    for (const [index, file] of plan.files.entries()) {
      const label = tr("Uploading {0} ({1}/{2})", file.name, index + 1, plan.files.length);
      for (let attempt = 1; ; attempt++) {
        let shown = -1;
        await plc.write(plan.target + file.name, file.bytes, done => {
          const percent = Math.floor(done * 10 / file.bytes.length) * 10;
          if (percent !== shown) progress(label + " " + (shown = percent) + " %");
        });
        progress(tr("Verifying {0}…", file.name));
        if ((await plc.read(plan.target + file.name))?.equals(file.bytes)) break;
        if (attempt === 2) throw new Error(tr("The file {0} in the PLC does not match the original. Repeat the upload.", file.name));
      }
    }
    return plan.files.map(file => file.name);
  });
}
