// Languages of the handbook and every text that the build scripts add to the chapters.
// English is the authored original at the root of the site; a translation lives under its prefix with the same identifiers.
export const languages = {
  en: {
    prefix: '', label: 'English', site: 'Takt / handbook', index: 'Takt · handbook', pdf: 'Takt-handbook.pdf',
    introduction: 'Introduction', printLink: 'Complete handbook for printing', contents: 'Contents', related: 'Related chapters',
    template: 'message template', templates: 'message templates',
    severity: { error: 'Error', warning: 'Warning', info: 'Information' },
    reference: { error: 'error', warning: 'warning', info: 'information' },
    book: {
      title: 'Takt | Complete handbook', kicker: 'TECOMAT FOXTROT · DOCUMENTATION', subtitle: 'Complete handbook',
      first: 'What Takt is', chapter: 'CHAPTER', toc: 'Contents of the handbook', back: '← Web handbook',
      print: 'Print / save as PDF',
    },
    sections: {
      zacatek: 'Getting started', navody: 'Practical guides', praxe: 'Takt in practice', reference: 'Language reference',
      nastroje: 'Tools', diagnostika: 'Diagnostics', implementace: 'Implementation',
    },
  },
  cs: {
    prefix: 'cs/', label: 'Čeština', site: 'Takt / příručka', index: 'Takt · příručka', pdf: 'Takt-prirucka.pdf',
    introduction: 'Úvod', printLink: 'Souvislá příručka k tisku', contents: 'Obsah', related: 'Související kapitoly',
    template: 'šablona hlášení', templates: 'šablony hlášení',
    severity: { error: 'Chyba', warning: 'Varování', info: 'Informace' },
    reference: { error: 'chyba', warning: 'varování', info: 'informace' },
    book: {
      title: 'Takt | Souvislá příručka', kicker: 'TECOMAT FOXTROT · DOKUMENTACE', subtitle: 'Souvislá příručka',
      first: 'Co je Takt', chapter: 'KAPITOLA', toc: 'Obsah příručky', back: '← Webová příručka',
      print: 'Vytisknout / uložit do PDF',
    },
    sections: {
      zacatek: 'Začínáme', navody: 'Praktické návody', praxe: 'Takt v praxi', reference: 'Jazyková reference',
      nastroje: 'Nástroje', diagnostika: 'Diagnostika', implementace: 'Implementace',
    },
  },
};
export const original = 'en';
export const translations = Object.keys(languages).filter(lang => lang !== original);

/** Language of a chapter from its path, either relative to the content folder or absolute. */
export function languageOf(path = '') {
  const inside = path.replaceAll('\\', '/').split('/content/docs/').at(-1);
  return translations.find(lang => inside.startsWith(languages[lang].prefix)) ?? original;
}
