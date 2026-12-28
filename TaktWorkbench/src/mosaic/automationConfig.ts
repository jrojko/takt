import { readFile } from "node:fs/promises";
import * as path from "node:path";

export interface TaktLink {
  /** The .taktproj file that the build of the Mosaic project compiles. */
  project: string;
  /** The compiler the build uses. */
  compiler: string;
}

interface Place { groupFile: string; groupDirectory: string; projectDirectory: string; projectName: string; }
interface Hook { run?: unknown; cwd?: unknown; args?: unknown; projects?: unknown; protocol?: unknown; }

/**
 * Finds the Takt project and compiler of a Mosaic project in takt.automation.json, next to the .mpr file and in the
 * project folder (docs/developers/takt-automation.md#project-configuration-and-allowed-folders). It only reads; the
 * checks of the configuration and of the allowed folders belong to TaktAutomation.
 */
export async function readTaktLinks(place: Place): Promise<{ found: boolean; takt?: TaktLink }> {
  const configurations = [
    { file: path.join(path.dirname(place.groupFile), "takt.automation.json"), base: place.groupDirectory, group: true },
    { file: path.join(place.projectDirectory, "takt.automation.json"), base: place.projectDirectory, group: false },
  ];
  let found = false;
  let takt: TaktLink | undefined;
  for (const { file, base, group } of configurations) {
    let hooks: unknown;
    try { hooks = JSON.parse((await readFile(file, "utf8")).replace(/^\uFEFF/, "")).hooks?.beforeCompile; }
    catch (error) {
      if ((error as NodeJS.ErrnoException).code !== "ENOENT") found = true; // TaktAutomation reports what is wrong
      continue;
    }
    found = true;
    if (!Array.isArray(hooks)) continue;
    const expand = (value: string) => value.replaceAll("${groupDir}", place.groupDirectory).replaceAll("${projectDir}", place.projectDirectory);
    for (const hook of hooks as Hook[]) {
      if (hook?.protocol !== "taktFrontend" || typeof hook.run !== "string" || !Array.isArray(hook.args)) continue;
      if (group && Array.isArray(hook.projects) &&
          !hook.projects.some(name => String(name).toLowerCase() === place.projectName.toLowerCase())) continue;
      const project = hook.args.find((argument): argument is string => typeof argument === "string" && /\.taktproj$/i.test(argument));
      if (!project) continue;
      const cwd = path.resolve(base, typeof hook.cwd === "string" ? expand(hook.cwd) : ".");
      takt ??= { project: path.resolve(cwd, expand(project)), compiler: path.resolve(base, expand(hook.run)) };
    }
  }
  return { found, takt };
}
