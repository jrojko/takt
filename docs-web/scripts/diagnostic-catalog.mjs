import { readdirSync, readFileSync } from 'node:fs';
import { chapterPath } from './deployment.mjs';
import { languages, original } from './languages.mjs';

/**
 * Read the compiled diagnostic contract, regardless of which compiler stage owns the descriptor.
 * The catalogue documents stable compiler TKn codes, not platform-dependent exception text or CLI usage errors.
 */
export function loadDiagnosticCatalog(compiler) {
  const sources = new URL('src/', compiler);
  const variants = new Map();
  function scan(dir, relative = 'src/') {
    for (const entry of readdirSync(dir, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name, 'en'))) {
      if (entry.isDirectory()) {
        if (entry.name !== 'bin' && entry.name !== 'obj')
          scan(new URL(entry.name + '/', dir), relative + entry.name + '/');
        continue;
      }
      if (!entry.name.endsWith('.cs')) continue;
      const path = relative + entry.name;
      const text = readFileSync(new URL(entry.name, dir), 'utf8');
      const declarations = /\bDiagnosticDescriptor\s+(?<symbol>\w+)\s*=\s*(?<factory>new|E|W|I)\(\s*"(?<code>TK\d{4})"\s*,\s*(?:DiagnosticSeverity\.(?<severity>\w+)\s*,\s*)?(?<template>"(?:[^"\\]|\\.)*")\s*\)\s*;/g;
      const discovered = new Set();
      for (const { groups } of text.matchAll(declarations)) {
        const { symbol, factory, code, severity, template } = groups;
        const level = severity ?? { E: 'Error', W: 'Warning', I: 'Info' }[factory];
        if (!['Error', 'Warning', 'Info'].includes(level)) throw Error(path + ': unknown severity ' + code);
        discovered.add(code);
        if (!variants.has(code)) variants.set(code, []);
        variants.get(code).push({ severity: level.toLowerCase(), template: JSON.parse(template),
          source: 'TaktCompiler/' + path, symbol });
      }
      // mosaic-verify reports the detail produced by the post-build verification,
      // not a DiagnosticDescriptor with a fixed message template.
      if (path === 'src/Takt.Cli/MosaicVerify.cs') {
        const code = /\bconst string Code\s*=\s*"(TK\d{4})"\s*;/.exec(text)?.[1];
        const severity = /\(1,1\): (error|warning|info) \{Code\}: \{(?:ex\.Message|problem)\}/.exec(text)?.[1];
        if (!code || !severity) throw Error(path + ': cannot read mosaic-verify diagnostic');
        discovered.add(code);
        if (!variants.has(code)) variants.set(code, []);
        variants.get(code).push({ severity, template: '{detail}', source: 'TaktCompiler/' + path, symbol: 'Code' });
      }
      // A new descriptor written in a different C# form must not silently disappear from the catalogue.
      for (const [, code] of text.matchAll(/"((?:TK)\d{4})"/g)) {
        if (!discovered.has(code)) throw Error(path + ': could not read the template ' + code);
      }
    }
  }
  scan(sources);
  if (!variants.size) throw Error('No TK diagnostics found in ' + sources.href);
  return new Map([...variants].sort(([a], [b]) => a.localeCompare(b)).map(([code, entries]) => {
    const canonical = entries.find(d => d.source.endsWith('/SemanticErrors.cs')) ?? entries[0];
    for (const entry of entries) if (entry.severity !== canonical.severity)
      throw Error(code + ': different severities for the same code');
    return [code, { code, ...canonical, variants: entries }];
  }));
}

const headings = /^### (TK\d{4})[ \t]*$/gm;

function title(entry, lang) {
  const { severity, template, templates } = languages[lang];
  return severity[entry.severity] + ' · ' + (entry.variants.length > 1 ? templates : template) + ':';
}

/** Check that every descriptor has exactly one authored explanation and compare against all TK references. */
export function validateDiagnosticCoverage(markdown, catalog, topics = []) {
  const used = new Set();
  for (const [, code] of markdown.matchAll(headings)) {
    if (used.has(code)) throw Error('Duplicate explanation of diagnostic ' + code);
    if (!catalog.has(code)) throw Error('Explanation of a diagnostic that does not exist ' + code);
    used.add(code);
  }
  for (const code of catalog.keys()) if (!used.has(code)) throw Error('Missing explanation of diagnostic ' + code);
  for (const { id, diagnostics } of topics)
    for (const code of diagnostics)
      if (!used.has(code)) throw Error(id + ': missing diagnostic ' + code);
}

