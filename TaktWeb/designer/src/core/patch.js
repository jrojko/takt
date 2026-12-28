// Document operations. Every graphical edit becomes a list of these
// primitive operations on one or more files; each one records its inverse
// when applied, so undo/redo is exact and needs no snapshots.
//
//   { file, op: "add",     path, value }   object key or array insert
//   { file, op: "remove",  path }
//   { file, op: "replace", path, value }
//   { file, op: "move",    from, path }      within one file
//   { file, op: "create",  value }           new file
//   { file, op: "delete" }                   remove file
//
// Values are inserted by reference. Callers clone what they take from
// elsewhere; history keeps the removed objects, so undo restores the very
// same node objects and selections that point at them stay valid.

import { get, has, isIndex, isPrefix, parentOf } from "./json.js";
import { tr } from "../i18n.js";

export function applyOperation(files, operation) {
  const { file, op } = operation;
  if (op === "create") {
    if (files.has(file)) throw new Error(tr("The file already exists: {0}", file));
    files.set(file, operation.value);
    return { file, op: "delete" };
  }
  const root = files.get(file);
  if (root === undefined) throw new Error(tr("Unknown file {0}", file));
  switch (op) {
    case "delete":
      files.delete(file);
      return { file, op: "create", value: root };
    case "add": {
      const { container, key } = locate(root, operation.path);
      if (Array.isArray(container)) {
        const index = key === "-" ? container.length : arrayIndex(container, key, true);
        container.splice(index, 0, operation.value);
        return { file, op: "remove", path: parentOf(operation.path).parent + "/" + index };
      }
      if (Object.hasOwn(container, key)) {
        const previous = container[key];
        container[key] = operation.value;
        return { file, op: "replace", path: operation.path, value: previous };
      }
      container[key] = operation.value;
      return { file, op: "remove", path: operation.path };
    }
    case "remove": {
      const { container, key } = locate(root, operation.path);
      if (Array.isArray(container)) {
        const [value] = container.splice(arrayIndex(container, key, false), 1);
        return { file, op: "add", path: operation.path, value };
      }
      if (!Object.hasOwn(container, key)) throw new Error(tr("The property {0} does not exist", operation.path));
      const value = container[key];
      // Re-insert at the same position so undo keeps key order in the file.
      const keys = Object.keys(container);
      const next = keys[keys.indexOf(key) + 1];
      delete container[key];
      return { file, op: "add", path: operation.path, value, before: next };
    }
    case "replace": {
      if (operation.path === "") {
        files.set(file, operation.value);
        return { file, op: "replace", path: "", value: root };
      }
      const { container, key } = locate(root, operation.path);
      if (Array.isArray(container)) {
        const index = arrayIndex(container, key, false);
        const previous = container[index];
        container[index] = operation.value;
        return { file, op: "replace", path: operation.path, value: previous };
      }
      if (!Object.hasOwn(container, key)) throw new Error(tr("The property {0} does not exist", operation.path));
      const previous = container[key];
      container[key] = operation.value;
      return { file, op: "replace", path: operation.path, value: previous };
    }
    case "move": {
      if (isPrefix(operation.from, operation.path) && operation.from !== operation.path) {
        throw new Error(tr("A node cannot be moved into itself."));
      }
      const removed = applyOperation(files, { file, op: "remove", path: operation.from });
      const added = applyOperation(files, { file, op: "add", path: operation.path, value: removed.value });
      return { file, op: "move", from: added.path, path: operation.from, before: removed.before };
    }
    default:
      throw new Error(tr("Unknown operation {0}", op));
  }
}

// "add" with a `before` hint restores an object key at its old position.
function orderedAdd(files, operation) {
  const root = files.get(operation.file);
  const { container, key } = locate(root, operation.path);
  if (Array.isArray(container) || !operation.before || !Object.hasOwn(container, operation.before)) return false;
  const entries = Object.entries(container);
  for (const name of Object.keys(container)) delete container[name];
  for (const [name, value] of entries) {
    if (name === operation.before) container[key] = operation.value;
    container[name] = value;
  }
  return true;
}

export function applyAll(files, operations) {
  const inverse = [];
  try {
    for (const operation of operations) {
      if (operation.op === "add" && operation.before && orderedAdd(files, operation)) {
        inverse.push({ file: operation.file, op: "remove", path: operation.path });
      } else if (operation.op === "move" && operation.before) {
        const removed = applyOperation(files, { file: operation.file, op: "remove", path: operation.from });
        const restored = { file: operation.file, op: "add", path: operation.path, value: removed.value, before: operation.before };
        if (!orderedAdd(files, restored)) applyOperation(files, restored);
        inverse.push({ file: operation.file, op: "move", from: operation.path, path: operation.from, before: removed.before });
      } else {
        inverse.push(applyOperation(files, operation));
      }
    }
  } catch (error) {
    // Transactions are all-or-nothing.
    applyAll(files, inverse.reverse());
    throw error;
  }
  return inverse.reverse();
}

function locate(root, pointer) {
  const { parent, key } = parentOf(pointer);
  const container = get(root, parent);
  if (container === null || typeof container !== "object") throw new Error(tr("The target {0} does not exist", pointer));
  if (Array.isArray(container) && key !== "-" && !isIndex(key)) throw new Error(tr("Invalid index {0}", pointer));
  return { container, key };
}

function arrayIndex(array, key, inserting) {
  const index = Number(key);
  if (index > array.length || (!inserting && index === array.length)) throw new Error(tr("Index out of range {0}", key));
  return index;
}

export { has };
