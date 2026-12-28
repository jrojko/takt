import * as path from "node:path";
import { pathKey } from "../core/paths";
import { isTaktCode, Problem } from "../core/problems";

/** A diagnostic in the result of `TaktAutomation build`. */
export interface BuildMessage {
  source?: string;
  severity: "error" | "warning" | "info";
  message: string;
  file?: string;
  line?: number;
  column?: number;
  code?: string | number;
}

const positive = (value: number | undefined): number | undefined => Number.isSafeInteger(value) && value! > 0 ? value : undefined;

/** One line in the shape of the human output of `TaktAutomation build`. */
export function formatMessage(item: BuildMessage): string {
  const line = positive(item.line);
  const column = line && positive(item.column);
  const location = item.file ? `${item.file}${line ? `(${line}${column ? `,${column}` : ""})` : ""}: ` : "";
  return `${item.source ? `[${item.source}] ` : ""}${location}${item.severity}${item.code ? ` ${item.code}` : ""}: ${item.message}`;
}

/** Messages with a place. The others are only in the output, Problems needs a file. */
export function toProblems(directory: string, files: readonly string[], messages: readonly BuildMessage[]): Problem[] {
  const names = new Map(files.map(file => [pathKey(file), file]));
  return messages.flatMap(item => {
    const line = positive(item.line);
    if (!item.file || !line) return [];
    const absolute = path.resolve(directory, item.file);
    const code = item.code === undefined || item.code === null || item.code === "" ? undefined : String(item.code);
    return [{
      file: names.get(pathKey(absolute)) ?? absolute, line: line - 1, character: (positive(item.column) ?? 1) - 1,
      severity: item.severity, code, message: item.message, source: isTaktCode(code) ? "Takt" : "Mosaic",
    }];
  });
}

/**
 * A line of MosaicL, for example `[ST Error] A.ST(29, 5): Unknown symbol`. The column comes first and the compiler gives
 * only the file name, so it is looked up among the files of the project.
 */
export function parseMosaicL(line: string, files: readonly string[]): BuildMessage | undefined {
  const match = /^\[(\w+) (Error|Warning)\]\s*(?:(.+?)\s*\((\d+),\s*(\d+)\):)?\s*(.*)$/i.exec(line);
  if (!match) return undefined;
  const [, source, kind, name, column, row, message] = match;
  const severity = kind!.toLowerCase() === "error" ? "error" : "warning";
  if (!name) return { source, severity, message: message! };
  const file = files.find(item => path.basename(item).toLowerCase() === path.basename(name).toLowerCase());
  return { source, severity, message: message!, file: file ?? name, line: Number(row), column: Number(column) };
}
