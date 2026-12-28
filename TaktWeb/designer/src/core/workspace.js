// The Designer's view of a web project: the parsed source files, their
// disk revisions, one transactional history across all files, and
// reconciliation with changes made by other editors.

import { applyAll } from "./patch.js";
import { clone, equal, revisionOf, serialize } from "./json.js";
import { merge3 } from "./diff.js";

const COALESCE_MS = 1200;

export class Workspace {
  constructor() {
    this.files = new Map();     // path -> parsed JSON (live, mutated by operations)
    this.disk = new Map();      // path -> { text, revision, value } last agreed with the host
    this.undoStack = [];
    this.redoStack = [];
    this.listeners = new Set();
    this.conflicts = new Map(); // path -> { theirs, text, revision, pointers }
  }

  load(entries) {
    this.files.clear();
    this.disk.clear();
    for (const { path, text, revision } of entries) this.#adopt(path, text, revision);
    this.undoStack = [];
    this.redoStack = [];
    this.emit({ kind: "load" });
  }

  // Add files that exist on disk (e.g. a shared library used for the first
  // time) without touching history. Returns the paths that are not valid
  // JSON and were left out.
  attach(entries) {
    const invalid = [];
    for (const { path, text, revision } of entries) {
      try {
        this.#adopt(path, text, revision);
      } catch {
        invalid.push(path);
      }
    }
    this.emit({ kind: "attach" });
    return invalid;
  }

