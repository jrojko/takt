// The compiler supplies attributes, contract variants and export segments through takt editor-members.
// Project contract libraries therefore work without extension updates.

export interface CatalogProperty { name: string; value: string; required?: boolean; status?: boolean; control?: boolean; }
export interface CatalogCommand { name: string; required?: boolean; parameters: Array<{ name: string; value: string; required?: boolean }>; }
export interface CatalogProfile { name: string; haPlatform?: string; haAttribute?: string; properties: CatalogProperty[]; commands: CatalogCommand[]; }
export interface CatalogArgument { name: string; documentation: string; values?: string[]; }
export interface CatalogAttribute { name: string; target: string; documentation: string; positional?: string; bareSnippet?: boolean; arguments: CatalogArgument[]; }
export interface CatalogContract { id: string; composite?: boolean; attribute?: string; haDomain?: string; properties: CatalogProperty[]; commands: CatalogCommand[]; }
/** The part of `takt editor-members` about export attributes. */
export interface Catalog { attributes: CatalogAttribute[]; profiles: CatalogProfile[]; contracts?: CatalogContract[]; segments: Array<{ name: string; period: number }>; }

export type ExportContext =
  | { kind: "attribute"; prefix: string }
  | { kind: "argument"; attribute: string; prefix: string; written: string[] }
  | { kind: "value"; attribute: string; argument: string | null; prefix: string; start: number };
interface Candidate { label: string; detail: string; documentation: string; }

/**
 * Scans `text` from the start of a line before `offset` and returns the open brackets, parentheses and the string the
 * offset is in. Comments are skipped; a `"""` string or a string started before the scanned lines is not recognized.
 */
function scan(text: string, offset: number): { stack: Array<{ c: string; at: number }>; string?: number } {
  let start = Math.max(0, offset - 2048);
  if (start > 0) start = text.indexOf("\n", start) + 1 || offset;
  const stack: Array<{ c: string; at: number }> = [];
  let string: number | undefined;
  for (let i = start; i < offset; i++) {
    const c = text[i];
    if (string !== undefined) {
      if (c === "\\") i++;
      else if (c === "\"") string = undefined;
      else if (c === "\n" || c === "\r") string = undefined;
      continue;
    }
    if (c === "/" && text[i + 1] === "/") {
      const end = text.indexOf("\n", i);
      if (end < 0 || end >= offset) return { stack: [] };
      i = end;
    } else if (c === "/" && text[i + 1] === "*") {
      const end = text.indexOf("*/", i + 2);
      if (end < 0 || end + 2 > offset) return { stack: [] };
      i = end + 1;
    } else if (c === "\"") string = i;
    else if (c === "[" || c === "(") stack.push({ c, at: i });
    else if (c === "]" || c === ")") stack.pop();
    else if (c === ";" || c === "{" || c === "}") stack.length = 0;
  }
  return { stack, string };
}

/** True when the `[` at `at` opens an attribute list: only whitespace or other attribute lists before it on its line. */
function opensAttributeList(text: string, at: number): boolean {
  const lineStart = text.lastIndexOf("\n", at - 1) + 1;
  return /^[ \t]*(?:\[[^\[\]\r\n]*\][ \t]*)*$/.test(text.slice(lineStart, at));
}

/** Names of the arguments already written in the argument list `body` (text after the opening parenthesis). */
function writtenArguments(body: string): string[] {
  return Array.from(body.replace(/"(?:\\.|[^"\\])*"?/g, "\"\"").matchAll(/(?:^|,)\s*([A-Za-z_][A-Za-z0-9_]*)\s*=/g), m => m[1]!);
}

/**
 * The export-attribute context at `offset`:
 * - `{ kind: "attribute", prefix }` – an attribute name is expected (`[Dev`, `[Web, Ha`);
 * - `{ kind: "argument", attribute, prefix, written }` – a named argument (`[Web(Na`);
 * - `{ kind: "value", attribute, argument, prefix, start }` – inside a string argument, `argument` null for the positional one.
 * Otherwise undefined.
 */
