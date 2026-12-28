// JSON Pointer (RFC 6901), deep comparison and the canonical text form of
// project files. Everything here is DOM-free so the CLI tests and a future
// VS Code host can share it.

import { tr } from "../i18n.js";

export function parsePointer(pointer) {
  if (pointer === "") return [];
  if (!pointer.startsWith("/")) throw new Error(tr("Invalid JSON Pointer {0}", pointer));
  return pointer.slice(1).split("/").map(part => part.replaceAll("~1", "/").replaceAll("~0", "~"));
}

export function formatPointer(parts) {
  return parts.map(part => "/" + String(part).replaceAll("~", "~0").replaceAll("/", "~1")).join("");
}

export function join(pointer, ...parts) {
  return pointer + formatPointer(parts);
}

export function parentOf(pointer) {
  const parts = parsePointer(pointer);
  const key = parts.pop();
  return { parent: formatPointer(parts), key };
}

export function get(root, pointer) {
  let value = root;
  for (const part of parsePointer(pointer)) {
    if (value === null || typeof value !== "object") return undefined;
    value = Array.isArray(value) ? value[Number(part)] : (Object.hasOwn(value, part) ? value[part] : undefined);
  }
  return value;
}

export function has(root, pointer) {
  if (pointer === "") return true;
  const { parent, key } = parentOf(pointer);
  const container = get(root, parent);
  if (Array.isArray(container)) return isIndex(key) && Number(key) < container.length;
  return container !== null && typeof container === "object" && Object.hasOwn(container, key);
}

export function isIndex(key) {
  return /^(0|[1-9]\d*)$/.test(key);
}

export function isPrefix(prefix, pointer) {
  return pointer === prefix || pointer.startsWith(prefix + "/");
}

export function clone(value) {
  return value === undefined ? undefined : structuredClone(value);
}

export function equal(a, b) {
  if (Object.is(a, b)) return true;
  if (typeof a !== "object" || typeof b !== "object" || a === null || b === null) return false;
  if (Array.isArray(a) !== Array.isArray(b)) return false;
  if (Array.isArray(a)) return a.length === b.length && a.every((item, i) => equal(item, b[i]));
  const keys = Object.keys(a);
  return keys.length === Object.keys(b).length && keys.every(key => Object.hasOwn(b, key) && equal(a[key], b[key]));
}

// Canonical form = what the sample project already uses: two-space
// JSON.stringify plus a final newline. Keeping key order of the parsed
// object means a one-property change produces a one-line diff.
export function serialize(value) {
  return JSON.stringify(value, null, 2) + "\n";
}

// Same text as serialize(), plus the first and last line of every
// JSON Pointer. The JSON panel uses it to reveal the selected node.
export function serializeWithLines(value) {
  const lines = [];
  const ranges = new Map();
  function write(item, indent, prefix, pointer, last) {
    const start = lines.length;
    const pad = "  ".repeat(indent);
    const comma = last ? "" : ",";
    if (item !== null && typeof item === "object") {
      const entries = Array.isArray(item) ? item.map((child, i) => [i, child]) : Object.entries(item);
      if (!entries.length) {
        lines.push(pad + prefix + (Array.isArray(item) ? "[]" : "{}") + comma);
      } else {
        lines.push(pad + prefix + (Array.isArray(item) ? "[" : "{"));
        entries.forEach(([key, child], i) => {
          const childPrefix = Array.isArray(item) ? "" : JSON.stringify(key) + ": ";
          write(child, indent + 1, childPrefix, join(pointer, key), i === entries.length - 1);
        });
        lines.push(pad + (Array.isArray(item) ? "]" : "}") + comma);
      }
    } else {
      lines.push(pad + prefix + JSON.stringify(item) + comma);
    }
    ranges.set(pointer, { start, end: lines.length - 1 });
  }
  write(value, 0, "", "", true);
  return { text: lines.join("\n") + "\n", ranges };
}

export function revisionOf(text) {
  // FNV-1a over UTF-16 code units: a cheap content revision for conflict checks.
  let hash = 0x811c9dc5;
  for (let i = 0; i < text.length; i++) {
    hash ^= text.charCodeAt(i);
    hash = Math.imul(hash, 0x01000193) >>> 0;
  }
  return hash.toString(16).padStart(8, "0") + ":" + text.length;
}
