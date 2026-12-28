import { access, readdir, readFile } from "node:fs/promises";
import * as path from "node:path";

/** How a tool was found. The Tools view shows it. */
export type Origin = "setting" | "installation" | "project" | "path" | "development";
export interface Tool { path: string; origin: Origin; }
export interface MosaicInstallation { directory: string; automation?: string; compiler?: string; }

const exists = (file: string) => access(file).then(() => true, () => false);

/** Mosaic installations under `root` (usually C:\Program Files (x86)\Teco), the newest version first. */
export async function findMosaicInstallations(root: string): Promise<MosaicInstallation[]> {
  const names = await readdir(root).catch(() => [] as string[]);
  const version = (name: string) => (name.match(/\d+/g) ?? []).map(Number);
  const newest = names.filter(name => /^Mosaic\b/i.test(name)).sort((a, b) => {
    const [x, y] = [version(a), version(b)];
    for (let i = 0; i < Math.max(x.length, y.length); i++) if ((x[i] ?? 0) !== (y[i] ?? 0)) return (y[i] ?? 0) - (x[i] ?? 0);
    return a.localeCompare(b);
  });
  const found = await Promise.all(newest.map(name => readMosaicInstallation(path.join(root, name, "Application"))));
  return found.filter(item => item !== undefined);
}

/** Undefined when the directory has no Mosaic.exe. The Bridge installer writes the path of TaktAutomation next to it. */
export async function readMosaicInstallation(directory: string): Promise<MosaicInstallation | undefined> {
  if (!await exists(path.join(directory, "Mosaic.exe"))) return undefined;
  const installation: MosaicInstallation = { directory };
  try {
    const { hostPath } = JSON.parse((await readFile(path.join(directory, "TaktBridge.json"), "utf8")).replace(/^\uFEFF/, ""));
    if (typeof hostPath === "string" && path.isAbsolute(hostPath) && await exists(hostPath)) installation.automation = hostPath;
  } catch { /* Mosaic without TaktBridge */ }
  const compiler = path.join(directory, "MosaicL.exe");
  if (await exists(compiler)) installation.compiler = compiler;
  return installation;
}

export async function findOnPath(name: string, value: string | undefined): Promise<string | undefined> {
  for (const directory of (value ?? "").split(path.delimiter)) {
    const file = path.join(directory.trim().replace(/^"|"$/g, ""), name);
    if (path.isAbsolute(file) && await exists(file)) return file;
  }
  return undefined;
}

/**
 * Which Mosaic and TaktAutomation to use: a setting always wins, even when its file is missing, so that a typing error
 * is reported and not replaced by another version. Otherwise an installation with TaktBridge has precedence.
 */
export async function chooseMosaic(settings: { mosaic: string; automation: string }, root: string, searchPath: string | undefined):
Promise<{ mosaic?: Tool; automation?: Tool; compiler?: string }> {
  const installations = settings.mosaic ? [] : await findMosaicInstallations(root);
  const chosen = settings.mosaic ? await readMosaicInstallation(settings.mosaic) : installations.find(item => item.automation) ?? installations[0];
  const mosaic: Tool | undefined = settings.mosaic ? { path: settings.mosaic, origin: "setting" }
    : chosen && { path: chosen.directory, origin: "installation" };
  let automation: Tool | undefined;
  if (settings.automation) automation = { path: settings.automation, origin: "setting" };
  else if (chosen?.automation) automation = { path: chosen.automation, origin: "installation" };
  else {
    const file = await findOnPath("TaktAutomation.exe", searchPath);
    if (file) automation = { path: file, origin: "path" };
  }
  return { mosaic, automation, compiler: chosen?.compiler };
}
