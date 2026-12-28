import { readdirSync, readFileSync, statSync } from 'node:fs';
import { resolve, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { parse } from 'parse5';
import { base, outDir, stripBase } from './deployment.mjs';
import { attr, walk } from './html.mjs';
import { languages } from './languages.mjs';

const dir = fileURLToPath(outDir);
const origin = 'http://takt.local';
const errors = [];
const cache = new Map();
function html(path) {
  if (!cache.has(path)) {
    const nodes = [...walk(parse(readFileSync(path, 'utf8')))];
    const ids = nodes.map(n => attr(n, 'id')).filter(Boolean);
    cache.set(path, { nodes, ids: new Set(ids) });
  }
  return cache.get(path);
}
let count = 0, pages = 0;
for (const rel of readdirSync(dir, { recursive: true }).filter(x => x.endsWith('.html'))) {
  pages++;
  const page = base + '/' + rel.split(sep).join('/').replace(/index\.html$/, '');
  for (const node of html(resolve(dir, rel)).nodes) {
    for (const key of ['href', 'src']) {
      const link = attr(node, key);
      if (!link || /^(?:data:|mailto:|tel:)/.test(link)) continue;
      const url = new URL(link, origin + page);
      if (url.origin !== origin) {
        if (key === 'src' || (node.tagName === 'link' && ['stylesheet','preconnect'].includes(attr(node, 'rel'))))
          errors.push(page + ': external dependency at run time ' + link);
        continue;
      }
      if (base && !url.pathname.startsWith(base + '/')) { errors.push(page + ': link outside the deployment ' + link); continue; }
      let dest = resolve(dir, '.' + stripBase(decodeURIComponent(url.pathname)));
      if (relative(dir, dest).startsWith('..' + sep)) { errors.push(page + ': mimo web ' + link); continue; }
      if (statSync(dest, { throwIfNoEntry:false })?.isDirectory()) dest = resolve(dest, 'index.html');
      if (!statSync(dest, { throwIfNoEntry:false })?.isFile()) errors.push(page + ': nenalezeno ' + link);
      else if (url.hash && dest.endsWith('.html') && !html(dest).ids.has(decodeURIComponent(url.hash.slice(1))))
        errors.push(page + ': anchor not found ' + link);
      count++;
    }
  }
}
if (errors.length) throw Error([...new Set(errors)].join('\n'));
console.log('Verified: ' + pages + ' HTML pages, ' + count + ' internal links and resources.');
for (const [lang, { prefix }] of Object.entries(languages)) {
  const index = JSON.parse(readFileSync(resolve(dir, 'generated/' + prefix + 'temata.json'), 'utf8'));
  const manifest = JSON.parse(readFileSync(resolve(dir, 'generated/' + prefix + 'diagnostiky.json'), 'utf8'));
  for (const link of [index.introduction, ...index.topics.flatMap(t => [t.url, t.markdown]),
    ...manifest.map(d => d.documentation)]) {
    const url = new URL(link, origin);
    if (base && !url.pathname.startsWith(base + '/')) throw Error('The index points outside the handbook: ' + link);
    let file = resolve(dir, '.' + stripBase(decodeURIComponent(url.pathname)));
    if (statSync(file, { throwIfNoEntry:false })?.isDirectory()) file = resolve(file, 'index.html');
    if (!statSync(file, { throwIfNoEntry:false })?.isFile() ||
        (url.hash && !html(file).ids.has(decodeURIComponent(url.hash.slice(1)))))
      throw Error('The index points to a target that does not exist: ' + link);
  }
  console.log('Verified the machine index (' + lang + '): ' + index.topics.length + ' topics and ' + manifest.length + ' diagnostics.');
}
