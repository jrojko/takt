import * as vscode from "vscode";
import { LANGUAGE_TAKT } from "../core/ids";
import type { Declaration, EditorResult, Member, TaktAnalysis } from "./analysis";
import * as attributes from "./exportAttributes";
import { Call, enclosingCall, maskedCode, memberOffset, scopeOffset, taskUse } from "./text";

const t = vscode.l10n.t;
const identifier = /[A-Za-z_][A-Za-z0-9_]*/;
const tokenTypes = ["method", "property", "enumMember", "function", "variable", "parameter", "type", "namespace", "event"];
const tokenModifiers = ["defaultLibrary", "readonly"];

const processMeaning = (): Record<string, string> => ({
  Cycle: t("Runs on every PLC cycle."), Phase1: t("First of four cyclic phases."), Phase2: t("Second of four cyclic phases."),
  Phase3: t("Third of four cyclic phases."), Phase4: t("Fourth of four cyclic phases."), Every400ms: t("Runs on the 400 ms PLC period."),
  Every3200ms: t("Runs on the 3.2 s PLC period."), Every25600ms: t("Runs on the 25.6 s PLC period."),
  Every204800ms: t("Runs on the 204.8 s PLC period."), Every1638400ms: t("Runs on the 1638.4 s PLC period."),
  WarmRestart: t("Runs during warm restart."), ColdRestart: t("Runs during cold restart."), EndCycle: t("Runs at the end of the PLC cycle."),
});

const itemKinds: Record<string, vscode.CompletionItemKind> = {
  method: vscode.CompletionItemKind.Method, property: vscode.CompletionItemKind.Property, constant: vscode.CompletionItemKind.Constant,
  field: vscode.CompletionItemKind.Field, variable: vscode.CompletionItemKind.Variable, parameter: vscode.CompletionItemKind.Variable,
  function: vscode.CompletionItemKind.Function, type: vscode.CompletionItemKind.Class, namespace: vscode.CompletionItemKind.Module,
  event: vscode.CompletionItemKind.Event, enumMember: vscode.CompletionItemKind.EnumMember,
};

export function locationOf(declaration: Declaration | undefined): vscode.Location | undefined {
  const { filePath, line, column, endLine, endColumn } = declaration ?? {};
  if (!filePath || !line || !column) return undefined;
  return new vscode.Location(vscode.Uri.file(filePath), new vscode.Range(line - 1, column - 1, (endLine ?? line) - 1, (endColumn ?? column) - 1));
}

const plain = (text: string) => new vscode.MarkdownString().appendText(text);

function documentation(member: Member): vscode.MarkdownString {
  const text = plain(member.documentation);
  for (const note of [member.availability, member.targetNote]) if (note) text.appendMarkdown("\n\n").appendText(note);
  return text;
}

function completionItem(member: Member): vscode.CompletionItem {
  const item = new vscode.CompletionItem(member.name, itemKinds[member.kind]);
  item.detail = member.signature;
  item.documentation = documentation(member);
  if (member.kind === "method" || member.kind === "function") {
    item.insertText = new vscode.SnippetString(`${member.name}($0)`);
    item.command = { command: "editor.action.triggerParameterHints", title: "" };
  }
  return item;
}

export function memberForCall(result: EditorResult | undefined, call: Call, filePath: string): Member | undefined {
  const callable = (member: Member | undefined) => member && (member.callable || ["method", "function", "event"].includes(member.kind));
  const resolved = result?.symbols?.find(item => item.start <= call.nameOffset && call.nameOffset < item.end)?.member;
  if (callable(resolved)) return resolved;
  const eligible = (result?.members ?? []).filter(callable);
  // Names from ST do not distinguish letter case.
  return eligible.find(member => member.name === call.name) ?? eligible.find(member => (member.iec === true || member.declaration?.iec === true) &&
    member.name.toLowerCase() === call.name.toLowerCase() && (!member.declaration?.filePath || member.declaration.filePath !== filePath));
}

