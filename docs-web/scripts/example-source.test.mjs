import { test } from 'node:test';
import { readFileSync } from 'node:fs';
import assert from 'node:assert/strict';
import { resolve } from 'node:path';
import { fileURLToPath } from 'node:url';
import { hasCompilerError, parseExampleSource, selectExampleRegion, expandExampleFences } from './example-source.mjs';

test('negative examples require the actual error code, not a path, warning or message', () => {
  const output = 'TK0003.takt(1,37): error TK2004: expected TK0003\r\n' +
    'sample.takt(2,1): warning TK0003: ignored\r\n';
  assert.equal(hasCompilerError(output, 'TK0003'), false);
  assert.equal(hasCompilerError(output, 'TK2004'), true);
  assert.equal(hasCompilerError(output + 'sample.takt(3,10): error TK0003: invalid digit', 'TK0003'), true);
});

test('source and region metadata, independent of order', () => {
  assert.deepEqual(parseExampleSource('region=room source=TaktCompiler/example.takt title="x"'), {
    path:'TaktCompiler/example.takt', region:'room', remainingMeta:'title="x"',
  });
  assert.equal(parseExampleSource('verify=body'), null);
  assert.throws(() => parseExampleSource('region=room'));
  assert.throws(() => parseExampleSource('source=x region=../x'));
});
test('complete source and named Takt/ST regions', () => {
  assert.equal(selectExampleRegion('a\r\n// #region x\r\n  b\r\n// #endregion x\r\nc', 'x'), '  b');
  assert.equal(selectExampleRegion('(* #region x *)\nST;\n(* #endregion x *)\n', 'x'), 'ST;');
  assert.equal(selectExampleRegion('a\n'), 'a');
});
test('missing, duplicate, reversed or empty region is an error', () => {
  for (const text of ['a','// #region x\n// #endregion x',
    '// #endregion x\na\n// #region x', '// #region x\na\n// #region x\nb\n// #endregion x']) {
    assert.throws(() => selectExampleRegion(text,'x'));
  }
});


test('public Markdown expands both fence styles and preserves literal code', () => {
  const read = () => 'a\n// #region room\ncode;\n// #endregion room\nb\n';
  const raw = '~~~takt source=example.takt region=room\r\n~~~\r\n\r\n```takt source=example.takt\n```\n\n```text\nsource=literal\n```\n';
  const out = expandExampleFences(raw, read);
  assert.match(out, /~~~takt\ncode;\n~~~/);
  assert.match(out, /```takt\na\n\/\/ #region room\ncode;/);
  assert.match(out, /```text\nsource=literal\n```/);
});
test('all source fences in the house chapter resolve to nonempty canonical code', () => {
  const root = new URL('../', import.meta.url);
  const chapter = readFileSync(new URL('src/content/docs/praxe/rizeni-osvetleni-domu.md', root), 'utf8');
  const repo = process.env.TAKT_REPO_ROOT || fileURLToPath(new URL('../', root));
  let blocks = 0;
  const result = expandExampleFences(chapter, path => {
    assert.ok(/^(?:TaktCompiler|examples)\//.test(path) && !path.split('/').includes('..'));
    blocks++;
    return readFileSync(resolve(repo, path), 'utf8');
  });
  assert.equal(blocks, 10);
  assert.doesNotMatch(result, /^(?:```|~~~)\w+[^\n]*\bsource=/m);
  assert.match(result, /type Room : ILight/);
  assert.match(result, /program House/);
  assert.match(result, /FUNCTION_BLOCK fbTimedLight/);
});
