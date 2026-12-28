import { readFileSync } from "node:fs";
import Module from "node:module";
import * as path from "node:path";

/** The folder of the extension; the compiled tests are in out/test/unit. */
export const root = path.resolve(__dirname, "../../..");
export const repository = path.dirname(root);
export const read = (file: string): string => readFileSync(path.join(root, file), "utf8");
export const fixtures = path.join(root, "test", "fixtures");
export const compiler = path.join(repository, "TaktCompiler", "src", "Takt.Cli", "bin", "Debug", "net10.0", "takt.exe");

class MarkdownString {
  value = "";
  appendText(text: string) { this.value += text; return this; }
  appendMarkdown(text: string) { this.value += text; return this; }
  appendCodeblock(text: string) { this.value += text; return this; }
}

/** The part of the VS Code API that modules without an editor touch. The rest is tested in VS Code (test/host). */
export const vscode: any = {
  l10n: { t: (message: string, ...values: unknown[]) => message.replace(/\{(\d+)\}/g, (_, index) => String(values[Number(index)])) },
  CompletionItem: class { constructor(public label: string, public kind: unknown) {} },
  CompletionItemKind: { Class: "class", Property: "property", Value: "value" },
  SnippetString: class { constructor(public value: string) {} },
  Range: class { constructor(public start: unknown, public end: unknown) {} },
  EventEmitter: class { event = () => ({ dispose() {} }); fire() {} dispose() {} },
  MarkdownString,
};

const load = (Module as any)._load;
(Module as any)._load = (id: string, ...rest: unknown[]) => id === "vscode" ? vscode : load(id, ...rest);
