// Small DOM toolkit for the Designer shell: element builder, Fluent-style
// line icons, menus, modal dialogs and notifications.

import { tr } from "../i18n.js";

export function h(tag, attributes = {}, ...children) {
  const element = document.createElement(tag);
  for (const [key, value] of Object.entries(attributes ?? {})) {
    if (value === undefined || value === null || value === false) continue;
    if (key === "class") element.className = value;
    else if (key === "style" && typeof value === "object") Object.assign(element.style, value);
    else if (key.startsWith("on") && typeof value === "function") element.addEventListener(key.slice(2), value);
    else if (key === "dataset") Object.assign(element.dataset, value);
    else if (value === true) element.setAttribute(key, "");
    else element.setAttribute(key, value);
  }
  for (const child of children.flat(Infinity)) {
    if (child === null || child === undefined || child === false) continue;
    element.append(child instanceof Node ? child : document.createTextNode(String(child)));
  }
  return element;
}

const paths = {
  save: "M5 3h11l3 3v13a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2Z M7 3v5h8V3 M7 21v-7h10v7",
  undo: "M9 14 4 9l5-5 M4 9h10a6 6 0 0 1 0 12h-3",
  redo: "m15 14 5-5-5-5 M20 9H10a6 6 0 0 0 0 12h3",
  open: "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v1 M3 7v11a2 2 0 0 0 2 2h13l3-9H7l-3 9",
  close: "M6 6l12 12 M18 6 6 18",
  cut: "M6 9a3 3 0 1 0 0-6 3 3 0 0 0 0 6Z M6 21a3 3 0 1 0 0-6 3 3 0 0 0 0 6Z M8.1 7.9 20 19 M8.1 16.1 20 5",
  copy: "M9 9h11v11H9z M5 15H4V4h11v1",
  paste: "M9 4h6v3H9z M9 5H6v16h12V5h-3 M9 12h6 M9 16h4",
  delete: "M4 7h16 M10 11v6 M14 11v6 M6 7l1 13h10l1-13 M9 7V4h6v3",
  duplicate: "M8 8h12v12H8z M4 16V4h12 M14 11v6 M11 14h6",
  design: "M3 21l3-1 12-12-2-2L4 18l-1 3Z M14 6l2 2 M15 3l6 6",
  preview: "M2 12s4-7 10-7 10 7 10 7-4 7-10 7S2 12 2 12Z M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6Z",
  desktop: "M3 4h18v12H3z M8 20h8 M12 16v4",
  tablet: "M6 2h12v20H6z M11 18h2",
  rotate: "M4 4h8v12H4z M15 9h5v11h-9 M16 3a5 5 0 0 1 4 3 M20 3v3h-3",
  phone: "M8 2h8v20H8z M11 18h2",
  zoomIn: "M11 18a7 7 0 1 0 0-14 7 7 0 0 0 0 14Z M20 20l-4-4 M8 11h6 M11 8v6",
  zoomOut: "M11 18a7 7 0 1 0 0-14 7 7 0 0 0 0 14Z M20 20l-4-4 M8 11h6",
  fit: "M4 9V4h5 M20 9V4h-5 M4 15v5h5 M20 15v5h-5",
  alignLeft: "M4 3v18 M8 7h10v4H8z M8 14h6v4H8z",
  alignCenter: "M12 3v18 M6 7h12v4H6z M8 14h8v4H8z",
  alignRight: "M20 3v18 M6 7h10v4H6z M10 14h6v4h-6z",
  alignTop: "M3 4h18 M7 8h4v10H7z M14 8h4v6h-4z",
  alignMiddle: "M3 12h18 M7 6h4v12H7z M14 8h4v8h-4z",
  alignBottom: "M3 20h18 M7 6h4v10H7z M14 10h4v6h-4z",
  distributeH: "M4 3v18 M20 3v18 M9 8h6v8H9z",
  distributeV: "M3 4h18 M3 20h18 M8 9h8v6H8z",
  front: "M8 8h12v12H8z M4 4h12v4 M4 4v12h4",
  back: "M4 4h12v12H4z M8 16v4h12V8h-4",
  group: "M3 3h4 M3 3v4 M21 3h-4 M21 3v4 M3 21h4 M3 21v-4 M21 21h-4 M21 21v-4 M8 8h8v8H8z",
  ungroup: "M4 4h7v7H4z M13 13h7v7h-7z",
  diagnostics: "M12 3 2 20h20L12 3Z M12 10v4 M12 17h.01",
  code: "M8 8l-5 4 5 4 M16 8l5 4-5 4 M14 5l-4 14",
  theme: "M12 3a9 9 0 1 0 9 9c-5 0-9-4-9-9Z",
  sun: "M12 2v2 M12 20v2 M2 12h2 M20 12h2 M4.9 4.9l1.4 1.4 M17.7 17.7l1.4 1.4 M4.9 19.1l1.4-1.4 M17.7 6.3l1.4-1.4 M16 12a4 4 0 1 1-8 0 4 4 0 0 1 8 0Z",
  moon: "M20 14.5A8 8 0 1 1 9.5 4a6.5 6.5 0 0 0 10.5 10.5Z",
  monitor: "M3 4h18v12H3z M8 20h8 M12 16v4",
  catalog: "M4 5h16 M4 12h16 M4 19h10",
  widget: "M4 4h7v7H4z M13 4h7v7h-7z M4 13h7v7H4z M15 15h4v4h-4z",
  page: "M6 3h8l4 4v14H6z M14 3v4h4",
  pageAdd: "M6 3h8l4 4v6 M14 3v4h4 M6 3v18h7 M17 16v6 M14 19h6",
  folder: "M3 7a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v9a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2Z",
  image: "M3 5h18v14H3z M3 16l5-5 4 4 3-3 6 6 M15 9h.01",
  tree: "M4 4h6v4H4z M14 10h6v4h-6z M14 17h6v4h-6z M7 8v11h7 M7 12h7",
  layers: "M12 3 2 8l10 5 10-5-10-5Z M2 13l10 5 10-5",
  build: "M14 6l4 4 M3 21l9-9 M12 12l7-7a2.8 2.8 0 0 0-4-4l-7 7 M11 13l-4-4",
  pack: "M3 8l9-5 9 5v9l-9 5-9-5V8Z M3 8l9 5 9-5 M12 13v9 M7.5 5.5l9 5",
  upload: "M12 16V4 M7 9l5-5 5 5 M4 16v4h16v-4",
  refresh: "M20 11a8 8 0 1 0-2 6 M20 4v7h-7",
  settings: "M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6Z M19 12a7 7 0 0 0-.1-1l2-1.6-2-3.4-2.4 1a7 7 0 0 0-1.7-1L14.5 3h-5l-.3 2.6a7 7 0 0 0-1.7 1l-2.4-1-2 3.4 2 1.6a7 7 0 0 0 0 2l-2 1.6 2 3.4 2.4-1a7 7 0 0 0 1.7 1l.3 2.4h5l.3-2.6a7 7 0 0 0 1.7-1l2.4 1 2-3.4-2-1.6c.1-.3.1-.7.1-1Z",
  container: "M3 4h18v16H3z M3 9h18",
  row: "M3 7h18v10H3z M9 7v10 M15 7v10",
  column: "M7 3h10v18H7z M7 9h10 M7 15h10",
  grid: "M3 3h8v8H3z M13 3h8v8h-8z M3 13h8v8H3z M13 13h8v8h-8z",
  panel: "M3 4h18v16H3z M3 8h18 M6 6h4",
  canvas: "M3 3h18v18H3z M3 15h6v6 M9 3v6h12",
  text: "M5 5h14 M12 5v14 M9 19h6",
  value: "M5 8h3v8 M11 16h3l-3-4c2-1 3-2 3-3a2 2 0 0 0-4 0 M17 8h3l-2 4a2 2 0 1 1-1 4",
  indicator: "M12 17a5 5 0 1 0 0-10 5 5 0 0 0 0 10Z M12 13a1 1 0 1 0 0-2 1 1 0 0 0 0 2Z",
  stat: "M4 20V10 M10 20V4 M16 20v-7 M22 20H2",
  button: "M3 8h18v8H3z M8 12h8",
  link: "M10 14a4 4 0 0 0 6 0l3-3a4 4 0 0 0-6-6l-1 1 M14 10a4 4 0 0 0-6 0l-3 3a4 4 0 0 0 6 6l1-1",
  field: "M3 9h18v6H3z M7 12h.01 M14 12h4",
  search: "M11 18a7 7 0 1 0 0-14 7 7 0 0 0 0 14Z M20 20l-4-4",
  repeat: "M4 5h16 M4 10h16 M4 15h16 M4 20h10",
  table: "M3 4h18v16H3z M3 10h18 M3 15h18 M9 4v16",
  detail: "M3 4h11v16H3z M17 4h4v16h-4 M6 8h5 M6 12h5",
  marker: "M12 21s-7-6-7-11a7 7 0 1 1 14 0c0 5-7 11-7 11Z M12 12a2 2 0 1 0 0-4 2 2 0 0 0 0 4Z",
  place: "M4 4h6v6H4z M14 14h6v6h-6z M10 7h4v10",
  legend: "M4 6h2 M9 6h11 M4 12h2 M9 12h11 M4 18h2 M9 18h11",
  blindPreview: "M4 4h16v16H4z M4 8h16 M4 12h16 M4 16h16",
  light: "M9 18h6 M10 22h4 M8 14a6 6 0 1 1 8 0c-.6.6-1 1.3-1 2H9c0-.7-.4-1.4-1-2Z",
  cover: "M4 4h16v16H4z M4 8h16 M4 12h16 M4 16h16",
  chevronRight: "M9 6l6 6-6 6",
  chevronDown: "M6 9l6 6 6-6",
  plus: "M12 5v14 M5 12h14",
  minus: "M5 12h14",
  arrowUp: "M12 19V5 M6 11l6-6 6 6",
  arrowDown: "M12 5v14 M6 13l6 6 6-6",
  edit: "M4 20h4L19 9l-4-4L4 16v4Z",
  error: "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18Z M15 9l-6 6 M9 9l6 6",
  warning: "M12 3 2 20h20L12 3Z M12 10v4 M12 17h.01",
  info: "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18Z M12 11v5 M12 8h.01",
  check: "M5 12l5 5L20 7",
  bind: "M9 15l6-6 M7 11l-2 2a3 3 0 0 0 4 4l2-2 M17 13l2-2a3 3 0 0 0-4-4l-2 2",
  reset: "M4 12a8 8 0 1 0 3-6 M4 4v4h4",
  more: "M5 12h.01 M12 12h.01 M19 12h.01",
  lock: "M6 11h12v10H6z M8 11V7a4 4 0 0 1 8 0v4",
  play: "M7 4l13 8-13 8V4Z",
  language: "M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18Z M3 12h18 M12 3c3 3 3 15 0 18 M12 3c-3 3-3 15 0 18",
  simulation: "M3 12h4l3-8 4 16 3-8h4"
};

