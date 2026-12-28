import assert from "node:assert/strict";
import * as fsPromises from "node:fs/promises";
import * as path from "node:path";
import { test } from "node:test";
import * as oniguruma from "vscode-oniguruma";
import * as textmate from "vscode-textmate";
import { read, repository } from "./helpers";

let engine: Promise<void> | undefined;
async function load(scope: string, file: string) {
  await (engine ??= fsPromises.readFile(require.resolve("vscode-oniguruma/release/onig.wasm")).then(wasm => oniguruma.loadWASM(wasm)));
  const registry = new textmate.Registry({
    onigLib: Promise.resolve({ createOnigScanner: sources => new oniguruma.OnigScanner(sources), createOnigString: text => new oniguruma.OnigString(text) }),
    loadGrammar: async name => name === scope ? textmate.parseRawGrammar(read(file), file) : null,
  });
  const grammar = (await registry.loadGrammar(scope))!;
  return { tokenizeLine: (line: string, state: textmate.StateStack | null = null) => grammar.tokenizeLine(line, state) };
}

test('real TextMate tokenization recognizes Takt keywords and preprocessor directives', async () => {
  const grammar = await load("source.takt", "syntaxes/takt.tmLanguage.json");
  const lines = grammar.tokenizeLine('program Main { PROGRAM = 0x2A; 500ms; }').tokens;
  const scopesAt = column => lines.find(t => t.startIndex <= column && column < t.endIndex).scopes;
  assert.ok(scopesAt(0).includes('storage.type.takt'));
  assert.ok(scopesAt(15).includes('variable.other.takt')); // uppercase PROGRAM is not a Takt keyword
  assert.ok(scopesAt(25).includes('constant.numeric.hex.takt'));
  assert.ok(scopesAt(31).includes('constant.numeric.time.takt'));
  const wordsAtScope = (source, scope) => grammar.tokenizeLine(source).tokens
    .filter(token => token.scopes.includes(scope)).map(token => source.slice(token.startIndex, token.endIndex));
  const declarations = 'using Plant.IO; namespace Plant { type Lamp {} }';
  assert.deepEqual(wordsAtScope(declarations, 'keyword.control.takt'), ['using', 'namespace']);
  assert.deepEqual(wordsAtScope(declarations, 'entity.name.namespace.takt'), ['Plant.IO', 'Plant']);
  assert.deepEqual(wordsAtScope(declarations, 'storage.type.takt'), ['type']);
  assert.deepEqual(wordsAtScope('true false TRUE False', 'constant.language.boolean.takt'), ['true', 'false']);
  assert.deepEqual(wordsAtScope('0x1 0X2', 'constant.numeric.hex.takt'), ['0x1', '0X2']);
  const inputBinding = 'Light stairs = { button = IO.lower || IO.upper };';
  assert.ok(wordsAtScope(inputBinding, 'keyword.operator.takt').includes('||'));
  assert.ok(wordsAtScope(inputBinding, 'variable.other.takt').includes('lower'));
  const literals = 'time = 2h30m + 1d; date = @2026-12-24; tod = @22:00; stamp = @2026-12-24T22:00;';
  assert.deepEqual(wordsAtScope(literals, 'constant.numeric.time.takt'), ['2h30m', '1d']);
  assert.deepEqual(wordsAtScope(literals, 'constant.language.date-time.takt'), ['@2026-12-24', '@22:00', '@2026-12-24T22:00']);
  assert.deepEqual(wordsAtScope('0b1010_0011; 0B11; 0b102;', 'constant.numeric.binary.takt'), ['0b1010_0011', '0B11']);
  assert.deepEqual(wordsAtScope('0o7_55; 0O11; 0o8;', 'constant.numeric.octal.takt'), ['0o7_55', '0O11']);
  assert.deepEqual(wordsAtScope('0xFF_FF; 1_000;', 'constant.numeric.hex.takt'), ['0xFF_FF']);
  assert.deepEqual(wordsAtScope('1_000;', 'constant.numeric.integer.takt'), ['1_000']);
  assert.deepEqual(wordsAtScope('1_000.0_25e-0_1;', 'constant.numeric.real.takt'), ['1_000.0_25e-0_1']);
  assert.deepEqual(wordsAtScope('1_000ms; 1h_2_000ms;', 'constant.numeric.time.takt'), ['1_000ms', '1h_2_000ms']);
  const processScope = 'entity.other.attribute-name.process.takt';
  const attributes = '[Cycle()] [Phase4] [Every204800ms] [Task] [WarmRestart] [ColdRestart] [EndCycle]';
  assert.equal(wordsAtScope(attributes, processScope).length, 7);
  const groupedAttributes = 'program P { [WarmRestart, ColdRestart] [Aggregate(any)] [Conditional]';
  assert.deepEqual(wordsAtScope(groupedAttributes, processScope), ['WarmRestart', 'ColdRestart']);
  assert.deepEqual(wordsAtScope(groupedAttributes, 'entity.other.attribute-name.takt'), ['Aggregate', 'Conditional']);
  const trailingAttributes = '[Aggregate(any,), ColdRestart, /* end of list */]';
  assert.deepEqual(wordsAtScope(trailingAttributes, 'constant.language.aggregate.takt'), ['any']);
  assert.deepEqual(wordsAtScope(trailingAttributes, processScope), ['ColdRestart']);
  assert.deepEqual(wordsAtScope(trailingAttributes, 'punctuation.separator.takt'), [',', ',', ',']);
  const attributeLine = grammar.tokenizeLine('[WarmRestart, // end of list');
  assert.ok(attributeLine.tokens.some(t => t.scopes.includes('punctuation.separator.takt')));
  assert.ok(attributeLine.tokens.some(t => t.scopes.includes('comment.line.double-slash.takt')));
  const afterAttributes = grammar.tokenizeLine('] void Restart() {}', attributeLine.ruleStack);
  assert.ok(afterAttributes.tokens.some(t => t.scopes.includes('entity.name.function.takt') && !t.scopes.includes('meta.attribute.takt')));
  assert.deepEqual(wordsAtScope('items [Task] = [1, 2];', processScope), []);
  assert.deepEqual(wordsAtScope('items [Task] = [1, 2];', 'constant.numeric.integer.takt'), ['1', '2']);
  assert.deepEqual(wordsAtScope('Tasks.Work.Enable();', 'support.class.tasks.takt'), ['Tasks']);
  assert.deepEqual(wordsAtScope('const int count = 3; readonly int value; typedef int Index;', 'storage.modifier.takt'),
    ['const', 'readonly', 'typedef']);
  assert.deepEqual(wordsAtScope('int level { get => value; set { value = 0; } }', 'keyword.control.accessor.takt'),
    ['get', 'set']);
  assert.deepEqual(wordsAtScope('on startup {} on cycleEnd {}', 'keyword.control.event.takt'),
    ['on', 'startup', 'on', 'cycleEnd']);
  const contextual = 'static assert(true); static if (true) {} switch (x) { case 1: nobreak; default: once {} } on rising(x) {} on every(1s) {}';
  const contextualWords = ['static', 'assert', 'static', 'if', 'switch', 'case', 'nobreak', 'default', 'once', 'on', 'rising', 'on', 'every'];
  for (const word of contextualWords) assert.ok(wordsAtScope(contextual, 'keyword.control.takt').includes(word)
    || wordsAtScope(contextual, 'keyword.control.event.takt').includes(word), word);
  assert.ok(!grammar.tokenizeLine('bool once; int switch; int case;').tokens.some(token =>
    token.scopes.includes('keyword.control.takt') && ['once', 'switch', 'case'].includes('bool once; int switch; int case;'.slice(token.startIndex, token.endIndex))));
  assert.deepEqual(wordsAtScope('do', 'keyword.control.takt'), ['do']);
  assert.deepEqual(wordsAtScope('do x++;', 'keyword.control.takt'), ['do']);
  assert.deepEqual(wordsAtScope('do {} while (x)', 'keyword.control.takt'), ['do', 'while']);
  assert.deepEqual(wordsAtScope('Do doWork undo', 'keyword.control.takt'), []);
  const reactive = 'lamp = repeat(blink(1s), 3) triggered rising(a) until b; bool until; pulse = 1;';
  const scoped = scope => grammar.tokenizeLine(reactive).tokens
    .filter(t => t.scopes.includes(scope)).map(t => reactive.slice(t.startIndex, t.endIndex));
  assert.deepEqual(scoped('support.function.reactive.takt'), ['repeat', 'blink']);
  assert.deepEqual(scoped('keyword.control.reactive.takt'), ['triggered', 'until']);
  const sequence = 'signal w = hold(a, 1s) then delay(1s) then blink(1s); int signal; bool hold;';
  const scopedIn = scope => grammar.tokenizeLine(sequence).tokens
    .filter(t => t.scopes.includes(scope)).map(t => sequence.slice(t.startIndex, t.endIndex));
  assert.deepEqual(scopedIn('support.function.reactive.takt'), ['hold', 'delay', 'blink']);
  assert.deepEqual(scopedIn('keyword.control.reactive.takt'), ['then', 'then']);
  assert.deepEqual(scopedIn('storage.type.signal.takt'), ['signal']);
  const first = grammar.tokenizeLine('/* comment');
  const continuation = grammar.tokenizeLine('program ignored */ int Count;', first.ruleStack);
  assert.ok(continuation.tokens[0].scopes.includes('comment.block.takt'));
  assert.ok(continuation.tokens.some(t => t.scopes.includes('storage.type.builtin.takt')));
  assert.ok(grammar.tokenizeLine('1.5ms').tokens.some(t => t.scopes.includes('constant.numeric.time.takt')));

  const hasScope = (tokens, scope) => tokens.some(token => token.scopes.includes(scope));
  const directiveScope = 'keyword.control.directive.takt';
  for (const directive of ['if', 'elif', 'else', 'endif', 'define', 'undef', 'error', 'warning', 'region', 'endregion']) {
    assert.ok(hasScope(grammar.tokenizeLine(` \t# ${directive}`).tokens, directiveScope), directive);
  }
  const condition = grammar.tokenizeLine('#if DEBUG && !false // note').tokens;
  for (const scope of ['punctuation.definition.directive.takt', 'constant.other.preprocessor.takt',
    'keyword.operator.logical.takt', 'constant.language.boolean.takt', 'comment.line.double-slash.takt']) {
    assert.ok(hasScope(condition, scope), scope);
  }
  for (const line of ['#IF DEBUG', '#ifdef DEBUG', 'name #if DEBUG', '// #if DEBUG']) {
    assert.ok(!hasScope(grammar.tokenizeLine(line).tokens, directiveScope), line);
  }
  const template = grammar.tokenizeLine('s = $"a {n:D2} {{x}}"; int after;').tokens;
  for (const scope of ['string.quoted.double.interpolated.takt', 'meta.interpolation.takt', 'constant.other.format.takt',
    'constant.character.escape.takt']) assert.ok(hasScope(template, scope), scope);
  assert.ok(!template.at(-1).scopes.some(scope => scope.startsWith('string')));
  const escapedTemplateSource = 's = $"quote \\" newline \\n";';
  assert.deepEqual(wordsAtScope(escapedTemplateSource, 'constant.character.escape.takt'), ['\\"', '\\n']);
  const clock = grammar.tokenizeLine('if (elapsed(start) > 1s) start = Cycle.Now;').tokens;
  assert.ok(hasScope(clock, 'support.class.cycle.takt') && hasScope(clock, 'support.function.cycle.takt'));
  assert.ok(!hasScope(grammar.tokenizeLine('int Cycle = pump.elapsed(1);').tokens, 'support.class.cycle.takt'));
  const json = grammar.tokenizeLine('json $$"""{"a":{{n}}}"""; int after;').tokens;
  assert.ok(hasScope(json, 'storage.modifier.takt') && hasScope(json, 'meta.interpolation.takt'));
  assert.ok(!json.at(-1).scopes.some(scope => scope.startsWith('string')));
  const raw = grammar.tokenizeLine('"""text');
  const rawContinuation = grammar.tokenizeLine('#if DEBUG', raw.ruleStack).tokens;
  assert.ok(hasScope(rawContinuation, 'string.quoted.triple.takt'));
  assert.ok(!hasScope(rawContinuation, directiveScope));
  assert.ok(!hasScope(grammar.tokenizeLine('#define DEBUG', first.ruleStack).tokens, directiveScope));

  // Fixed word tokens come from the compiler lexer, including true and false.
  const lexer = await fsPromises.readFile(path.join(repository, "TaktCompiler", "Takt.g4"), 'utf8');
  const words = [...lexer.matchAll(/^[A-Z][A-Z_]*: '([a-z]+)';$/gm)].map(match => match[1]);
  assert.ok(words.includes('program'), 'compiler keyword rules found');
  for (const word of words) {
    const [token] = grammar.tokenizeLine(word).tokens;
    assert.ok(token.scopes.some(scope => /^(keyword\.control|storage\.type\.builtin|constant\.language\.boolean)\.takt$/.test(scope)), word);
  }
});

