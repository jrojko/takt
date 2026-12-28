import { spawn } from "node:child_process";
import { TextDecoder } from "node:util";

export interface RunOptions { cwd?: string; signal?: AbortSignal; onLine?: (line: string) => void; timeoutMs?: number; encoding?: string; }

/** Runs a compiler without a shell and gives its output by lines. Resolves with the exit code. */
export function runTool(executable: string, args: readonly string[], options: RunOptions = {}): Promise<number> {
  return new Promise((resolve, reject) => {
    options.signal?.throwIfAborted();
    const child = spawn(executable, args, { cwd: options.cwd, shell: false, windowsHide: true, stdio: ["ignore", "pipe", "pipe"], signal: options.signal });
    const timer = options.timeoutMs === undefined ? undefined : setTimeout(() => child.kill(), options.timeoutMs);
    for (const stream of [child.stdout, child.stderr]) {
      const decoder = new TextDecoder(options.encoding ?? "utf-8");
      let rest = "";
      const lines = (text: string, last: boolean) => {
        const parts = (rest + text).split(/\r?\n/);
        rest = last ? "" : parts.pop()!;
        for (const line of parts) if (line || !last) options.onLine?.(line);
      };
      stream.on("data", (data: Buffer) => lines(decoder.decode(data, { stream: true }), false));
      stream.on("end", () => lines(decoder.decode(), true));
    }
    child.on("error", error => { clearTimeout(timer); reject(error); });
    child.on("close", code => { clearTimeout(timer); resolve(code ?? 1); });
  });
}
