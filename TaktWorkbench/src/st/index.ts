import { readFile, stat } from "node:fs/promises";
import * as vscode from "vscode";
import { LANGUAGE_ST } from "../core/ids";
import { pathKey } from "../core/paths";
import type { Projects } from "../core/projects";
import { decodeMosaicText } from "../mosaic/project";
import { elementaryTypes, formatSt, keywords, maskSt, parseSt, Span, StUnit, StVariable } from "./symbols";

interface Source { uri: vscode.Uri; text: string; units: StUnit[]; }
interface Found { source: Source; at: Span; signature: string; comment: string; type?: string; unit?: StUnit; variable?: StVariable; }

const same = (a: string, b: string) => a.toUpperCase() === b.toUpperCase();
const signatureOf = (unit: StUnit): string => ({
  program: `PROGRAM ${unit.name}`, functionBlock: `FUNCTION_BLOCK ${unit.name}`, function: `FUNCTION ${unit.name}${unit.type ? ` : ${unit.type}` : ""}`,
  type: `TYPE ${unit.name} : ${unit.type}`, globals: "VAR_GLOBAL",
})[unit.kind];

function rangeOf(text: string, { start, end }: Span): vscode.Range {
  const position = (offset: number) => {
    const before = text.slice(0, offset);
    const line = before.lastIndexOf("\n") + 1;
    return new vscode.Position(before.split("\n").length - 1, offset - line);
  };
  return new vscode.Range(position(start), position(end));
}

/** Reads the ST sources of a Mosaic project. Open documents have precedence over files. */
class StIndex {
  private readonly files = new Map<string, { stamp: string; source: Source }>();
  private readonly documents = new WeakMap<vscode.TextDocument, { version: number; source: Source }>();
  constructor(private readonly projects: Projects) {}

  document(document: vscode.TextDocument): Source {
    let entry = this.documents.get(document);
    if (entry?.version !== document.version) {
      const text = document.getText();
      entry = { version: document.version, source: { uri: document.uri, text, units: parseSt(text) } };
      this.documents.set(document, entry);
    }
    return entry.source;
  }

  /** The sources the document can refer to, itself first. */
  async sources(document: vscode.TextDocument): Promise<Source[]> {
    const own = this.document(document);
    if (document.uri.scheme !== "file") return [own];
    const files = new Map(this.projects.mosaicOf(document.uri.fsPath).flatMap(({ project }) => project.files)
      .filter(file => file.language === "st").map(file => [pathKey(file.absolutePath), file.absolutePath]));
    files.delete(pathKey(document.uri.fsPath));
    const open = new Map(vscode.workspace.textDocuments.filter(item => item.uri.scheme === "file").map(item => [pathKey(item.uri.fsPath), item]));
    const others = await Promise.all([...files].map(async ([key, file]) => {
      const opened = open.get(key);
      if (opened) return this.document(opened);
      try {
        const { mtimeMs, size } = await stat(file);
        const stamp = `${mtimeMs}/${size}`;
        let entry = this.files.get(key);
        if (entry?.stamp !== stamp) {
          const text = decodeMosaicText(await readFile(file));
          this.files.set(key, entry = { stamp, source: { uri: vscode.Uri.file(file), text, units: parseSt(text) } });
        }
        return entry.source;
      } catch { return undefined; } // a file from the .mak that does not exist yet
    }));
    return [own, ...others.filter(source => source !== undefined)];
  }
}

const symbolKinds = {
  program: vscode.SymbolKind.Module, functionBlock: vscode.SymbolKind.Class, function: vscode.SymbolKind.Function,
  type: vscode.SymbolKind.Struct, globals: vscode.SymbolKind.Namespace,
};
const completionKinds = {
  program: vscode.CompletionItemKind.Module, functionBlock: vscode.CompletionItemKind.Class, function: vscode.CompletionItemKind.Function,
  type: vscode.CompletionItemKind.Struct, globals: vscode.CompletionItemKind.Variable,
};