/** Completion of the web and Home Assistant export attributes (D-088). */
export function exportCompletions(document: vscode.TextDocument, context: attributes.ExportContext, catalog: attributes.Catalog | undefined, text: string, offset: number): vscode.CompletionItem[] {
  if (!catalog) return [];
  const make = (label: string, kind: vscode.CompletionItemKind, detail: string, help: string, snippet?: string) => {
    const item = new vscode.CompletionItem(label, kind);
    item.detail = detail;
    item.documentation = plain(help);
    if (snippet !== undefined) item.insertText = new vscode.SnippetString(snippet);
    return item;
  };
  if (context.kind === "attribute") {
    return catalog.attributes.filter(attribute => attribute.name.startsWith(context.prefix)).map(attribute =>
      make(attribute.name, vscode.CompletionItemKind.Class, attribute.target, attributes.attributeText(attribute), attributes.attributeSnippet(attribute)));
  }
  if (context.kind === "argument") {
    const attribute = catalog.attributes.find(item => item.name === context.attribute);
    return (attribute?.arguments ?? []).filter(argument => !context.written.includes(argument.name) && argument.name.startsWith(context.prefix))
      .map(argument => make(argument.name, vscode.CompletionItemKind.Property, attribute!.name, argument.documentation, attributes.argumentSnippet(argument)));
  }
  const range = new vscode.Range(document.positionAt(context.start), document.positionAt(offset));
  return attributes.valueCandidates(context, catalog, text, offset).map(candidate => {
    const item = make(candidate.label, vscode.CompletionItemKind.Value, candidate.detail, candidate.documentation);
    item.range = range;
    return item;
  });
}

function processLabel(process: string | undefined, available?: boolean): string {
  return available === false ? t("{0} · unavailable for target", process ?? t("User task")) : process ?? t("User task");
}

