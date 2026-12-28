// Texts of the runtime and of the Web Designer. The source code holds the English
// text, which is also the key of its translations; {0}, {1}… stand for values.
// "Text##context" tells apart equal English texts with different translations.
// "{0} file|{0} files" has a form for each number, chosen by the first value.
// A text without a translation stays English. designer/test-i18n.mjs checks
// that every text of the sources has one.

import czech from "./texts-cs.js";

export const LANGUAGES = ["en", "cs"];
const locales = { en: "en-GB", cs: "cs-CZ" };
const dictionaries = { cs: { ...czech } };
// Forms of a number: English one, more; Czech one, two to four, more.
const forms = { en: n => n === 1 ? 0 : 1, cs: n => n === 1 ? 0 : n >= 2 && n <= 4 ? 1 : 2 };
let current = "en";
let source = () => current;

export const supported = language => LANGUAGES.includes(language) ? language : "en";

// A web without "language" in site.json comes from the time before that key.
export const webLanguage = site => supported(site?.language ?? "cs");

// The language of the web comes from "language" in site.json, that of the
// Designer from its own setting (designer/src/language.js).
export function setLanguage(language) {
  current = supported(language);
}

// The Designer server answers each request in the language of its window.
export function setLanguageSource(read) {
  source = read;
}

export function addTexts(language, texts) {
  Object.assign(dictionaries[language], texts);
}

export const language = () => source();
export const locale = () => locales[source()];

export function translate(target, text, ...values) {
  const found = Object.hasOwn(dictionaries[target] ?? {}, text) ? dictionaries[target][text] : text.split("##")[0];
  const variants = values.length ? found.split("|") : [found];   // a name without values may hold "|"
  const pattern = variants[variants.length > 1 ? forms[Object.hasOwn(dictionaries, target) ? target : "en"](Number(values[0])) : 0];
  return values.length ? pattern.replace(/\{(\d+)\}/g, (_, index) => String(values[index])) : pattern;
}

export const tr = (text, ...values) => translate(source(), text, ...values);