function links(code, topics) {
  return topics.filter(t => t.section !== 'diagnostika' && t.diagnostics.includes(code));
}
function codeSpan(value) {
  const ticks = '\x60'.repeat(Math.max(0, ...[...value.matchAll(/\x60+/g)].map(m => m[0].length)) + 1);
  return ticks + ' ' + value + ' ' + ticks;
}

/** Give the exported Markdown the same exact English templates as the HTML. */
export function enrichDiagnosticMarkdown(markdown, catalog, topics = [], lang = original) {
  return markdown.replace(headings, (line, code) => {
    const entry = catalog.get(code);
    if (!entry) throw Error('Unknown diagnostic code ' + code);
    const related = links(code, topics);
    return line + '\n\n**' + title(entry, lang) + '** ' + entry.variants.map(s => codeSpan(s.template)).join(' · ') +
      (related.length ? '\n\n' + languages[lang].related + ': ' + related.map(t => '[' + t.title + '](' + chapterPath(t.id, lang) + ')').join(', ') + '.' : '');
  });
}

/** Populate the stable TK headings without copying English text into the authored catalogue. */
export function diagnosticMessageNodes(entry, topics, lang = original) {
  const text = value => ({ type: 'text', value });
  const children = [{ type: 'strong', children: [text(title(entry, lang))] }, text(' ')];
  for (const [i, variant] of entry.variants.entries()) {
    if (i) children.push(text(' · '));
    children.push({ type: 'inlineCode', value: variant.template });
  }
  const paragraphs = [{ type: 'paragraph', children }];
  const related = links(entry.code, topics);
  if (related.length) {
    const relatedChildren = [text(languages[lang].related + ': ')];
    for (const [i, topic] of related.entries()) {
      if (i) relatedChildren.push(text(', '));
      relatedChildren.push({ type: 'link', url: chapterPath(topic.id, lang), children: [text(topic.title)] });
    }
    relatedChildren.push(text('.'));
    paragraphs.push({ type: 'paragraph', children: relatedChildren });
  }
  return paragraphs;
}

/** Keep hand-written references uniform; code samples and the catalogue's entry headings are not references. */
export function validateDiagnosticReferences(markdown, catalog, topic, catalogue = false, lang = original) {
  const lines = markdown.replace(/\r\n/g, '\n').split('\n');
  let i = lines[0] === '---' ? lines.indexOf('---', 1) + 1 : 0;
  let fence;
  const label = languages[lang].reference;
  const page = chapterPath('diagnostika-taktu', lang);
  const entry = String.raw`(${Object.values(label).join('|')}) \[(TK\d{4})\]\(((?:${page})?#tk\d{4})\)`;
  const group = new RegExp(String.raw`\(${entry}(?:; ${entry})*\)`, 'g');
  const mention = new RegExp(entry,'g');
  for (; i < lines.length; i++) {
    const line = lines[i];
    const marker = /^ {0,3}(\x60{3,}|~{3,})(.*)$/.exec(line);
    if (marker) {
      if (!fence) fence = marker[1];
      else if (marker[1][0] === fence[0] && marker[1].length >= fence.length && !marker[2].trim()) fence = undefined;
      continue;
    }
    if (fence || (catalogue && /^### TK\d{4}$/.test(line))) continue;
    const verified = line.replace(group, match => {
      for (const [, severity, code, target] of match.matchAll(mention)) {
        const expected = (catalogue ? '' : page) + '#' + code.toLowerCase();
        if (target !== expected || severity !== label[catalog.get(code)?.severity])
          throw Error(topic + ':' + (i + 1) + ': wrong severity or link target ' + code);
      }
      return '';
    });
    if (/\bTK\d{4}\b/.test(verified))
      throw Error(topic + ':' + (i + 1) + ': give the cause and a link in the form "(' + label.error + ' TKxxxx)" or "(' + label.warning + ' TKxxxx)"');
  }
}
