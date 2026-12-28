// Displays the web is designed for: a named size of the visible page area in
// CSS pixels. A project keeps its own list in site.json → displays; without
// one the defaults below apply. The Runtime does not use them.

import { tr } from "../i18n.js";

export const DISPLAY_KINDS = [
  { id: "desktop", label: tr("Computer") },
  { id: "tablet", label: "Tablet" },
  { id: "phone", label: tr("Phone") }
];

export const DEFAULT_DISPLAYS = [
  { id: "desktop", label: tr("Computer"), kind: "desktop", width: 1440, height: 900 },
  { id: "tablet-large", label: tr("Larger tablet"), kind: "tablet", width: 1280, height: 800 },
  { id: "tablet-small", label: tr("Smaller tablet"), kind: "tablet", width: 1024, height: 600 },
  { id: "phone", label: tr("Phone"), kind: "phone", width: 390, height: 844 }
];

export const MIN_DISPLAY = 240;
export const MAX_DISPLAY = 7680;

export function displaysOf(site) {
  return Array.isArray(site?.displays) && site.displays.length ? site.displays : DEFAULT_DISPLAYS;
}

// A usable size from user input, or the previous one.
export function displaySize(value, previous) {
  const size = Math.round(Number(value));
  return size > 0 ? Math.max(MIN_DISPLAY, Math.min(MAX_DISPLAY, size)) : previous;
}

export function newDisplay(displays) {
  let number = displays.length + 1;
  while (displays.some(display => display.id === "display-" + number)) number++;
  return { id: "display-" + number, label: tr("Display {0}", number), kind: "tablet", width: 1280, height: 800 };
}

// The size the surface shows: `view` is the user's choice, either a display
// of the project ({ id, rotated }) or also a size of their own ({ width, height }).
export function viewportOf(site, view) {
  const displays = displaysOf(site);
  const display = displays.find(item => item.id === view.id) ?? displays[0];
  const custom = Boolean(view.width && view.height);
  const { width, height } = custom ? view : display;
  return {
    id: custom ? "custom" : display.id, label: custom ? tr("Custom") : display.label, kind: display.kind,
    width: view.rotated ? height : width, height: view.rotated ? width : height, rotated: Boolean(view.rotated)
  };
}