  #adopt(path, text, revision) {
    const value = JSON.parse(text);
    this.files.set(path, value);
    this.disk.set(path, { text, revision, value: clone(value), canonical: serialize(value) === text });
  }

  subscribe(listener) {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  emit(event) {
    for (const listener of this.listeners) listener(event);
  }

  // One user action = one transaction. `coalesce` merges consecutive edits of
  // the same thing (typing into a field, nudging with arrows) into one entry.
  transact(label, operations, { coalesce, selection } = {}) {
    if (!operations.length) return null;
    const inverse = applyAll(this.files, operations);
    const now = Date.now();
    const last = this.undoStack.at(-1);
    if (coalesce && last?.coalesce === coalesce && now - last.time < COALESCE_MS) {
      last.forward.push(...operations);
      last.inverse = [...inverse, ...last.inverse];
      last.time = now;
    } else {
      this.undoStack.push({ label, forward: operations, inverse, coalesce, time: now, selection });
    }
    this.redoStack = [];
    this.emit({ kind: "change", label, operations });
    return inverse;
  }

  undo() {
    const entry = this.undoStack.pop();
    if (!entry) return null;
    // Applying the inverse yields the operations that redo it.
    entry.forward = applyAll(this.files, entry.inverse);
    entry.coalesce = undefined;
    this.redoStack.push(entry);
    this.emit({ kind: "undo", label: entry.label, operations: entry.forward });
    return entry;
  }

  redo() {
    const entry = this.redoStack.pop();
    if (!entry) return null;
    entry.inverse = applyAll(this.files, entry.forward);
    entry.coalesce = undefined;
    this.undoStack.push(entry);
    this.emit({ kind: "redo", label: entry.label, operations: entry.forward });
    return entry;
  }

  text(path) {
    return serialize(this.files.get(path));
  }

  isDirty(path) {
    const disk = this.disk.get(path);
    if (!this.files.has(path)) return Boolean(disk);
    return !disk || !equal(disk.value, this.files.get(path));
  }

  dirtyFiles() {
    const paths = new Set([...this.files.keys(), ...this.disk.keys()]);
    return [...paths].filter(path => this.isDirty(path)).sort();
  }

  // Files to write: only those whose content differs from disk; deletions
  // are reported separately. The host writes with the base revision so a
  // newer file written by someone else is never overwritten silently.
  pendingWrites() {
    return this.dirtyFiles().map(path => this.files.has(path) ?
      { path, text: this.text(path), base: this.disk.get(path)?.revision ?? null } :
      { path, delete: true, base: this.disk.get(path).revision });
  }

  markSaved(write, revision) {
    // The editor can change again before the host acknowledges the write.
    const { path, text } = write;
    if (write.delete) {
      this.disk.delete(path);
    } else {
      this.disk.set(path, { text, revision, value: JSON.parse(text), canonical: true });
    }
    this.conflicts.delete(path);
    this.emit({ kind: "saved", path });
  }

  // Another editor changed the file. Without local edits the new text is
  // adopted. With local edits the two sets of changes are merged when they
  // touch different parts of the document; otherwise the file is marked as
  // conflicting and nothing is overwritten.
  external(path, text, revision) {
    const disk = this.disk.get(path);
    if (disk && disk.revision === revision) {
      // The other editor reverted its change: a pending conflict is gone.
      if (this.conflicts.delete(path)) this.emit({ kind: "external", path, outcome: "resolved" });
      return { outcome: "same" };
    }
    if (text === null) {
      if (!this.isDirty(path)) {
        this.files.delete(path);
        this.disk.delete(path);
        this.#forget(path);
        this.emit({ kind: "external", path, outcome: "deleted" });
        return { outcome: "deleted" };
      }
      this.conflicts.set(path, { theirs: null, text: null, revision, pointers: [""] });
      this.emit({ kind: "conflict", path });
      return { outcome: "conflict" };
    }
    let theirs;
    try {
      theirs = JSON.parse(text);
    } catch (error) {
      this.conflicts.set(path, { theirs: undefined, text, revision, pointers: [], parseError: error.message });
      this.emit({ kind: "conflict", path });
      return { outcome: "invalid", message: error.message };
    }
    if (!this.isDirty(path) || !this.files.has(path)) {
      this.#replaceFromDisk(path, theirs, text, revision);
      this.emit({ kind: "external", path, outcome: "reloaded" });
      return { outcome: "reloaded" };
    }
    // Concurrent creates have no common ancestor. Let the user choose the whole file.
    if (!disk) {
      const pointers = [""];
      this.conflicts.set(path, { theirs, text, revision, pointers });
      this.emit({ kind: "conflict", path });
      return { outcome: "conflict", pointers };
    }
    const result = merge3(disk.value, this.files.get(path), theirs);
    if (result.conflicts.length) {
      this.conflicts.set(path, { theirs, text, revision, pointers: result.conflicts.map(c => c.path) });
      this.emit({ kind: "conflict", path });
      return { outcome: "conflict", pointers: result.conflicts.map(c => c.path) };
    }
    // Merged: disk becomes the new base, local changes stay as unsaved edits.
    this.#replaceFromDisk(path, result.value, text, revision, theirs);
    this.emit({ kind: "external", path, outcome: "merged" });
    return { outcome: "merged" };
  }

  #replaceFromDisk(path, value, text, revision, diskValue = value) {
    this.files.set(path, value);
    this.disk.set(path, { text, revision, value: clone(diskValue), canonical: serialize(diskValue) === text });
    this.conflicts.delete(path);
    this.#forget(path);
  }

  // History entries refer to object positions in a file; after an external
  // reload they no longer apply, so entries touching that file are dropped.
  #forget(path) {
    const keep = entry => !entry.forward.some(op => op.file === path) && !entry.inverse.some(op => op.file === path);
    this.undoStack = this.undoStack.filter(keep);
    this.redoStack = this.redoStack.filter(keep);
  }

  resolveConflict(path, choice) {
    const conflict = this.conflicts.get(path);
    if (!conflict) return;
    if (choice === "theirs") {
      if (conflict.theirs === null) {
        this.files.delete(path);
        this.disk.delete(path);
        this.#forget(path);
      } else {
        this.#replaceFromDisk(path, conflict.theirs, conflict.text, conflict.revision);
      }
    } else {
      // Keep mine: the disk revision becomes the base, so the next save
      // intentionally replaces it.
      const disk = this.disk.get(path);
      this.disk.set(path, { ...disk, revision: conflict.revision, text: conflict.text ?? "", value: conflict.theirs ?? null });
    }
    this.conflicts.delete(path);
    this.emit({ kind: "external", path, outcome: "resolved" });
  }

  static revisionOf(text) {
    return revisionOf(text);
  }
}
