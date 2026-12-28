import { site } from './project.mjs';
import { visit } from 'unist-util-visit';
import { languages, original } from './languages.mjs';

export const publicBuild = process.env.TAKT_DOCS_PUBLIC === '1';
// Address of the public build, e.g. TAKT_DOCS_SITE=https://example.org TAKT_DOCS_BASE=/takt.
export const publicSite = publicBuild ? process.env.TAKT_DOCS_SITE : undefined;
export const base = publicBuild ? (process.env.TAKT_DOCS_BASE ?? '').replace(/\/+$/, '') : '';
if (base && !base.startsWith('/')) throw Error('TAKT_DOCS_BASE must start with a slash: ' + base);
export const outDir = new URL(publicBuild ? 'dist-public/' : 'dist/', site);
export const webPath = path => path.startsWith('/') && !path.startsWith('//') ? base + path : path;
export const stripBase = path => base && path.startsWith(base + '/') ? path.slice(base.length) : path;
/** Address of a chapter; the introduction has an empty identifier. */
export const chapterPath = (id, lang = original) => '/' + languages[lang].prefix + (id ? id + '/' : '');
export const agentPath = (id, lang = original) => '/generated/' + languages[lang].prefix + 'markdown/' + id + '.txt';

export function deploymentLinks() {
  return tree => visit(tree, node => {
    if (['link', 'image', 'definition'].includes(node.type)) node.url = webPath(node.url);
  });
}
