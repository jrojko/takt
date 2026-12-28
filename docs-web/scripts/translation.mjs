import { createHash } from 'node:crypto';
import remarkParse from 'remark-parse';
import { unified } from 'unified';
import { visit } from 'unist-util-visit';
import GithubSlugger from 'github-slugger';
import YAML from 'yaml';

/** What a translation is checked against: the title, the description and the text, not the navigation metadata. */
export function fingerprint(markdown) {
  const text = markdown.replace(/^\uFEFF/, '').replace(/\r\n/g, '\n');
  const { meta, body } = split(text);
  const content = [meta.title, meta.description, body.replace(/[ \t]+$/gm, '').trim()].join('\n');
  return createHash('sha256').update(content).digest('hex');
}

function split(markdown) {
  const text = markdown.replace(/^\uFEFF/, '').replace(/\r\n/g, '\n');
  const match = /^---\n([\s\S]+?)\n---\n/.exec(text);
  return match ? { meta: YAML.parse(match[1]), body: text.slice(match[0].length) } : { meta: {}, body: text };
}

/** Code without comments, so that only comments may differ between languages. */
export function codeOnly(code) {
  return code
    .replace(/"(?:[^"\\\n]|\\.)*"|'(?:[^'\\\n]|\\.)*'|\/\/[^\n]*|\/\*[\s\S]*?(?:\*\/|$)|\(\*[\s\S]*?\*\)/g,
      part => /^["']/.test(part) ? part : '')
    .replace(/^(\s*#(?:error|warning))\b.*$/gm, '$1').replace(/[ \t]+$/gm, '');
}

/** The parts of a chapter that every language must have in common. */
export function outline(markdown) {
  const { body } = split(markdown);
  const tree = unified().use(remarkParse).parse(body);
  const result = { headings: [], anchors: new Map(), code: [], images: [], links: [], inline: [], tables: [], asides: [] };
  const slugger = new GithubSlugger();
  let pending = [];
  const text = node => node.value ?? (node.children ?? []).filter(n => n.type !== 'html').map(text).join('');
  const label = node => node.type === 'image' ? node.alt ?? '' : text(node);
  visit(tree, node => {
    if (node.type === 'html') {
      for (const [, id] of node.value.matchAll(/<(?:span|a)\b[^>]*\bid="([^"]+)"/g)) pending.push(id);
    } else if (node.type === 'heading') {
      const index = result.headings.length;
      result.headings.push(node.depth);
      result.anchors.set(slugger.slug(label(node)), index);
      const inside = [];
      visit(node, 'html', child => { for (const [, id] of child.value.matchAll(/\bid="([^"]+)"/g)) inside.push(id); });
      for (const id of [...pending, ...inside]) result.anchors.set(id, index);
      pending = [];
    } else if (node.type === 'code') {
      result.code.push({ info: [node.lang, node.meta].filter(Boolean).join(' '), code: node.value });
    } else if (node.type === 'image') result.images.push(node.url);
    else if (node.type === 'link') result.links.push(node.url);
    else if (node.type === 'inlineCode') result.inline.push(node.value);
  });
  // remark-parse alone does not know tables and asides; count them in the text outside code.
  let fence, table = false;
  for (const line of body.split('\n')) {
    const marker = /^ {0,3}(`{3,}|~{3,})(.*)$/.exec(line);
    if (marker) {
      if (!fence) fence = marker[1];
      else if (marker[1][0] === fence[0] && marker[1].length >= fence.length && !marker[2].trim()) fence = undefined;
      table = false;
      continue;
    }
    if (fence) continue;
    const aside = /^\s*:::(\w+)/.exec(line);
    if (aside) result.asides.push(aside[1]);
    if (/^\s*\|/.test(line)) {
      if (!table) result.tables.push({ rows: 0, columns: line.replace(/\\\|/g, '').replace(/`[^`]*`/g, '').split('|').length - 2 });
      result.tables.at(-1).rows++;
      table = true;
    } else table = false;
  }
  return result;
}

const counts = values => values.reduce((map, value) => map.set(value, (map.get(value) ?? 0) + 1), new Map());
/** Values that one list has more often than the other. */
export function difference(left, right) {
  const other = counts(right);
  return [...counts(left)].flatMap(([value, count]) => Array(Math.max(0, count - (other.get(value) ?? 0))).fill(value));
}

/**
 * Compare a translated chapter with the original.
 * @param resolve function (lang, url, id) => language-neutral target of a link or image, or null when it does not exist
 */
export function compareChapters(id, source, target, lang, resolve) {
  const errors = [];
  const report = message => errors.push(id + ' (' + lang + '): ' + message);
  const same = (name, left, right) => {
    if (JSON.stringify(left) === JSON.stringify(right)) return;
    const at = left.findIndex((value, i) => JSON.stringify(value) !== JSON.stringify(right[i]));
    report(name + ' differ, first at ' + ((at < 0 ? left.length : at) + 1) + ' (' + left.length + ' / ' + right.length + ')');
  };
  same('headings', source.headings, target.headings);
  same('tables', source.tables, target.tables);
  same('asides', source.asides, target.asides);
  same('code blocks', source.code.map(c => c.info), target.code.map(c => c.info));
  for (const [i, { info, code }] of source.code.entries()) {
    // A text diagram may contain words; its lines still have to correspond.
    const compare = info === 'text' ? value => value.split('\n').length : codeOnly;
    if (target.code[i] && compare(code) !== compare(target.code[i].code)) report('code block ' + (i + 1) + ' differs');
  }
  for (const name of ['images', 'links']) {
    const targets = [[original => resolve(null, original, id), source[name]], [url => resolve(lang, url, id), target[name]]]
      .map(([map, urls]) => urls.map(url => {
        const value = map(url);
        if (value === null) report('unknown target ' + url);
        return value;
      }));
    for (const value of difference(targets[0], targets[1])) report('missing in ' + name + ': ' + value);
    for (const value of difference(targets[1], targets[0])) report('extra in ' + name + ': ' + value);
  }
  return errors;
}
