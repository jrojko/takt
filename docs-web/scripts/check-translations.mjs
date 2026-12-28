// Checks that every chapter exists in all languages with the same structure, links, examples and codes,
// and that each translation was reviewed against the current English text.
//   node scripts/check-translations.mjs                    check
//   node scripts/check-translations.mjs --confirm <id>...  record that the translations correspond to the English text
//   node scripts/check-translations.mjs --confirm --all
import { existsSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import { docs, site, topics } from './project.mjs';
import { languages, translations } from './languages.mjs';
import { compareChapters, difference, fingerprint, outline } from './translation.mjs';

const recordFile = new URL('translations.json', site);
const record = existsSync(recordFile) ? JSON.parse(readFileSync(recordFile, 'utf8')) : {};
const chapters = [{ id: 'uvod', path: 'index.md' }, ...topics.map(({ id, path }) => ({ id, path }))];
const [mode, ...names] = process.argv.slice(2);
if (mode !== undefined && (mode !== '--confirm' || !names.length)) throw Error('Usage: check-translations.mjs [--confirm <id>...|--all]');

const errors = [];
const read = (lang, path) => readFileSync(new URL((lang ? languages[lang].prefix : '') + path, docs), 'utf8');
const outlines = new Map();
for (const lang of [null, ...translations]) {
  const prefix = lang ? languages[lang].prefix : '';
  const known = new Set(chapters.map(c => c.path));
  for (const { id, path } of chapters) {
    if (!existsSync(new URL(prefix + path, docs))) errors.push(id + ' (' + lang + '): missing chapter ' + prefix + path);
    else outlines.set(lang + ':' + id, outline(read(lang, path)));
  }
  if (!lang) continue;
  for (const file of readdirSync(new URL(prefix, docs), { recursive: true })) {
    const path = file.replaceAll('\\', '/');
    if (path.endsWith('.md') && !known.has(path)) errors.push(prefix + path + ': no English chapter');
  }
}

/** Language-neutral target: chapter and the position of the heading, not its translated anchor. */
function resolve(lang, url, current) {
  const prefix = lang ? '/' + languages[lang].prefix : '/';
  if (/^\/generated\/(?:examples|grammar)\//.test(url) || !/^[/#]/.test(url)) return url;
  if (url.startsWith('/generated/')) {
    if (!lang) return url;
    return url.startsWith('/generated' + prefix) ? url.replace('/generated' + prefix, '/generated/').replace(/^\/generated(\/diagrams\/)/, '$1') : null;
  }
  if (url.startsWith('/diagrams/')) return lang ? null : url;
  const [path, anchor] = url.split('#');
  if (path && !path.startsWith(prefix)) return null;
  const id = !path ? current : path.slice(prefix.length).replace(/\/$/, '') || 'uvod';
  const target = outlines.get(lang + ':' + id);
  if (!target) return null;
  if (!anchor) return id;
  const heading = target.anchors.get(decodeURIComponent(anchor));
  return heading === undefined ? null : id + '#' + heading;
}

const report = process.env.TAKT_DOCS_INLINE === '1';
const hashes = new Map(chapters.map(({ id, path }) => [id, fingerprint(read(null, path))]));
for (const lang of translations) for (const { id } of chapters) {
  const source = outlines.get('null:' + id), target = outlines.get(lang + ':' + id);
  if (!target) continue;
  errors.push(...compareChapters(id, source, target, lang, resolve));
  // Not an error: placeholders and quoted words may be translated. Useful when reviewing a translation.
  if (report) {
    const missing = difference(source.inline, target.inline), extra = difference(target.inline, source.inline);
    if (missing.length || extra.length) console.log(id + ' (' + lang + ') inline code: -' + JSON.stringify(missing) + ' +' + JSON.stringify(extra));
  }
}
if (errors.length) throw Error(errors.join('\n'));

if (mode === '--confirm') {
  const ids = names[0] === '--all' ? chapters.map(c => c.id) : names;
  for (const id of ids) if (!hashes.has(id)) throw Error('Unknown chapter: ' + id);
  for (const lang of translations) {
    const known = record[lang] ?? {};
    for (const id of ids) known[id] = hashes.get(id);
    record[lang] = Object.fromEntries(Object.entries(known).filter(([id]) => hashes.has(id)).sort(([a], [b]) => a < b ? -1 : 1));
  }
  writeFileSync(recordFile, JSON.stringify(record, null, 2) + '\n');
  console.log('Confirmed: ' + ids.length + ' chapters.');
} else {
  const stale = translations.flatMap(lang => chapters.filter(({ id }) => record[lang]?.[id] !== hashes.get(id)).map(({ id }) => id + ' (' + lang + ')'));
  if (stale.length) throw Error('The English text has changed since the translation was last reviewed: ' + stale.join(', ') +
    '\nUpdate the translation, then run: npm run translations:confirm -- <id>');
  console.log('Translations: ' + chapters.length + ' chapters in ' + translations.length + ' language(s) correspond to the English text.');
}
