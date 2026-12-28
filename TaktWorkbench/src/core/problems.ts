import { pathKey } from "./paths";

/** A message of a compiler. Positions are zero-based. */
export interface Problem {
  file: string;
  line: number;
  character: number;
  endLine?: number;
  endCharacter?: number;
  severity: "error" | "warning" | "info";
  code?: string;
  message: string;
  source: string;
  related?: Array<{ file: string; line: number; character: number; endLine: number; endCharacter: number; message: string }>;
}

/** A change of an open document: the replaced lines and the inserted text. */
export interface Edit { startLine: number; startCharacter: number; endLine: number; endCharacter: number; text: string; }

interface RunProblem extends Problem {
  /** The line in the file on the disk; `line` follows the unsaved edits. */
  savedLine: number;
  /** The live analysis of the open file reported it too, so the analysis also decides when it ends. */
  confirmed: boolean;
  /** Fixed in the editor. It comes back when the file is closed without saving. */
  resolved: boolean;
}

export const isTaktCode = (code: string | undefined): boolean => /^TK\d+$/.test(code ?? "");

/** Identity of a message. The sources give ranges of a different length, so only the start counts. */
export function problemKey(item: Problem): string {
  return JSON.stringify([item.line, item.character, item.code ?? "", item.message]);
}

/**
 * The only owner of compiler messages in the extension. The same error can come from three sources: the live analysis of
 * an open file, the dependency graph and the last run (a build in Mosaic, MosaicL or a Takt check). The store shows it
 * once and lets it go when it is no longer true:
 *
 * - in an open file the live analysis decides about the errors it knows;
 * - an error that only a run can find ends when its line is edited, and follows the edits above it until then;
 * - in a closed file the last run applies;
 * - a newer run of the Takt compiler replaces the Takt messages of older runs in the files it read.
 */
export class ProblemStore {
  private readonly runs = new Map<string, RunProblem[]>();
  private readonly live = new Map<string, Problem[]>();
  private readonly graphs = new Map<string, Problem[]>();

  /** `takt` lists the Takt files the run compiled. */
  setRun(owner: string, problems: readonly Problem[], takt: Iterable<string> = []): void {
    const compiled = new Set([...takt].map(pathKey));
    if (compiled.size) {
      for (const [other, items] of this.runs) {
        if (other !== owner) this.runs.set(other, items.filter(item => !isTaktCode(item.code) || !compiled.has(pathKey(item.file))));
      }
    }
    this.runs.set(owner, problems.map(item => ({
      ...item, savedLine: item.line, resolved: false,
      confirmed: isTaktCode(item.code) && this.hasLive(item),
    })));
  }

  setGraph(owner: string, problems: readonly Problem[]): void {
    if (problems.length) this.graphs.set(owner, [...problems]);
    else this.graphs.delete(owner);
  }

  /** The result of the analysis of an open Takt file. */
  setLive(file: string, problems: readonly Problem[]): void {
    this.live.set(pathKey(file), [...problems]);
    for (const item of this.runProblems(file)) {
      if (!isTaktCode(item.code)) continue;
      if (this.hasLive(item)) { item.confirmed = true; item.resolved = false; }
      else if (item.confirmed) item.resolved = true;
    }
  }

  /** Forget the live analysis, for example after the compiler has changed. */
  clearLive(): void {
    this.live.clear();
  }

  edit(file: string, edits: readonly Edit[]): void {
    const items = this.runProblems(file);
    // The edits of one event do not overlap and refer to the text before it, so they are applied from the end.
    for (const edit of items.length ? [...edits].sort((a, b) => b.startLine - a.startLine || b.startCharacter - a.startCharacter) : []) {
      const shift = edit.text.split("\n").length - 1 - (edit.endLine - edit.startLine);
      for (const item of items) {
        const above = edit.endLine < item.line ||
          (edit.endLine === item.line && edit.endCharacter === 0 && (edit.text.endsWith("\n") || (edit.startLine < item.line && edit.startCharacter === 0 && edit.text === "")));
        if (above) item.line += shift;
        else if (edit.startLine <= item.line && !item.confirmed) item.resolved = true;
      }
    }
  }

  saved(file: string): void {
    for (const [owner, items] of this.runs) {
      this.runs.set(owner, items.filter(item => !item.resolved || pathKey(item.file) !== pathKey(file)));
    }
    for (const item of this.runProblems(file)) item.savedLine = item.line;
  }

  closed(file: string): void {
    this.live.delete(pathKey(file));
    for (const item of this.runProblems(file)) { item.line = item.savedLine; item.resolved = false; item.confirmed = false; }
  }

  /** Every message to show, each once, by file. */
  visible(): Map<string, { file: string; problems: Problem[] }> {
    const files = new Map<string, { file: string; problems: Problem[]; keys: Set<string> }>();
    const add = (item: Problem) => {
      const key = pathKey(item.file);
      let entry = files.get(key);
      if (!entry) files.set(key, entry = { file: item.file, problems: [], keys: new Set() });
      const id = problemKey(item);
      if (entry.keys.has(id)) return;
      entry.keys.add(id);
      entry.problems.push(item);
    };
    // The graph gives related places, the live analysis the exact range. The first message of the same error wins.
    for (const items of [...this.graphs.values(), ...this.live.values()]) items.forEach(add);
    for (const items of this.runs.values()) items.filter(item => !item.resolved).forEach(add);
    return files;
  }

  private hasLive(item: Problem): boolean {
    const id = problemKey(item);
    return this.live.get(pathKey(item.file))?.some(other => problemKey(other) === id) ?? false;
  }

  private runProblems(file: string): RunProblem[] {
    const key = pathKey(file);
    return [...this.runs.values()].flat().filter(item => pathKey(item.file) === key);
  }
}
