// Positions in the text of an open Takt file. The compiler gives the meaning; these functions only find what to ask.

/** Offset of the member name when a dot (and a partial name) ends at `offset`, otherwise undefined. */
export function memberOffset(text: string, offset: number): number | undefined {
  const match = /\.[ \t]*([A-Za-z_][A-Za-z0-9_]*)?$/.exec(text.slice(Math.max(0, offset - 256), offset));
  return match ? offset - (match[1]?.length ?? 0) : undefined;
}

export function scopeOffset(text: string, offset: number): number {
  const code = maskedCode(text.slice(Math.max(0, offset - 256), offset));
  const match = /(?:^|[^A-Za-z0-9_])([A-Za-z_][A-Za-z0-9_]*)?$/.exec(code);
  return match ? offset - (match[1]?.length ?? 0) : offset;
}

export function maskedCode(text: string): string {
  return text.replace(/"""[\s\S]*?(?:"""|$)|"(?:\\.|[^"\\\r\n])*"?|\/\/[^\r\n]*|\/\*[\s\S]*?(?:\*\/|$)/g,
    match => " ".repeat(match.length));
}

export function taskUse(text: string, offset: number): { name: string; start: number; end: number } | undefined {
  const code = maskedCode(text);
  const word = /(?<![A-Za-z0-9_])Tasks\s*\.\s*([A-Za-z_][A-Za-z0-9_]*)/g;
  for (const match of code.matchAll(word)) {
    const start = match.index + match[0].lastIndexOf(match[1]!);
    const end = start + match[1]!.length;
    if (offset >= start && offset <= end) return { name: match[1]!, start, end };
  }
  return undefined;
}

export interface Call { name: string; nameOffset: number; argument: number; argumentName?: string; }

/**
 * The innermost unclosed call `.name(` before `offset`: the offset of the name and the index of the active argument.
 * Strings and comments are skipped; the search stops at a statement boundary.
 */
export function enclosingCall(text: string, offset: number): Call | undefined {
  const code = text
    .replace(/"""[\s\S]*?(?:"""|$)|"(?:\\.|[^"\\\r\n])*"?|\/\/[^\r\n]*|\/\*[\s\S]*?(?:\*\/|$)/g,
      match => match.startsWith('"') ? '"' + " ".repeat(match.length - 1) : " ".repeat(match.length));
  // When the call already closes after the comma, keep the hint on the argument before it.
  const trailingComma = /^\s*\)/.test(code.slice(offset)) ? /,\s*$/.exec(code.slice(0, offset))?.index : undefined;
  const end = trailingComma ?? offset;
  let depth = 0;
  let argument = 0;
  let argumentStart: number | undefined;
  for (let i = end - 1; i >= 0; i--) {
    const character = code[i];
    if (character === ")" || character === "]") depth++;
    else if ((character === "(" || character === "[") && depth > 0) depth--;
    else if (character === "(") {
      const call = /(?:\.\s*)?([A-Za-z_][A-Za-z0-9_]*)\s*$/.exec(code.slice(0, i));
      if (call) {
        const name = call[1]!;
        const named = /^\s*([A-Za-z_][A-Za-z0-9_]*)\s*:/.exec(code.slice(argumentStart ?? i + 1, end));
        return { name, nameOffset: code.slice(0, i).lastIndexOf(name), argument, ...(named ? { argumentName: named[1] } : {}) };
      }
      argument = 0; // continue with the enclosing call after a grouping expression
      argumentStart = undefined;
    } else if (character === "[") {
      argument = 0;
      argumentStart = undefined;
    } else if (character === "," && depth === 0) {
      argument++;
      argumentStart ??= i + 1;
    }
    else if (depth === 0 && (character === ";" || character === "{" || character === "}")) return undefined;
  }
  return undefined;
}
