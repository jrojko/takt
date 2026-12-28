// The runtime's translation with the texts of the Designer added.

import { addTexts, tr, translate, webLanguage } from "../../runtime/i18n.js";
import czech from "./texts-cs.js";

export { LANGUAGES, language, locale, setLanguage, setLanguageSource, supported, webLanguage } from "../../runtime/i18n.js";
export { tr, translate };

addTexts("cs", czech);

// Text the Designer puts into the web (a label of a new button) is in the
// language of that web, not in the language of the editor.
export const webText = (site, text, ...values) => translate(webLanguage(site), text, ...values);

// The same for all texts of a new element.
const texts = new Set(["title", "label", "text", "description", "placeholder", "alt", "empty", "on", "off"]);

export function webContent(site, value) {
  if (Array.isArray(value)) return value.map(item => webContent(site, item));
  if (!value || typeof value !== "object") return value;
  return Object.fromEntries(Object.entries(value).map(([key, item]) => [key, texts.has(key) && typeof item === "string" ? webText(site, item) : webContent(site, item)]));
}
