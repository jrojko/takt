import type { Problem } from "../core/problems";

/** A line of the Takt compiler: `file(line,col): error TKnnnn: message`. */
export function parseTaktLine(line: string): Problem | undefined {
  const match = /^(.+?)\((\d+),(\d+)\): (error|warning|info) (TK\d+): (.*)$/.exec(line);
  if (!match) return undefined;
  const [, file, row, column, severity, code, message] = match;
  return { file: file!, line: Number(row) - 1, character: Number(column) - 1, severity: severity as Problem["severity"], code, message: message!, source: "Takt" };
}