export function icon(name, size = 16) {
  const svg = document.createElementNS("http://www.w3.org/2000/svg", "svg");
  svg.setAttribute("viewBox", "0 0 24 24");
  svg.setAttribute("width", size);
  svg.setAttribute("height", size);
  svg.setAttribute("class", "i");
  svg.setAttribute("aria-hidden", "true");
  const path = document.createElementNS("http://www.w3.org/2000/svg", "path");
  path.setAttribute("d", paths[name] ?? paths.widget);
  svg.append(path);
  return svg;
}

export function hasIcon(name) {
  return Object.hasOwn(paths, name);
}

// Context and drop-down menus with keyboard navigation.
let openMenu = null;
export function showMenu(items, x, y, { onClose } = {}) {
  closeMenu();
  const menu = h("div", { class: "menu", role: "menu", tabindex: "-1" });
  const buttons = [];
  for (const item of items) {
    if (item === "-") {
      menu.append(h("div", { class: "menu-separator", role: "separator" }));
      continue;
    }
    const button = h("button", { class: "menu-item", role: "menuitem", disabled: item.disabled, type: "button" },
      h("span", { class: "menu-icon" }, item.icon ? icon(item.icon) : null),
      h("span", { class: "menu-label" }, item.label),
      h("span", { class: "menu-shortcut" }, item.shortcut ?? ""));
    if (item.checked) button.setAttribute("aria-checked", "true");
    button.addEventListener("click", () => {
      closeMenu();
      item.run?.();
    });
    buttons.push(button);
    menu.append(button);
  }
  document.body.append(menu);
  const rect = menu.getBoundingClientRect();
  menu.style.left = Math.min(x, innerWidth - rect.width - 4) + "px";
  menu.style.top = Math.min(y, innerHeight - rect.height - 4) + "px";
  const enabled = () => buttons.filter(b => !b.disabled);
  menu.addEventListener("keydown", event => {
    const list = enabled();
    const index = list.indexOf(document.activeElement);
    if (event.key === "ArrowDown") list[(index + 1) % list.length]?.focus();
    else if (event.key === "ArrowUp") list[(index - 1 + list.length) % list.length]?.focus();
    else if (event.key === "Escape") closeMenu();
    else return;
    event.preventDefault();
    event.stopPropagation();
  });
  const outside = event => {
    if (!menu.contains(event.target)) closeMenu();
  };
  setTimeout(() => document.addEventListener("pointerdown", outside, true));
  openMenu = { menu, outside, onClose };
  enabled()[0]?.focus();
  return menu;
}