export function exportContext(text: string, offset: number): ExportContext | undefined {
  const { stack, string } = scan(text, offset);
  let listIndex = -1;
  for (let i = stack.length - 1; i >= 0; i--) {
    if (stack[i]!.c === "[") { listIndex = i; break; }
  }
  if (listIndex < 0 || !opensAttributeList(text, stack[listIndex]!.at)) return undefined;
  const list = stack[listIndex]!;
  const inner = stack.slice(listIndex + 1);
  const code = text.slice(list.at + 1, string ?? offset)
    .replace(/"(?:\\.|[^"\\\r\n])*"?|\/\/[^\r\n]*|\/\*[\s\S]*?\*\//g,
      match => match.startsWith('"') ? match : " ".repeat(match.length));
  if (inner.length === 0) {
    if (string !== undefined) return undefined;
    const match = /(?:^|,)\s*([A-Za-z_][A-Za-z0-9_]*)?$/.exec(code);
    return match ? { kind: "attribute", prefix: match[1] || "" } : undefined;
  }
  if (inner.length !== 1) return undefined;
  const paren = inner[0]!;
  const name = /([A-Za-z_][A-Za-z0-9_]*)\s*$/.exec(code.slice(0, paren.at - list.at - 1));
  if (!name) return undefined;
  const attribute = name[1]!;
  const body = code.slice(paren.at - list.at);
  const separator = Math.max(body.lastIndexOf(","), -1);
  const segment = body.slice(separator + 1);
  if (string !== undefined) {
    const named = /^\s*([A-Za-z_][A-Za-z0-9_]*)\s*=\s*$/.exec(segment);
    if (named) return { kind: "value", attribute, argument: named[1]!, prefix: text.slice(string + 1, offset), start: string + 1 };
    if (separator < 0 && /^\s*$/.test(segment)) return { kind: "value", attribute, argument: null, prefix: text.slice(string + 1, offset), start: string + 1 };
    return undefined;
  }
  const argument = /^\s*([A-Za-z_][A-Za-z0-9_]*)?$/.exec(segment);
  if (!argument) return undefined;
  return { kind: "argument", attribute, prefix: argument[1] || "", written: writtenArguments(body) };
}

