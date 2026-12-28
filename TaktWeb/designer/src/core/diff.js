// Structural diff and three-way merge of JSON documents. Used when a file
// changes on disk (hand edit, AI, git checkout) while the Designer holds
// unsaved graphical changes, and when the JSON panel applies edited text.

import { clone, equal, isPrefix, join, parentOf } from "./json.js";

// Minimal-ish list of add/remove/replace operations turning `a` into `b`.
// Arrays: common prefix and suffix are kept, the middle is replaced element
// by element (when lengths match) or removed and re-added.
export function diff(a, b, path = "", out = []) {
  if (equal(a, b)) return out;
  const objectA = a !== null && typeof a === "object";
  const objectB = b !== null && typeof b === "object";
  if (!objectA || !objectB || Array.isArray(a) !== Array.isArray(b) || path === "" && Array.isArray(a)) {
    out.push({ op: "replace", path, value: clone(b) });
    return out;
  }
  if (Array.isArray(a)) {
    let start = 0;
    while (start < a.length && start < b.length && equal(a[start], b[start])) start++;
    let endA = a.length, endB = b.length;
    while (endA > start && endB > start && equal(a[endA - 1], b[endB - 1])) { endA--; endB--; }
    const common = Math.min(endA - start, endB - start);
    if (endA - start === endB - start) {
      for (let i = start; i < endA; i++) diff(a[i], b[i], join(path, i), out);
      return out;
    }
    // Different lengths: when one side only inserts or deletes, express it as such.
    if (common === 0) {
      for (let i = endA - 1; i >= start; i--) out.push({ op: "remove", path: join(path, i) });
      for (let i = start; i < endB; i++) out.push({ op: "add", path: join(path, i), value: clone(b[i]) });
      return out;
    }
    out.push({ op: "replace", path, value: clone(b) });
    return out;
  }
  for (const key of Object.keys(a)) {
    if (!Object.hasOwn(b, key)) out.push({ op: "remove", path: join(path, key) });
    else diff(a[key], b[key], join(path, key), out);
  }
  for (const key of Object.keys(b)) {
    if (!Object.hasOwn(a, key)) out.push({ op: "add", path: join(path, key), value: clone(b[key]) });
  }
  return out;
}

// An operation that inserts or removes array items shifts the indices of its
// siblings. Any other change below the same array cannot be rebased safely
// in this prototype, so it is reported as a conflict instead of guessed.
function structural(op) {
  if (op.op === "replace") return null;
  const { parent, key } = parentOf(op.path);
  return /^\d+$/.test(key) ? parent : null;
}

function touches(a, b) {
  if (isPrefix(a.path, b.path) || isPrefix(b.path, a.path)) return true;
  const arrayA = structural(a), arrayB = structural(b);
  return arrayA !== null && isPrefix(arrayA, b.path) || arrayB !== null && isPrefix(arrayB, a.path);
}

// base: last version both sides agreed on; mine: Designer state;
// theirs: current disk text. Returns the merged value or the conflicting
// pointers. Identical changes on both sides are not conflicts.
export function merge3(base, mine, theirs) {
  const local = diff(base, mine);
  const remote = diff(base, theirs);
  const conflicts = [];
  const applicable = [];
  for (const op of local) {
    const clash = remote.find(other => touches(op, other));
    if (!clash) applicable.push(op);
    else if (!(clash.path === op.path && clash.op === op.op && equal(clash.value, op.value))) {
      conflicts.push({ path: op.path, local: op, remote: clash });
    }
  }
  if (conflicts.length) return { conflicts };
  const merged = { value: clone(theirs) };
  for (const op of applicable) applyPlain(merged, op);
  return { value: merged.value, conflicts: [] };
}

function applyPlain(holder, op) {
  if (op.path === "") {
    holder.value = clone(op.value);
    return;
  }
  const { parent, key } = parentOf(op.path);
  let container = holder.value;
  for (const part of parent === "" ? [] : parent.slice(1).split("/").map(p => p.replaceAll("~1", "/").replaceAll("~0", "~"))) {
    container = container[Array.isArray(container) ? Number(part) : part];
  }
  if (Array.isArray(container)) {
    const index = Number(key);
    if (op.op === "add") container.splice(index, 0, clone(op.value));
    else if (op.op === "remove") container.splice(index, 1);
    else container[index] = clone(op.value);
  } else if (op.op === "remove") {
    delete container[key];
  } else {
    container[key] = clone(op.value);
  }
}
