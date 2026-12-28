import { readFileSync } from 'node:fs';
import { chapterPath } from './deployment.mjs';
import { languageOf, languages } from './languages.mjs';
import { docs } from './project.mjs';

function glossary(lang) {
  const source = readFileSync(new URL(languages[lang].prefix + 'zacatek/zkratky.md', docs), 'utf8');
  const terms = new Map();
  for (const [, term, description] of source.matchAll(/^### ([\w /-]+)\r?\n\r?\n([^\r\n]+)/gm)) {
    const key = term.toLowerCase();
    if (terms.has(key)) throw Error('Duplicate acronym: ' + term);
    terms.set(key, { name: term, title: description, anchor: key.replaceAll('/', '').replaceAll(' ', '-') });
  }
  if (!terms.has('ir') || !terms.has('xpro')) throw Error('The list of acronyms does not contain IR and xPRO: ' + lang);
  const escape = value => value.replace(/[.*+?^\$\{\}()|[\]\\]/g, '\\$&').replaceAll('-', '[-‐‑]');
  const names = [...terms.values()].map(t => t.name).sort((a, b) => b.length - a.length).map(escape).join('|');
  // English has the ordinary words "run" and "halt", so only the exact form is an abbreviation there.
  const pattern = new RegExp('(?<![\\p{L}\\p{N}_])(?:' + names + ')(?![\\p{L}\\p{N}_])', lang === 'en' ? 'gu' : 'giu');
  return { terms, pattern };
}

export function acronymHints() {
  const glossaries = new Map(Object.keys(languages).map(lang => [lang, glossary(lang)]));
  const skip = new Set(['heading', 'link', 'linkReference', 'image', 'imageReference', 'definition', 'code', 'inlineCode', 'html']);
  return (tree, file) => {
    if (/(?:^|[\\/])zkratky\.md$/i.test(file.path ?? '')) return;
    const lang = languageOf(file.path);
    const { terms, pattern } = glossaries.get(lang);
    const page = chapterPath('zkratky-taktu', lang);
    function visit(node) {
      if (!node.children || skip.has(node.type)) return;
      node.children = node.children.flatMap(child => {
        if (child.type !== 'text') {
          visit(child);
          return [child];
        }
        const fragments = [];
        let start = 0;
        for (const match of child.value.matchAll(pattern)) {
          const value = match[0];
          const key = value.toLowerCase().replace(/[‐‑]/g, '-');
          const { title, anchor } = terms.get(key);
          if (match.index > start) fragments.push({ type: 'text', value: child.value.slice(start, match.index) });
          fragments.push({
            type: 'link', url: page + '#' + anchor, title,
            data: { hProperties: { className: ['acronym-hint'], ariaLabel: value + ': ' + title } },
            children: [{ type: 'text', value }],
          });
          start = match.index + value.length;
        }
        if (!fragments.length) return [child];
        if (start < child.value.length) fragments.push({ type: 'text', value: child.value.slice(start) });
        return fragments;
      });
    }
    visit(tree);
  };
}
