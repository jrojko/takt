import { copyFileSync, existsSync, mkdirSync, readdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { execFileSync } from 'node:child_process';
import { pathToFileURL } from 'node:url';
import { resolve, sep } from 'node:path';
import { visit } from 'unist-util-visit';
import { unified } from 'unified';
import remarkParse from 'remark-parse';
import { compiler, docs, repo, repositoryFile, sections, site, topics, topicsIn } from './project.mjs';
import { expandExampleFences } from './example-source.mjs';
import { makeDiagram } from './railroad.mjs';
import { enrichDiagnosticMarkdown, loadDiagnosticCatalog, validateDiagnosticCoverage, validateDiagnosticReferences } from './diagnostic-catalog.mjs';
import { webPath, agentPath, chapterPath } from './deployment.mjs';
import { languages, original } from './languages.mjs';
import { orderedTopics } from './navigation.mjs';
import { localizeDiagram, localizeSource } from './shared-texts.mjs';

// The package is generated from source, never from a previous IIS/public build.
const offline = process.argv[2] === '--offline';
if (offline && !process.argv[3]) throw Error('The output folder of the offline handbook is missing.');
// An offline manual has one language: --offline <folder> [en|cs].
const offlineLanguage = process.argv[4] ?? original;
if (!Object.hasOwn(languages, offlineLanguage)) throw Error('Unknown language of the handbook: ' + offlineLanguage);
const generated = offline ? pathToFileURL(resolve(process.argv[3]) + sep) : new URL('public/generated/', site);
if (offline) mkdirSync(generated); // fail on an existing path; never clean a caller-supplied path
else rmSync(generated, { recursive: true, force: true });
for (const name of ['examples/', 'grammar/']) mkdirSync(new URL(name, generated), { recursive: true });
const ids = new Set(topics.map(t => t.id));
if (ids.size !== topics.length) throw Error('Duplicate stable identifier.');

const ebnf = readFileSync(new URL('Takt.ebnf', compiler), 'utf8');
const desc = loadDiagnosticCatalog(compiler);
const diagTopic = topics.find(t => t.id === 'diagnostika-taktu');
if (!diagTopic) throw Error('The catalog of diagnostics is missing.');
function git(...args) {
  if (!existsSync(new URL('.git', repo))) return null; // unpacked sources
  try {
    return execFileSync('git', args, {
      cwd: repo, windowsHide: true, encoding: 'utf8', stdio: ['ignore', 'pipe', 'pipe'],
    }).trim();
  } catch {
    console.warn('The state of the sources cannot be determined, its value in the index will be null.');
    return null;
  }
}
const revision = git('rev-parse', '--verify', 'HEAD');
const status = git('--no-optional-locks', 'status', '--porcelain', '--untracked-files=normal');
const workingTreeDirty = status === null ? null : status.length > 0;
let offlineLinks;

/** Chapters, diagrams and indexes of one language. */
function prepareLanguage(lang) {
  const { prefix, index: title, contents: contentsTitle, related: relatedTitle, introduction, sections: sectionTitles } = languages[lang];
  const own = offline ? generated : new URL(prefix, generated);
  for (const name of ['syntax/', 'markdown/']) mkdirSync(new URL(name, own), { recursive: true });
  const chapters = topicsIn(lang);
  const catalogue = chapters.find(t => t.id === diagTopic.id);
  validateDiagnosticCoverage(readFileSync(new URL(catalogue.path, docs), 'utf8'), desc, chapters);
  const intro = readFileSync(new URL(prefix + 'index.md', docs), 'utf8');
  validateDiagnosticReferences(intro, desc, prefix + 'uvod', false, lang);
  const topicPath = id => offline ? 'markdown/' + id + '.md' : webPath(chapterPath(id, lang));
  const markdownPath = id => offline ? topicPath(id) : webPath(agentPath(id, lang));
  const index = chapters.map(t => ({ ...t, url: topicPath(t.id), markdown: markdownPath(t.id) }));
  const links = new Set();
  function chapterLink(path) {
    if (!offline) return webPath(path);
    const [base, anchor] = path.split('#');
    const assets = prefix && base.startsWith('/generated/' + prefix) ? '/generated/' + prefix : '/generated/';
    const target = base === chapterPath('', lang) ? 'uvod.md'
      : base.startsWith(assets) ? '../' + base.slice(assets.length)
      : base.startsWith('/diagrams/') ? '..' + base
      : base.slice(1 + prefix.length).replace(/\/$/, '') + '.md';
    links.add(target);
    return target + (anchor ? '#' + anchor : '');
  }
  function exposeMarkdown(id, raw) {
    const withExamples = expandExampleFences(raw, path => readFileSync(repositoryFile(path), 'utf8'),
      (code, path) => localizeSource(code, lang, path));
    // Do not change example code: rebase Markdown links outside fenced code only.
    const chunks = withExamples.split(/(^ {0,3}(?:`{3,}|~{3,})[^\n]*$)/m);
    const expanded = chunks.map((chunk, i) => i % 4 === 0
      ? chunk.replace(/(\]\()(\/(?!\/)[^\s)]+)/g, (_, open, path) => open + chapterLink(path))
      : chunk).join('');
    if (offline) {
      const topic = index.find(item => item.id === id);
      const heading = '# ' + (topic?.title ?? 'Takt');
      const body = expanded.replace(/^---\r?\n[\s\S]+?\r?\n---\r?\n/, '').trimStart();
      const related = [...new Set([...(topic?.implementation ?? []), ...(topic?.related ?? [])])];
      const references = related.map(key => '[' + index.find(item => item.id === key).title + '](' + key + '.md)');
      const footer = references.length ? '\n\n**' + relatedTitle + ':** ' + references.join(' · ') : '';
      writeFileSync(new URL(markdownPath(id), own), heading + '\n\n[' + contentsTitle + '](../README.md)\n\n' + body + footer + '\n');
    } else {
      for (const ext of ['md', 'txt']) writeFileSync(new URL('markdown/' + id + '.' + ext, own), expanded);
    }
  }
  const diagramTitles = new Map();
  for (const t of index) {
    // A chapter may add reader-oriented productions without changing the compiler grammar.
    const readerRules = new URL('syntax/' + t.id + '.ebnf', site);
    const diagramGrammar = existsSync(readerRules) ? ebnf + '\n' + readFileSync(readerRules, 'utf8') : ebnf;
    for (const id of [...t.related, ...t.implementation]) if (!ids.has(id)) throw Error(t.id + ': nenalezen odkaz ' + id);
    for (const name of t.grammars) if (!new RegExp('^' + name + '\\s*=', 'm').test(diagramGrammar)) throw Error(t.id + ': unknown rule ' + name);
    const source = readFileSync(new URL(t.path, docs), 'utf8');
    validateDiagnosticReferences(source, desc, prefix + t.id, t.id === diagTopic.id, lang);
    const tree = unified().use(remarkParse).parse(source);
    visit(tree, 'image', ({ url, title }) => {
      const folder = '/generated/' + prefix + 'syntax/';
      const asset = url.startsWith(folder) ? /^([^/]+)\.svg$/.exec(url.slice(folder.length))?.[1] : undefined;
      const rule = asset && decodeURIComponent(asset);
      if (rule && !/^[\p{L}][\p{L}\p{N}_]*$/u.test(rule)) throw Error(t.id + ': invalid name of a rule: ' + rule);
      if (!rule) return;
      if (!t.grammars.includes(rule)) throw Error(t.id + ': missing grammar metadata: ' + rule);
      const previousTitle = diagramTitles.get(rule);
      if (previousTitle && !title) return;
      if (previousTitle && previousTitle !== title) throw Error(t.id + ': different titles of the diagram ' + rule);
      if (title) diagramTitles.set(rule, title);
      writeFileSync(new URL('syntax/' + rule + '.svg', own), makeDiagram(diagramGrammar, rule, title));
    });
    exposeMarkdown(t.id, t.id === diagTopic.id ? enrichDiagnosticMarkdown(source, desc, chapters, lang) : source);
  }
  exposeMarkdown('uvod', intro);
  // The English site serves the drawings directly from public/diagrams/.
  if (offline || lang !== original) {
    mkdirSync(new URL('diagrams/', own), { recursive: true });
    const drawings = new URL('public/diagrams/', site);
    for (const name of readdirSync(drawings).filter(f => f.endsWith('.svg')))
      writeFileSync(new URL('diagrams/' + name, own), localizeDiagram(readFileSync(new URL(name, drawings), 'utf8'), lang, name));
  }
  writeFileSync(new URL('diagnostiky.json', own), JSON.stringify([...desc.keys()].sort().map(code => ({
    ...desc.get(code), documentation: topicPath('diagnostika-taktu') + '#' + code.toLowerCase(),
    topics: index.filter(t => t.diagnostics.includes(code) && t.section !== 'diagnostika').map(t => t.id),
  })), null, 2) + '\n');
  writeFileSync(new URL('temata.json', own), JSON.stringify({
    version: 1, title, language: lang, revision, workingTreeDirty, introduction: markdownPath('uvod'), topics: index,
  }, null, 2) + '\n');

  if (offline) {
    const contents = ['# ' + title, '', '[' + introduction + '](markdown/uvod.md)'];
    for (const [section, name] of Object.entries(sectionTitles)) {
      contents.push('', '## ' + name, '');
      for (const { id } of orderedTopics.filter(t => t.section === section && !t.hidden)) {
        const item = index.find(t => t.id === id);
        contents.push('- [' + item.title + '](' + markdownPath(item.id) + ')');
      }
    }
    writeFileSync(new URL('README.md', own), contents.join('\n') + '\n');
    offlineLinks = links;
  }
}
for (const lang of offline ? [offlineLanguage] : Object.keys(languages)) prepareLanguage(lang);

// Sources, projects and grammars are shared by all languages.
for (const p of ['Toggle.takt', 'Toggle.taktproj']) {
  copyFileSync(new URL('examples/01-toggle/' + p, repo), new URL('examples/' + p, generated));
  copyFileSync(new URL('examples/01-toggle/' + p, repo), new URL('examples/' + p + '.txt', generated));
}
for (const p of ['FirstCycle.takt', 'FirstCycle.taktproj']) {
  copyFileSync(new URL('examples/handbook/' + p, repo), new URL('examples/' + p, generated));
  copyFileSync(new URL('examples/handbook/' + p, repo), new URL('examples/' + p + '.txt', generated));
}
// IIS also serves these source downloads with the known .txt suffix.
const webExample = new URL('examples/web-and-ha/', generated);
mkdirSync(new URL('web/pages/', webExample), { recursive: true });
for (const p of ['FirstCycle.takt', 'FirstCycle.taktproj', 'web/site.json', 'web/pages/lamp.json']) {
  copyFileSync(new URL('examples/handbook/web-and-ha/' + p, repo), new URL(p + '.txt', webExample));
}
const houseExamples = new URL('examples/house-lighting/', generated);
mkdirSync(houseExamples, { recursive: true });
for (const p of ['HouseLighting.takt', 'HouseLighting.taktproj', 'HouseLighting.st',
  'FakeIO.st', 'TimedSequence.takt', 'TimedSequence.st', 'IO.csv', 'README.md']) {
  copyFileSync(new URL('examples/handbook/house-lighting/' + p, repo), new URL(p + '.txt', houseExamples));
}
for (const p of ['Takt.ebnf', 'Takt.g4']) {
  copyFileSync(new URL(p, compiler), new URL('grammar/' + p + '.txt', generated));
}
if (offline) {
  for (const target of offlineLinks) {
    if (!existsSync(new URL('markdown/' + target, generated))) throw Error('Missing offline target: ' + target);
  }
  console.log('Offline handbook: ' + topics.length + ' topics, language ' + offlineLanguage + ', ' + offlineLinks.size + ' link targets.');
}
