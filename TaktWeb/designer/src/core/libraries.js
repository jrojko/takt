// Widget libraries are folders named after their namespace, one file per
// widget (<name>.json) plus an optional library.json with metadata.
// Library paths in site.json: "shared:<namespace>" for a folder of the
// widget library shared by all projects, otherwise a folder of the web
// project such as "widgets/dum". Widget "dum.lightRow" is <library>/lightRow.json.

export const LIBRARY_INFO = "library.json";
export const WIDGET_NAME = /^[a-z][A-Za-z0-9]*$/;

export function libraryNamespace(path) {
  return path.startsWith("shared:") ? path.slice(7) : path.split("/").at(-1);
}

export function isShared(path) {
  return path.startsWith("shared:");
}

export function widgetFile(library, name) {
  return library + "/" + name + ".json";
}

// The library folder of a file and the widget it holds (null for
// library.json), or null when the path is not a file inside a folder.
export function libraryFile(path) {
  const slash = path.lastIndexOf("/");
  if (slash < 0 || !path.endsWith(".json")) return null;
  const file = path.slice(slash + 1);
  return { library: path.slice(0, slash), name: file === LIBRARY_INFO ? null : file.slice(0, -5) };
}

// Groups files ([path, value] pairs) into libraries for the given paths.
export function groupLibraries(entries, paths) {
  const libraries = new Map(paths.map(path => [path, { path, namespace: libraryNamespace(path), info: null, widgets: [], present: false }]));
  for (const [path, value] of entries) {
    const parts = libraryFile(path);
    const library = parts && libraries.get(parts.library);
    if (!library) continue;
    library.present = true;
    if (parts.name === null) library.info = value;
    else library.widgets.push({ qualified: library.namespace + "." + parts.name, name: parts.name, path, definition: value, pointer: "", library });
  }
  for (const library of libraries.values()) library.widgets.sort((a, b) => a.name.localeCompare(b.name));
  return [...libraries.values()];
}