export function closeMenu() {
  if (!openMenu) return;
  openMenu.menu.remove();
  document.removeEventListener("pointerdown", openMenu.outside, true);
  openMenu.onClose?.();
  openMenu = null;
}

// Modal dialog in the style of a Windows content dialog. Resolves with the
// id of the pressed button (or null for Esc) and the form values.
export function dialog({ title, body, buttons = [{ id: "ok", label: "OK", primary: true }, { id: "cancel", label: tr("Cancel") }], width }) {
  return new Promise(resolve => {
    const backdrop = h("div", { class: "dialog-backdrop" });
    const form = h("form", { class: "dialog", role: "dialog", "aria-modal": "true", "aria-label": title, style: width ? { width } : null });
    const footer = h("div", { class: "dialog-buttons" });
    const finish = id => {
      const values = Object.fromEntries(new FormData(form).entries());
      backdrop.remove();
      previous?.focus?.();
      resolve({ id, values });
    };
    for (const button of buttons) {
      footer.append(h("button", { type: button.primary ? "submit" : "button", class: "btn" + (button.primary ? " primary" : ""), onclick: button.primary ? null : () => finish(button.id) }, button.label));
    }
    form.addEventListener("submit", event => {
      event.preventDefault();
      finish(buttons.find(b => b.primary)?.id ?? "ok");
    });
    form.addEventListener("keydown", event => {
      if (event.key === "Escape") {
        event.preventDefault();
        finish(null);
      }
    });
    form.append(h("h2", { class: "dialog-title" }, title), h("div", { class: "dialog-body" }, body), footer);
    const previous = document.activeElement;
    backdrop.append(form);
    document.body.append(backdrop);
    (form.querySelector("input, select, textarea") ?? form.querySelector(".btn.primary"))?.focus();
  });
}

