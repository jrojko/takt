import { mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { parse, serialize } from 'parse5';
import { languages } from './languages.mjs';
import { orderedTopics } from './navigation.mjs';
import { topicsIn } from './project.mjs';
import { attr, escape, matchesClass, walk } from './html.mjs';

import { outDir as dist, webPath, stripBase, chapterPath } from './deployment.mjs';

for (const lang of Object.keys(languages)) {
  const { prefix, book: texts, sections: sectionTitles, contents: contentsTitle } = languages[lang];
  const book = new URL(prefix + 'tisk/', dist);
  const own = new Map(topicsIn(lang).map(t => [t.id, t]));
  const chapters = [{ id: 'uvod', route: chapterPath('', lang), section: 'zacatek', title: texts.first },
    ...orderedTopics.map(({ id }) => ({ ...own.get(id), route: chapterPath(id, lang) }))];
  const others = Object.keys(languages).filter(other => other !== lang)
    .map(other => '<a href="' + webPath(chapterPath('tisk', other)) + '" lang="' + other + '" hreflang="' + other + '">' + escape(languages[other].label) + '</a>').join('');
  const byRoute = new Map(chapters.map(c => [c.route, c.id]));
  const styles = new Map();
  const body = chapters.map(({ id, route, title }, i) => {
    const page = parse(readFileSync(new URL('.' + route + 'index.html', dist), 'utf8'));
    const all = [...walk(page)];
    const content = all.find(n => matchesClass(n, 'sl-markdown-content'));
    if (!content) throw Error('Nenalezen obsah kapitoly: ' + route);
    for (const n of all) {
      if (n.tagName === 'link' && attr(n, 'rel') === 'stylesheet') {
        styles.set(attr(n, 'href'), n);
      }
    }
    for (const n of [...walk(content)]) {
      if (['button', 'script', 'link'].includes(n.tagName) || matchesClass(n, 'sl-anchor-link')) {
        n.parentNode.childNodes = n.parentNode.childNodes.filter(child => child !== n);
        continue;
      }
      const nodeId = n.attrs?.find(x => x.name === 'id');
      if (nodeId) nodeId.value = id + '--' + nodeId.value;
      const href = n.attrs?.find(x => x.name === 'href');
      if (!href || !(href.value.startsWith('/') || href.value.startsWith('#'))) continue;
      const [path, anchor] = href.value.split('#');
      const chapter = path ? byRoute.get(stripBase(path)) : id;
      if (chapter) href.value = '#' + chapter + (anchor && anchor !== '_top' ? '--' + anchor : '');
    }
    return '<section class="book-chapter" id="' + id + '"><p class="book-kicker">' + escape(texts.chapter) + ' ' +
      String(i + 1).padStart(2, '0') + '</p><h1>' + escape(title) + '</h1><div class="sl-markdown-content">' +
      serialize(content) + '</div></section>';
  });
  const styleLinks = [...styles].map(([href, n]) => '<link rel="stylesheet" href="' + href + '"' +
    (attr(n, 'media') ? ' media="' + attr(n, 'media') + '"' : '') + '>').join('');
  const toc = chapters.map(({ id, title, section }, i) => {
    const divider = chapters[i - 1]?.section !== section
      ? '<li class="book-toc-section">' + escape(sectionTitles[section]) + '</li>' : '';
    return divider + '<li value="' + (i + 1) + '"><a href="#' + id + '">' + escape(title) + '</a></li>';
  }).join('');
  const html = `<!doctype html><html lang="${lang}" data-theme="light"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1"><title>${escape(texts.title)}</title>
<link rel="icon" href="${webPath('/mark.svg')}">${styleLinks}
<style>
body{background:#fcfdfc;color:#172620}
.book{width:min(100% - 2rem,48rem);margin:2rem auto;font:1rem/1.65 var(--sl-font)}
.book h1{line-height:1.12}.book-chapter>h1{margin-block-end:.85rem}.book-kicker{font:650 .83rem var(--sl-font-mono);letter-spacing:.13em;color:#087c6c}
.book-intro{padding:1.5rem 1.7rem;border-radius:1rem;background:#edf6f1;border:1px solid #cfdfd6}
.book-intro h1{font-size:clamp(2rem,9vw,4rem);margin:.1em 0}
.book-chapter{margin:2.5rem 0}.book a{color:#155a4f}.book nav ol{padding-inline-start:2.1rem}
.book-toc-section{list-style:none;font-weight:700;margin:.5em 0 .1em;break-after:avoid}
.print-controls{display:flex;flex-wrap:wrap;gap:1rem;align-items:center;margin-bottom:1.4rem}
.print-controls button{border:0;border-radius:.5rem;padding:.45rem .8rem;background:#087b71;color:white;cursor:pointer}
@media print{.book{margin:0;width:auto;font-size:10.5pt}.book-chapter{margin:8mm 0 0}.book-intro{break-after:page}.book nav li{break-inside:avoid}.book-intro{border:0;padding:0;background:none}.book-intro h1{margin-top:22mm;font-size:40pt!important}.book nav{margin-top:10mm}.book nav ol{columns:2;column-gap:9mm;font-size:9.4pt}.book nav li{line-height:1.5}}
</style></head>
<body><main class="book">
<div class="print-controls"><a href="${webPath(chapterPath('', lang))}">${escape(texts.back)}</a><button type="button" id="print">${escape(texts.print)}</button>${others}</div>
<div class="book-intro"><p class="book-kicker">${escape(texts.kicker)}</p><h1>Takt</h1><p>${escape(texts.subtitle)}</p>
<nav aria-label="${escape(texts.toc)}"><h2>${escape(contentsTitle)}</h2><ol>${toc}</ol></nav></div>
${body.join('\n')}</main>
<script>document.getElementById('print').addEventListener('click',()=>window.print());</script></body></html>`;
  mkdirSync(book, { recursive:true });
  writeFileSync(new URL('index.html', book), html);
}
