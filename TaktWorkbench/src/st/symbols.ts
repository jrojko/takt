/** Offsets into the text of the source. */
export interface Span { start: number; end: number; }
export interface StVariable { name: string; type: string; section: string; comment: string; at: Span; }
export type StUnitKind = "program" | "functionBlock" | "function" | "type" | "globals";
/** A program, a function block, a function, a type or one VAR_GLOBAL section. */
export interface StUnit {
  kind: StUnitKind;
  name: string;
  /** The result of a function, or what a type stands for. */
  type?: string;
  comment: string;
  at: Span;
  range: Span;
  variables: StVariable[];
  /** Values of an enumeration. */
  values: Array<{ name: string; at: Span }>;
}

export const keywords = ["ABSTRACT", "AND", "ARRAY", "AT", "BY", "CASE", "CONFIGURATION", "CONSTANT", "DO", "ELSE", "ELSIF", "END_CASE", "END_CONFIGURATION",
  "END_FOR", "END_FUNCTION", "END_FUNCTION_BLOCK", "END_IF", "END_PROGRAM", "END_REPEAT", "END_RESOURCE", "END_STRUCT", "END_TYPE", "END_VAR", "END_WHILE",
  "EXIT", "FALSE", "FOR", "FUNCTION", "FUNCTION_BLOCK", "F_EDGE", "IF", "MOD", "NON_RETAIN", "NOT", "OF", "OR", "PROGRAM", "REPEAT", "RESOURCE", "RETAIN",
  "RETURN", "R_EDGE", "STRUCT", "THEN", "TO", "TRUE", "TYPE", "UNTIL", "VAR", "VAR_ACCESS", "VAR_CONFIG", "VAR_EXTERNAL", "VAR_GLOBAL", "VAR_IN_OUT",
  "VAR_INPUT", "VAR_OUTPUT", "VAR_TEMP", "WHILE", "XOR"];
export const elementaryTypes = ["BOOL", "BYTE", "DATE", "DATE_AND_TIME", "DINT", "DT", "DWORD", "INT", "LINT", "LREAL", "LTIME", "LWORD", "REAL", "SINT",
  "STRING", "TIME", "TIME_OF_DAY", "TOD", "UDINT", "UINT", "ULINT", "USINT", "WORD"];

/**
 * The text with comments, strings, directives and {ASM} sections replaced by spaces, so that offsets stay the same.
 * Block comments may be nested in Mosaic.
 */
export function maskSt(text: string): string {
  const out = text.split("");
  const blank = (from: number, to: number) => { for (let i = from; i < to; i++) if (out[i] !== "\n" && out[i] !== "\r") out[i] = " "; };
  for (let i = 0; i < text.length;) {
    const start = i;
    if (text.startsWith("//", i)) {
      while (i < text.length && text[i] !== "\n") i++;
    } else if (text.startsWith("(*", i)) {
      let depth = 0;
      do {
        if (text.startsWith("(*", i)) { depth++; i += 2; }
        else if (text.startsWith("*)", i)) { depth--; i += 2; }
        else i++;
      } while (depth && i < text.length);
    } else if (text[i] === "'" || text[i] === "\"") {
      const quote = text[i++];
      while (i < text.length && text[i] !== quote && text[i] !== "\n") i += text[i] === "$" && text[i + 1] !== "\n" ? 2 : 1;
      if (text[i] === quote) i++;
    } else if (text[i] === "{") {
      const end = text.indexOf("}", i);
      i = end < 0 ? text.length : end + 1;
      if (/^\{\s*ASM\b/i.test(text.slice(start, i))) {
        const close = /\{\s*END_ASM\b[^}]*\}/i.exec(text.slice(i));
        i = close ? i + close.index + close[0].length : text.length;
      }
    } else { i++; continue; }
    blank(start, Math.min(i, text.length));
  }
  return out.join("");
}

const clean = (text: string) => text.replace(/\s+/g, " ").trim();

/** The comment on the same line after the declaration, or on the lines just above it. */
function commentOf(text: string, start: number, end: number): string {
  const lineEnd = text.indexOf("\n", end);
  const after = /^\s*[;,]?\s*(?:\/\/(.*)|\(\*([\s\S]*?)\*\))/.exec(text.slice(end, lineEnd < 0 ? undefined : lineEnd));
  if (after) return clean(after[1] ?? after[2]!);
  const before = text.slice(0, text.lastIndexOf("\n", start - 1) + 1);
  const lines = /(?:^|\n)((?:[ \t]*\/\/[^\n]*\n)+)$/.exec(before);
  if (lines) return lines[1]!.split("\n").map(line => line.trim().replace(/^\/\/+/, "").trim()).join("\n").trim();
  const block = /\(\*((?:(?!\*\)|\(\*)[\s\S])*)\*\)[ \t]*\r?\n$/.exec(before);
  return block ? clean(block[1]!) : "";
}

function declarations(text: string, code: string, from: number, to: number, section: string): StVariable[] {
  const found: StVariable[] = [];
  const statement = /[^;]*;/g;
  const body = code.slice(from, to);
  for (const match of body.matchAll(statement)) {
    const parts = /^(\s*)([A-Za-z_]\w*(?:\s*,\s*[A-Za-z_]\w*)*)\s*(?:AT\s*[^:]*)?:(?!=)\s*([^;]*?)\s*(?::=[^;]*)?;$/i.exec(match[0]);
    if (!parts) continue;
    const listStart = from + match.index + parts[1]!.length;
    const end = from + match.index + match[0].length;
    const comment = commentOf(text, listStart, end);
    for (const name of parts[2]!.matchAll(/[A-Za-z_]\w*/g)) {
      const start = listStart + name.index;
      found.push({ name: name[0], type: clean(parts[3]!), section, comment, at: { start, end: start + name[0].length } });
    }
  }
  return found;
}