test('editor configuration matches language delimiters and folding', () => {
  const c = JSON.parse(read('syntaxes/takt.language.json'));
  assert.deepEqual(c.comments, { lineComment: '//', blockComment: ['/*', '*/'] });
  assert.deepEqual(c.brackets, [['{', '}'], ['[', ']'], ['(', ')']]);
  assert.ok(c.indentationRules.increaseIndentPattern.includes('\\{'));
  assert.ok(c.indentationRules.decreaseIndentPattern.includes('\\s'));
  for (const [marker, directive] of [['start', 'region'], ['end', 'endregion']]) {
    const pattern = new RegExp(c.folding.markers[marker]);
    for (const line of [`#${directive}`, ` \t# ${directive} title`, `// #${directive}`, `//${directive}`]) {
      assert.match(line, pattern);
    }
    for (const line of [`code #${directive}`, `#${directive}_other`, `#${directive.toUpperCase()}`]) {
      assert.doesNotMatch(line, pattern);
    }
  }
});

test('fixture exercises declarations, comments, literals and operators', () => {
  const f = read('test/fixtures/lexical.takt');
  for (const text of ['program Main', 'type TimerState', '0x2A', '1.5e-2', '500ms', '"A\\nB"', '@2026-11-25', '@06:15:00.25', '@2026-11-25T06:15', '//', '/*']) assert.ok(f.includes(text), text);
});

