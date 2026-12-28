/**
 * The names that depend on the product name. The manifest (package.json) repeats them, because VS Code reads it as data;
 * test/unit/manifest.test.ts checks that both agree. Renaming the extension means changing this file and the manifest.
 */
export const PREFIX = "taktWorkbench";
/** Shown in notifications and as the category of commands. */
export const CATEGORY = "PLC";
export const TASK_TYPE = "plc";

export const LANGUAGE_TAKT = "takt";
export const LANGUAGE_ST = "mosaic-st";
export const LANGUAGE_XPRO = "mosaic-xpro";

export const VIEW_PROJECTS = `${PREFIX}.projects`;
export const VIEW_TOOLS = `${PREFIX}.tools`;

export const command = (name: string): string => `${PREFIX}.${name}`;

/** Settings relative to PREFIX. */
export const setting = {
  automationPath: "automation.path",
  mosaicPath: "mosaic.path",
  startupMonitor: "mosaic.startupMonitor",
  compilerPath: "takt.compilerPath",
  codeLens: "takt.codeLens",
} as const;
export const settingId = (name: keyof typeof setting): string => `${PREFIX}.${setting[name]}`;
