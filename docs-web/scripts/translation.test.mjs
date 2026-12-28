import { test } from 'node:test';
import assert from 'node:assert/strict';
import { codeOnly, compareChapters, fingerprint, outline } from './translation.mjs';
import { localizeDiagram, localizeSource } from './shared-texts.mjs';
import { languageOf } from './languages.mjs';

const chapter = (body, extra = '') => '---\ntitle: T\ndescription: D\n' + extra + '---\n\n' + body;
const resolve = (lang, url) => lang ? url.replace(/^\/cs/, '') : url;
const compare = (en, cs) => compareChapters('x', outline(chapter(en)), outline(chapter(cs)), 'cs', resolve);

test('the fingerprint follows the text, not navigation metadata or line endings', () => {
  const text = chapter('Věta.\n');
  assert.equal(fingerprint(text), fingerprint(chapter('Věta.\n', 'related: [a]\n')));
  assert.equal(fingerprint(text), fingerprint('\uFEFF' + text.replaceAll('\n', '\r\n')));
  assert.notEqual(fingerprint(text), fingerprint(chapter('Jiná věta.\n')));
  assert.notEqual(fingerprint(text), fingerprint(text.replace('title: T', 'title: U')));
});

test('only comments may differ in code', () => {
  assert.equal(codeOnly('int a = 1; // jedna\n'), codeOnly('int a = 1; // one\n'));
  assert.notEqual(codeOnly('string s = "// jedna";'), codeOnly('string s = "// one";'));
  assert.deepEqual(compare('```takt\na = 1; // x\n```', '```takt\na = 1; // y\n```'), []);
  assert.match(compare('```takt\na = 1;\n```', '```takt\na = 2;\n```')[0], /code block 1 differs/);
});

test('missing headings, table rows and links are reported', () => {
  assert.match(compare('## A\n\n## B', '## A')[0], /headings differ/);
  assert.match(compare('| a |\n| - |\n| 1 |', '| a |\n| - |')[0], /tables differ/);
  assert.deepEqual(compare('[a](/x/)', '[a](/cs/x/)'), []);
  assert.deepEqual(compare('[a](/x/)', 'a'), ['x (cs): missing in links: /x/']);
});

test('an anchor in front of a heading belongs to that heading', () => {
  const { anchors } = outline(chapter('## První\n\n<span id="starší"></span>\n\n## Druhý `kód`\n'));
  assert.equal(anchors.get('starší'), 1);
  assert.equal(anchors.get('druhý-kód'), 1);
});

test('shared sources and drawings: translated texts, unchanged code, no silent gap', () => {
  assert.equal(localizeSource('bool a; // rising edge', 'cs'), 'bool a; // náběžná hrana');
  assert.equal(localizeSource('s = "// rising edge";', 'cs'), 's = "// rising edge";');
  assert.equal(localizeSource('// unknown', 'en'), '// unknown');
  assert.throws(() => localizeSource('// unknown', 'cs'), /without a translation/);
  assert.equal(localizeDiagram('<title>dark</title>\n<style>text{fill:red}</style>', 'cs'), '<title>tma</title>\n<style>text{fill:red}</style>');
  assert.equal(localizeDiagram('<text>dark</text>', 'cs'), '<text>tma</text>');
  assert.throws(() => localizeDiagram('<text>unknown</text>', 'cs'), /without a translation/);
});

test('language of a chapter from its path', () => {
  assert.equal(languageOf('W:\\repo\\src\\content\\docs\\cs\\praxe\\a.md'), 'cs');
  assert.equal(languageOf('/repo/src/content/docs/praxe/a.md'), 'en');
});