/** Language features of Structured Text: Outline, definition, hover, completion and formatting. */
export function registerStructuredText(projects: Projects): vscode.Disposable {
  const index = new StIndex(projects);
  const selector: vscode.DocumentSelector = { language: LANGUAGE_ST };

  const variable = (source: Source, item: StVariable): Found =>
    ({ source, at: item.at, signature: `${item.section === "STRUCT" ? "" : `${item.section} `}${item.name} : ${item.type}`, comment: item.comment, type: item.type, variable: item });
  const unitAt = (source: Source, offset: number) => source.units.find(unit => unit.range.start <= offset && offset <= unit.range.end);

  /** Members of a structure or of a function block instance. */
  function membersOf(sources: Source[], type: string | undefined): Found[] {
    const name = type && /^(?:ARRAY\s*\[[^\]]*\]\s*OF\s+)?([A-Za-z_]\w*)/i.exec(type)?.[1];
    if (!name) return [];
    for (const source of sources) {
      const unit = source.units.find(item => same(item.name, name) && (item.kind === "type" || item.kind === "functionBlock"));
      if (!unit) continue;
      if (unit.kind === "type" && unit.type !== "STRUCT") return membersOf(sources, unit.type);
      return unit.variables.filter(item => unit.kind === "type" || /^VAR_(INPUT|OUTPUT|IN_OUT)$/.test(item.section)).map(item => variable(source, item));
    }
    return [];
  }

  /** The names visible at the offset without a qualifier, the nearest first. */
  function visible(sources: Source[], offset: number): Found[] {
    const local = unitAt(sources[0]!, offset);
    const global = (source: Source, unit: StUnit): Found[] => [
      ...unit.kind === "globals" ? unit.variables.map(item => variable(source, item)) : [{ source, at: unit.at, signature: signatureOf(unit), comment: unit.comment, type: unit.kind === "functionBlock" ? unit.name : unit.type, unit }],
      ...unit.values.map(value => ({ source, at: value.at, signature: `${unit.name}#${value.name}`, comment: "", type: unit.name })),
    ];
    return [...local && local.kind !== "globals" ? local.variables.map(item => variable(sources[0]!, item)) : [],
      ...sources.flatMap(source => source.units.flatMap(unit => global(source, unit)))];
  }
  const nameOf = (item: Found) => item.source.text.slice(item.at.start, item.at.end);

  /** Resolves `a.b[1].c` before the offset; an empty list of parts means a plain name. */
  function qualifier(text: string, offset: number): string[] {
    const line = maskSt(text.slice(text.lastIndexOf("\n", offset - 1) + 1, offset));
    const match = /((?:[A-Za-z_]\w*(?:\s*\[[^\]]*\])?\s*\.\s*)+)$/.exec(line);
    return match ? [...match[1]!.matchAll(/([A-Za-z_]\w*)(?:\s*\[[^\]]*\])?\s*\./g)].map(part => part[1]!) : [];
  }
  function candidates(sources: Source[], offset: number): Found[] {
    const parts = qualifier(sources[0]!.text, offset);
    let scope = visible(sources, offset);
    for (const part of parts) scope = membersOf(sources, scope.find(item => same(nameOf(item), part))?.type);
    return scope;
  }

  async function resolve(document: vscode.TextDocument, position: vscode.Position): Promise<{ found: Found; range: vscode.Range } | undefined> {
    const range = document.getWordRangeAtPosition(position, /[A-Za-z_]\w*/);
    if (!range) return undefined;
    const start = document.offsetAt(range.start);
    if (maskSt(document.getText())[start] === " ") return undefined;
    const sources = await index.sources(document);
    const word = document.getText(range);
    const argument = argumentOwner(sources, start);
    const found = (argument.length && /^\s*(:=|=>)/.test(document.getText().slice(document.offsetAt(range.end))) ? argument : candidates(sources, start))
      .find(item => same(nameOf(item), word));
    return found && { found, range };
  }

  /** Formal parameters of the call around the offset. */
  function argumentOwner(sources: Source[], offset: number): Found[] {
    const code = maskSt(sources[0]!.text).slice(0, offset);
    let depth = 0;
    for (let i = code.length - 1; i >= 0 && code[i] !== ";"; i--) {
      if (code[i] === ")") depth++;
      else if (code[i] === "(" && depth-- === 0) {
        const name = /([A-Za-z_]\w*)\s*$/.exec(code.slice(0, i));
        const callee = name && candidates(sources, name.index).find(item => same(nameOf(item), name[1]!));
        if (!callee) return [];
        if (callee.unit?.kind === "function") return callee.unit.variables.filter(item => /^VAR_(INPUT|OUTPUT|IN_OUT)$/.test(item.section)).map(item => variable(callee.source, item));
        return membersOf(sources, callee.type);
      }
    }
    return [];
  }

  return vscode.Disposable.from(
    vscode.languages.registerDocumentSymbolProvider(selector, {
      provideDocumentSymbols(document) {
        const { units, text } = index.document(document);
        return units.map(unit => {
          const symbol = new vscode.DocumentSymbol(unit.name, unit.type ?? "", symbolKinds[unit.kind], rangeOf(text, unit.range), rangeOf(text, unit.at));
          symbol.children = [
            ...unit.variables.map(item => new vscode.DocumentSymbol(item.name, item.type, unit.kind === "type" ? vscode.SymbolKind.Field : vscode.SymbolKind.Variable, rangeOf(text, item.at), rangeOf(text, item.at))),
            ...unit.values.map(item => new vscode.DocumentSymbol(item.name, "", vscode.SymbolKind.EnumMember, rangeOf(text, item.at), rangeOf(text, item.at))),
          ];
          return symbol;
        });
      },
    }, { label: "Structured Text" }),
    vscode.languages.registerDefinitionProvider(selector, {
      async provideDefinition(document, position) {
        const result = await resolve(document, position);
        return result && new vscode.Location(result.found.source.uri, rangeOf(result.found.source.text, result.found.at));
      },
    }),
    vscode.languages.registerHoverProvider(selector, {
      async provideHover(document, position) {
        const result = await resolve(document, position);
        return result && new vscode.Hover([new vscode.MarkdownString().appendCodeblock(result.found.signature, LANGUAGE_ST), new vscode.MarkdownString().appendText(result.found.comment)], result.range);
      },
    }),
    vscode.languages.registerCompletionItemProvider(selector, {
      async provideCompletionItems(document, position) {
        const word = document.getWordRangeAtPosition(position, /[A-Za-z_]\w*/);
        const offset = document.offsetAt(word?.start ?? position);
        const text = document.getText();
        // A space after the masked part of an unfinished comment or string belongs to it as well.
        if (offset > 0 && maskSt(`${text.slice(0, offset)}x`).at(-1) === " ") return undefined;
        const sources = await index.sources(document);
        const qualified = qualifier(text, offset).length > 0;
        const items = new Map<string, vscode.CompletionItem>();
        for (const found of [...qualified ? [] : argumentOwner(sources, offset), ...candidates(sources, offset)]) {
          const name = nameOf(found);
          if (items.has(name.toUpperCase())) continue;
          const item = new vscode.CompletionItem(name, found.unit ? completionKinds[found.unit.kind] : found.variable ? found.variable.section === "STRUCT" ? vscode.CompletionItemKind.Field : vscode.CompletionItemKind.Variable : vscode.CompletionItemKind.EnumMember);
          item.detail = found.signature;
          item.documentation = found.comment;
          items.set(name.toUpperCase(), item);
        }
        if (!qualified) {
          for (const name of keywords) items.set(name, new vscode.CompletionItem(name, vscode.CompletionItemKind.Keyword));
          for (const name of elementaryTypes) items.set(name, new vscode.CompletionItem(name, vscode.CompletionItemKind.TypeParameter));
        }
        return [...items.values()];
      },
    }, "."),
    vscode.languages.registerDocumentFormattingEditProvider(selector, {
      provideDocumentFormattingEdits: document => formatSt(document.getText()).map(edit =>
        new vscode.TextEdit(new vscode.Range(document.positionAt(edit.start), document.positionAt(edit.end)), edit.text)),
    }),
  );
}
