import { readdirSync, readFileSync } from 'node:fs';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { resolve, sep } from 'node:path';
import YAML from 'yaml';
import { languages, original } from './languages.mjs';

export const site = pathToFileURL(resolve(process.cwd()) + sep);
export const repo = process.env.TAKT_REPO_ROOT
  ? pathToFileURL(resolve(process.env.TAKT_REPO_ROOT) + sep) : new URL('../', site);
export const compiler = new URL('TaktCompiler/', repo);
export const docs = new URL('src/content/docs/', site);
// Folders of the chapters, in the order of the navigation.
export const sections = Object.keys(languages[original].sections);
export function frontMatter(input) {
  const match = input.replace(/\r\n/g, '\n').match(/^---\n([\s\S]+?)\n---\n/);
  if (!match) throw Error('The YAML metadata of the chapter is missing.');
  return YAML.parse(match[1]);
}
export const topics = sections.flatMap(section =>
  readdirSync(new URL(section + '/', docs)).filter(f => f.endsWith('.md')).map(file => {
    const path = section + '/' + file;
    const { slug: id, title, description, sidebar, grammars = [], diagnostics = [],
      related = [], implementation = [], sources = [] } = frontMatter(readFileSync(new URL(path, docs), 'utf8'));
    if (!/^[a-z0-9]+(?:-[a-z0-9]+)*$/.test(id)) throw Error('Invalid stable slug: ' + path);
    return { id, title, description, section, order: sidebar?.order ?? 0, ...(sidebar?.hidden === true ? { hidden: true } : {}), path,
      grammars, diagnostics, related, implementation, sources };
  }).sort((a,b) => a.order - b.order || a.id.localeCompare(b.id)));
/** Translated chapters keep the identifiers and metadata of the English ones; only the title and description are their own. */
const translatedTopics = new Map();
export function topicsIn(lang) {
  if (lang === original) return topics;
  if (!translatedTopics.has(lang)) translatedTopics.set(lang, readTranslated(lang));
  return translatedTopics.get(lang);
}
function readTranslated(lang) {
  const { prefix } = languages[lang];
  return topics.map(topic => {
    const path = prefix + topic.path;
    const { slug, title, description, ...rest } = frontMatter(readFileSync(new URL(path, docs), 'utf8'));
    if (slug !== prefix + topic.id) throw Error(path + ': the slug must be ' + prefix + topic.id);
    for (const key of Object.keys(rest)) if (key !== 'tableOfContents')
      throw Error(path + ': the field ' + key + ' belongs only to the English chapter');
    return { ...topic, title, description, path };
  });
}
export function repositoryFile(path) {
  if (!/^(?:TaktCompiler|TaktWorkbench|examples|docs-web)\/[\w./-]+$/.test(path) || path.split('/').includes('..'))
    throw Error('Invalid path to a source: ' + path);
  const prefix = 'docs-web/';
  return fileURLToPath(path.startsWith(prefix) ? new URL(path.slice(prefix.length), site) : new URL(path, repo));
}