/** Profile of the nearest `[Device("…")]` before `offset`, or undefined. */
export function profileBefore(text: string, offset: number, catalog: Catalog | undefined): CatalogProfile | undefined {
  let name: string | undefined;
  for (const match of text.slice(0, offset).matchAll(/\[\s*Device\s*\(\s*"([^"\r\n]*)"/g)) name = match[1];
  return catalog?.profiles?.find(profile => profile.name === name);
}

function propertyText(property: CatalogProperty, profile: { name: string }): string {
  const access = [property.status && "[Status]", property.control && "[Control]"].filter(Boolean).join(" or ");
  return `${property.name}: ${property.value}, ${property.required ? "required" : "optional"}, ${access} (profile ${profile.name})`;
}

function commandText(command: CatalogCommand, profile: { name: string }): string {
  const parameters = command.parameters.map(p => p.required ? `${p.name}: ${p.value}` : `[${p.name}: ${p.value}]`).join(", ");
  return `${command.name}(${parameters}): ${command.required ? "required" : "optional"} command (profile ${profile.name})`;
}

function profileText(profile: CatalogProfile): string {
  const lines = [`Profile ${profile.name}${profile.haPlatform ? ` · Home Assistant ${profile.haPlatform} ([${profile.haAttribute}])` : ""}`];
  for (const property of profile.properties) lines.push(`- property ${propertyText(property, profile)}`);
  for (const command of profile.commands) lines.push(`- command ${commandText(command, profile)}`);
  return lines.join("\n");
}

/** Values offered inside the string of `context`: `{ label, detail, documentation }`. */
export function valueCandidates(context: Extract<ExportContext, { kind: "value" }>, catalog: Catalog | undefined, text: string, offset: number): Candidate[] {
  if (!catalog) return [];
  const attribute = catalog.attributes.find(item => item.name === context.attribute);
  if (!attribute) return [];
  if (context.argument === null) {
    if (attribute.name === "Device") return catalog.profiles.map(profile => ({ label: profile.name, detail: "device profile", documentation: profileText(profile) }));
    if (attribute.name === "Bind") {
      const byName = new Map<string, Candidate>();
      for (const contract of (catalog.contracts ?? []).filter(candidate => candidate.composite)) {
        for (const member of [...contract.properties, ...contract.commands]) {
          const label = member.name;
          const description = "parameters" in member
            ? commandText(member, { name: contract.id })
            : `${member.name}: ${member.value} (${contract.id})`;
          const candidate = byName.get(label) ?? { label, detail: "contract member", documentation: "" };
          candidate.documentation += (candidate.documentation ? "\n" : "") + description;
          byName.set(label, candidate);
        }
      }
      return [...byName.values()];
    }
    if (!["Status", "Control", "Command"].includes(attribute.name)) return [];
    const profile = profileBefore(text, offset, catalog);
    const profiles = profile ? [profile] : catalog.profiles;
    const items: Candidate[] = [];
    for (const item of profiles) {
      if (attribute.name === "Command") {
        for (const command of item.commands) items.push({ label: command.name, detail: `command of ${item.name}`, documentation: commandText(command, item) });
      } else {
        for (const property of item.properties.filter(property => attribute.name === "Status" ? property.status : property.control)) {
          items.push({ label: property.name, detail: `property of ${item.name}`, documentation: propertyText(property, item) });
        }
      }
    }
    return items;
  }
  if (context.argument === "Segment") {
    return catalog.segments.map(segment => ({ label: segment.name, detail: `export segment · ${segment.period} ms`, documentation: segment.period === 0 ? "Marker advances every cycle." : `Marker advances every ${segment.period} ms.` }));
  }
  const argument = attribute.arguments.find(item => item.name === context.argument);
  return (argument?.values || []).map(value => ({ label: value, detail: `${attribute.name} ${argument!.name}`, documentation: argument!.documentation }));
}

/** Snippet text inserted for an attribute name. */
export function attributeSnippet(attribute: CatalogAttribute): string {
  if (attribute.bareSnippet) return attribute.name;
  if (attribute.positional) return `${attribute.name}("$1")`;
  if (attribute.name === "HaLight" || attribute.name === "HaCover") return `${attribute.name}(Name = "$1", Id = "$2")`;
  return attribute.name;
}

/** Snippet text inserted for a named argument. */
export function argumentSnippet(argument: CatalogArgument): string {
  return ["Min", "Max", "Step"].includes(argument.name) ? `${argument.name} = $1` : `${argument.name} = "$1"`;
}

export function attributeText(attribute: CatalogAttribute): string {
  const lines = [`[${attribute.name}] · ${attribute.target}`, "", attribute.documentation];
  if (attribute.positional) lines.push("", `Positional: ${attribute.positional}`);
  if (attribute.arguments.length) lines.push("", ...attribute.arguments.map(argument => `- ${argument.name}: ${argument.documentation}`));
  return lines.join("\n");
}

/**
 * Hover text for an export attribute name or a profile / property / command / segment string at `offset`, or undefined.
 * `word` is the identifier under the cursor and `wordStart` its offset.
 */
export function exportHover(text: string, offset: number, word: string, wordStart: number, catalog: Catalog | undefined): string | undefined {
  if (!catalog || !word) return undefined;
  const atName = exportContext(text, wordStart);
  if (atName?.kind === "attribute") {
    const attribute = catalog.attributes.find(item => item.name === word);
    if (!attribute) return undefined;
    const variants = (catalog.contracts ?? []).filter(contract => contract.attribute === attribute.name);
    const contracts = variants.map(contract => {
      const properties = contract.properties.map(property => `${property.name}: ${property.value}`);
      const commands = contract.commands.map(command => `${command.name}(${command.parameters.map(p => `${p.name}: ${p.value}`).join(", ")})`);
      return [contract.id, contract.haDomain, [...properties, ...commands].join(", ")].filter(Boolean).join(" · ");
    });
    return [attributeText(attribute), ...contracts].join("\n\n");
  }
  if (atName?.kind === "argument") {
    const argument = catalog.attributes.find(item => item.name === atName.attribute)?.arguments.find(item => item.name === word);
    return argument ? `${atName.attribute}(${argument.name} = …)\n\n${argument.documentation}` : undefined;
  }
  const inString = exportContext(text, offset);
  if (inString?.kind !== "value") return undefined;
  const candidate = valueCandidates(inString, catalog, text, offset).find(item => item.label === word);
  return candidate?.documentation;
}
