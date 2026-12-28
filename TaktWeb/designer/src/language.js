// Loaded before the rest of the Designer, because its modules hold translated
// texts from the start. ?lang=cs|en in the address wins over the saved choice.

import { LANGUAGES, language, setLanguage } from "./i18n.js";

function choice() {
  const asked = new URLSearchParams(location.search).get("lang");
  if (LANGUAGES.includes(asked)) return asked;
  try {
    const saved = JSON.parse(localStorage.getItem("takt-designer") ?? "{}").language;
    if (LANGUAGES.includes(saved)) return saved;
  } catch { /* the default below */ }
  return /^(cs|sk)\b/i.test(navigator.language) ? "cs" : "en";
}

setLanguage(choice());
document.documentElement.lang = language();