/** Finds the declarations of a Structured Text source. An unfinished source gives what can be read from it. */
export function parseSt(text: string): StUnit[] {
  const code = maskSt(text);
  const units: StUnit[] = [];
  const inside: Span[] = [];
  const blocks = /\b(PROGRAM|FUNCTION_BLOCK|FUNCTION|TYPE)\b/gi;
  for (let match = blocks.exec(code); match; match = blocks.exec(code)) {
    const word = match[1]!.toUpperCase();
    const close = new RegExp(`\\bEND_${word}\\b`, "gi");
    close.lastIndex = blocks.lastIndex;
    const ending = close.exec(code);
    const end = ending ? ending.index + ending[0].length : code.length;
    const bodyEnd = ending?.index ?? code.length;
    inside.push({ start: match.index, end });
    if (word === "TYPE") {
      units.push(...types(text, code, blocks.lastIndex, bodyEnd));
      blocks.lastIndex = end;
      continue;
    }
    const header = /^\s+([A-Za-z_]\w*)(?:\s*:\s*([A-Za-z_]\w*(?:\s*\[[^\]]*\])?))?/.exec(code.slice(blocks.lastIndex));
    if (!header) continue;
    const at = blocks.lastIndex + header[0].indexOf(header[1]!);
    const unit: StUnit = {
      kind: word === "PROGRAM" ? "program" : word === "FUNCTION" ? "function" : "functionBlock", name: header[1]!, type: word === "FUNCTION" ? header[2] : undefined,
      comment: commentOf(text, match.index, blocks.lastIndex + header[0].length), at: { start: at, end: at + header[1]!.length },
      range: { start: match.index, end }, variables: sections(text, code, blocks.lastIndex, bodyEnd).flatMap(item => item.variables), values: [],
    };
    units.push(unit);
    blocks.lastIndex = end;
  }
  for (const { name, range, variables } of sections(text, code, 0, code.length)) {
    if (name !== "VAR_GLOBAL" || inside.some(span => range.start >= span.start && range.end <= span.end)) continue;
    units.push({ kind: "globals", name, comment: "", at: { start: range.start, end: range.start + name.length }, range, variables, values: [] });
  }
  return units.sort((a, b) => a.range.start - b.range.start);
}

function sections(text: string, code: string, from: number, to: number): Array<{ name: string; range: Span; variables: StVariable[] }> {
  return [...code.slice(from, to).matchAll(/\b(VAR(?:_[A-Z_]+)?)\b((?:\s+(?:CONSTANT|RETAIN|NON_RETAIN|PERSISTENT)\b)*)([\s\S]*?)(?:\bEND_VAR\b|$)/gi)].map(match => {
    const start = from + match.index;
    const end = start + match[0].length;
    const body = start + match[1]!.length + match[2]!.length;
    const name = match[1]!.toUpperCase();
    return { name, range: { start, end }, variables: declarations(text, code, body, body + match[3]!.length, name) };
  });
}

function types(text: string, code: string, from: number, to: number): StUnit[] {
  const units: StUnit[] = [];
  const declaration = /([A-Za-z_]\w*)\s*:(?!=)\s*/g;
  declaration.lastIndex = from;
  for (let match = declaration.exec(code); match && match.index < to; match = declaration.exec(code)) {
    const body = declaration.lastIndex;
    const struct = /^STRUCT\b/i.test(code.slice(body, body + 8));
    const close = struct ? /\bEND_STRUCT\b\s*;?/gi : /;/g;
    close.lastIndex = body;
    const ending = close.exec(code);
    const end = Math.min(ending ? ending.index + ending[0].length : to, to);
    const at = { start: match.index, end: match.index + match[1]!.length };
    const definition = code.slice(body, end).replace(/;\s*$/, "");
    const values = !struct && definition.startsWith("(")
      ? [...definition.matchAll(/[(,]\s*([A-Za-z_]\w*)/g)].map(value => {
        const start = body + value.index + value[0].length - value[1]!.length;
        return { name: value[1]!, at: { start, end: start + value[1]!.length } };
      }) : [];
    units.push({
      kind: "type", name: match[1]!, type: struct ? "STRUCT" : clean(definition), comment: commentOf(text, match.index, struct ? body + 6 : end), at,
      range: { start: match.index, end }, variables: struct ? declarations(text, code, body + 6, ending?.index ?? end, "STRUCT") : [], values,
    });
    declaration.lastIndex = Math.max(end, body + 1);
  }
  return units;
}

/** Edits of the formatter: keywords and elementary types in capitals and no spaces at the end of lines. */
export function formatSt(text: string): Array<Span & { text: string }> {
  const code = maskSt(text);
  const edits: Array<Span & { text: string }> = [];
  const words = new Set([...keywords, ...elementaryTypes]);
  for (const match of code.matchAll(/(?<![\w.%#])[A-Za-z_]\w*/g)) {
    const upper = match[0].toUpperCase();
    if (match[0] !== upper && words.has(upper)) edits.push({ start: match.index, end: match.index + match[0].length, text: upper });
  }
  for (const match of text.matchAll(/[ \t]+(?=\r?\n|$)/g)) edits.push({ start: match.index, end: match.index + match[0].length, text: "" });
  return edits.sort((a, b) => a.start - b.start);
}
