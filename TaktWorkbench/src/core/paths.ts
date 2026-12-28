import * as path from "node:path";

/** Identity of a file on the disk. Windows paths differ in letter case between Mosaic, the compiler and VS Code. */
export function pathKey(file: string): string {
  const resolved = path.resolve(file);
  return process.platform === "win32" ? resolved.toLowerCase() : resolved;
}

export const samePath = (a: string, b: string): boolean => pathKey(a) === pathKey(b);

/** True when `file` lies in `directory` or in a folder below it. */
export function isInside(file: string, directory: string): boolean {
  const parent = pathKey(directory);
  return pathKey(file).startsWith(parent.endsWith(path.sep) ? parent : parent + path.sep);
}
