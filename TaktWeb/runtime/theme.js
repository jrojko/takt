// Colour scheme of the page: light, dark or the system's (prefers-color-scheme).
// The choice is kept in localStorage; the document gets data-theme with the
// scheme in effect, which selects the dark colour tokens in style.css.

export const SCHEMES = ["light", "dark", "system"];
export const SCHEME_LABELS = { light: "Light##scheme", dark: "Dark##scheme", system: "System" };
const KEY = "takt-web-scheme";
const media = globalThis.matchMedia?.("(prefers-color-scheme: dark)");
let current = "system";

export function storedScheme() {
  try {
    const value = localStorage.getItem(KEY);
    return SCHEMES.includes(value) ? value : "system";
  } catch {
    return "system";
  }
}

export function currentScheme() {
  return current;
}

function apply() {
  const dark = current === "dark" || (current === "system" && Boolean(media?.matches));
  document.documentElement.dataset.theme = dark ? "dark" : "light";
  globalThis.dispatchEvent?.(new CustomEvent("takt-scheme", { detail: { scheme: current, dark } }));
}

export function setScheme(scheme, store = true) {
  current = SCHEMES.includes(scheme) ? scheme : "system";
  if (store) {
    try {
      localStorage.setItem(KEY, current);
    } catch {
      // Without storage the choice lasts until the page is reloaded.
    }
  }
  apply();
}

export function initScheme() {
  setScheme(storedScheme(), false);
}

media?.addEventListener?.("change", () => {
  if (current === "system") apply();
});