export async function prompt(title, label, value = "", { hint, validate } = {}) {
  for (;;) {
    const input = h("input", { name: "value", value, class: "text", spellcheck: "false", autocomplete: "off" });
    const { id, values } = await dialog({ title, body: [h("label", { class: "dialog-field" }, label, input), hint ? h("p", { class: "dialog-hint" }, hint) : null] });
    if (id !== "ok") return null;
    const problem = validate?.(values.value);
    if (!problem) return values.value;
    await dialog({ title, body: h("p", {}, problem), buttons: [{ id: "ok", label: "OK", primary: true }] });
    value = values.value;
  }
}

let toastTimer;
export function notify(text, kind = "info") {
  let toast = document.querySelector(".notification");
  if (!toast) {
    toast = h("div", { class: "notification", role: "status" });
    document.body.append(toast);
  }
  toast.className = "notification " + kind;
  toast.replaceChildren(icon(kind === "error" ? "error" : kind === "warning" ? "warning" : "info"), h("span", {}, text));
  toast.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { toast.hidden = true; }, kind === "error" ? 8000 : 3500);
}

// Display name of a recent entry: the .taktproj file name, or a folder name
// for entries saved by older versions.
export function projectName(path) {
  return path.split(/[\\/]/).at(-1).replace(/\.taktproj$/i, "");
}

// A file path that may wrap after each folder separator.
export function wrappablePath(path) {
  return path.split(/(?<=[\\/])/).flatMap((part, index) => index ? [h("wbr"), part] : [part]);
}