test("TextMate tokenizes IEC irrespective of case and recognizes Mosaic directives", async () => {
  const grammar = await load("source.mosaic-st", "syntaxes/mosaic-st.tmLanguage.json");
  const has = (line: string, token: string, scope: string) => {
    const match = grammar.tokenizeLine(line).tokens.find(t => line.slice(t.startIndex, t.endIndex) === token);
    assert.ok(match?.scopes.includes(`${scope}.mosaic-st`), `${token}: ${match?.scopes}`);
  };
  has("program Main", "program", "storage.type.declaration");
  has("program Main", "Main", "entity.name.function");
  has("  iF ready THEN", "iF", "keyword.control");
  has("  Start := t#500ms+t#1s;", "t#500ms", "constant.numeric.temporal");
  has("  {$IFnDeF USE_BACKUP}", "IFnDeF", "keyword.control.directive");
  has("  {$END}", "END", "keyword.control.directive");
  has("  {$END_IF}", "END_IF", "keyword.control.directive");
  has("  {PUBLIC}", "PUBLIC", "keyword.control.directive");
  has("  // IF FALSE", "// IF FALSE", "comment.line.double-slash");
  const config = JSON.parse(read("syntaxes/mosaic-st.language.json"));
  assert.ok(new RegExp(config.indentationRules.increaseIndentPattern).test("if X then"));
  assert.ok(new RegExp(config.indentationRules.decreaseIndentPattern).test("end_if;"));
});

test("xPRO: directives, processes, labels, instructions and comments", async () => {
  const grammar = await load("source.mosaic-xpro", "syntaxes/mosaic-xpro.tmLanguage.json");
  const has = (line: string, token: string, scope: string) => {
    const match = grammar.tokenizeLine(line).tokens.find(item => line.slice(item.startIndex, item.endIndex) === token);
    assert.ok(match?.scopes.includes(`${scope}.mosaic-xpro`), `${token}: ${match?.scopes}`);
  };
  has("#reg bool G_lamp", "#reg", "keyword.control.directive");
  has("#pou P_Main", "P_Main", "entity.name.type");
  has("P     61", "61", "constant.numeric.process");
  has("M_Main_Takt:", "M_Main_Takt", "entity.name.function.label");
  has(" LD   dint 1 ; one", "LD", "support.function.instruction");
  has(" LD   dint 1 ; one", "dint", "storage.type.builtin");
  has(" LD   dint 1 ; one", "; one", "comment.line.semicolon");
  has(" CAL  M_Main", "CAL", "keyword.control.flow");
});