export function registerLanguageFeatures(analysis: TaktAnalysis): vscode.Disposable {
  const selector: vscode.DocumentSelector = { language: LANGUAGE_TAKT };
  const some = <T>(items: T[]) => items.length ? items : undefined;

  const completion: vscode.CompletionItemProvider = {
    async provideCompletionItems(document, position, token, { triggerCharacter }) {
      const text = document.getText();
      const cursor = document.offsetAt(position);
      const context = attributes.exportContext(text, cursor);
      if (context && context.kind !== "attribute") {
        return some(exportCompletions(document, context, (await analysis.of(document))?.export, text, cursor));
      }
      const bracket = /\[\s*([A-Za-z_][A-Za-z0-9_]*)?$/.exec(maskedCode(text).slice(Math.max(0, cursor - 128), cursor));
      if (bracket || context) {
        const result = await analysis.of(document);
        const prefix = context?.prefix ?? bracket?.[1] ?? "";
        const items = (result?.processAttributes ?? []).filter(attribute => attribute.name.startsWith(prefix)).map(attribute => {
          const item = new vscode.CompletionItem(attribute.name, vscode.CompletionItemKind.EnumMember);
          item.detail = processLabel(attribute.process, attribute.available);
          return item;
        });
        if (context) items.push(...exportCompletions(document, context, result?.export, text, cursor));
        return some(items);
      }
      // '"', '(' and ',' start completion only for the arguments of attributes
      if (triggerCharacter && triggerCharacter !== ".") return undefined;
      const offset = memberOffset(text, cursor);
      const result = await analysis.query(document, offset ?? scopeOffset(text, cursor), offset === undefined ? "scope" : undefined, token);
      return some((result?.members ?? []).map(member => {
        const item = completionItem(member);
        const task = result?.receiverType === "Tasks" && result.tasks?.find(candidate => candidate.name === member.name);
        if (task) item.detail = task.process ? `${task.process} · ${t("User task")}` : t("User task");
        return item;
      }));
    },
  };

  const definition: vscode.DefinitionProvider = {
    async provideDefinition(document, position) {
      const word = document.getWordRangeAtPosition(position, identifier);
      const { version } = document;
      const result = await analysis.of(document);
      if (document.version !== version) return undefined;
      const start = word && document.offsetAt(word.start);
      const symbol = start === undefined ? undefined : result?.symbols?.find(item => start >= item.start && start < item.end);
      const found = locationOf(symbol?.member.declaration);
      if (found) return found;
      const use = taskUse(document.getText(), document.offsetAt(position));
      return use && locationOf(result?.tasks?.find(item => item.name === use.name));
    },
  };

  const signature: vscode.SignatureHelpProvider = {
    async provideSignatureHelp(document, position, token) {
      const text = document.getText();
      const call = enclosingCall(text, document.offsetAt(position));
      if (!call) return undefined;
      const { version } = document;
      const filePath = document.uri.fsPath;
      let member = memberForCall(await analysis.of(document), call, filePath);
      if (!member && !token.isCancellationRequested && document.version === version) {
        const qualified = memberOffset(text, call.nameOffset);
        member = memberForCall(await analysis.query(document, qualified ?? call.nameOffset, qualified === undefined ? "scope" : undefined, token), call, filePath);
      }
      if (!member || document.version !== version) return undefined;
      const information = new vscode.SignatureInformation(member.signature, documentation(member));
      information.parameters = member.parameters.map(parameter => new vscode.ParameterInformation(`${parameter.type} ${parameter.name}`));
      const help = new vscode.SignatureHelp();
      help.signatures = [information];
      help.activeSignature = 0;
      const { iec } = member;
      const named = member.parameters.findIndex(parameter => iec && call.argumentName
        ? parameter.name.toLowerCase() === call.argumentName.toLowerCase() : parameter.name === call.argumentName);
      help.activeParameter = named >= 0 ? named : Math.min(call.argument, Math.max(0, member.parameters.length - 1));
      return help;
    },
  };

  const hover: vscode.HoverProvider = {
    async provideHover(document, position) {
      const range = document.getWordRangeAtPosition(position, identifier);
      if (!range) return undefined;
      const { version } = document;
      const text = document.getText();
      const word = document.getText(range);
      const offset = document.offsetAt(position);
      const start = document.offsetAt(range.start);
      const result = await analysis.of(document);
      if (!result || document.version !== version) return undefined;
      const exported = attributes.exportContext(text, offset) && attributes.exportHover(text, offset, word, start, result.export);
      if (exported) return new vscode.Hover(new vscode.MarkdownString().appendCodeblock(exported, "text"), range);
      if (attributes.exportContext(text, start)?.kind === "attribute") {
        const attribute = result.processAttributes?.find(candidate => candidate.name === word);
        if (attribute) {
          return new vscode.Hover(plain(processLabel(attribute.process, attribute.available)).appendMarkdown("\n\n")
            .appendText(processMeaning()[word] ?? t("A PLC process started by the program.")), range);
        }
      }
      const use = taskUse(text, start);
      if (use) {
        const task = result.tasks?.find(item => item.name === use.name);
        return task && new vscode.Hover(new vscode.MarkdownString().appendCodeblock([task.name, task.process].filter(Boolean).join(" · "), "takt"), range);
      }
      const member = (result.symbols?.find(item => item.start === start) ?? result.uses?.find(item => item.start === start))?.member;
      return member && new vscode.Hover([new vscode.MarkdownString().appendCodeblock(member.signature || member.name, "takt"), documentation(member)], range);
    },
  };

  const semanticTokens: vscode.DocumentSemanticTokensProvider = {
    onDidChangeSemanticTokens: analysis.onDidChange,
    async provideDocumentSemanticTokens(document) {
      const { version } = document;
      const result = await analysis.of(document);
      // The previous colours are better than none while the text does not parse.
      if (!result?.analyzed || document.version !== version) throw new vscode.CancellationError();
      const builder = new vscode.SemanticTokensBuilder();
      const push = (start: number, length: number, type: number, modifiers: number) => {
        const position = document.positionAt(start);
        builder.push(position.line, position.character, length, type, modifiers);
      };
      for (const use of maskedCode(document.getText()).matchAll(/(?<![A-Za-z0-9_])Tasks\s*\.\s*([A-Za-z_][A-Za-z0-9_]*)/g)) {
        const name = use[1]!;
        if (result.tasks?.some(task => task.name === name)) push(use.index + use[0].lastIndexOf(name), name.length, tokenTypes.indexOf("enumMember"), 0);
      }
      const symbols = new Map((result.symbols ?? []).map(use => [use.start, { ...use, builtin: false }]));
      for (const use of result.uses ?? []) symbols.set(use.start, { ...use, builtin: true });
      for (const { start, end, builtin, member } of symbols.values()) {
        const type = tokenTypes.indexOf(member.kind === "field" ? "property" : member.kind === "constant" ? "variable" : member.kind);
        if (type < 0) continue;
        push(start, end - start, type, (builtin || member.iec ? 1 : 0) | (member.readOnly || builtin && member.kind !== "method" ? 2 : 0));
      }
      return builder.build();
    },
  };

  return vscode.Disposable.from(
    vscode.languages.registerCompletionItemProvider(selector, completion, ".", "[", "\"", "(", ","),
    vscode.languages.registerDefinitionProvider(selector, definition),
    vscode.languages.registerSignatureHelpProvider(selector, signature, "(", ","),
    vscode.languages.registerHoverProvider(selector, hover),
    vscode.languages.registerDocumentSemanticTokensProvider(selector, semanticTokens, new vscode.SemanticTokensLegend(tokenTypes, tokenModifiers)),
  );
}
