import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { existsSync } from "node:fs";
import { test } from "node:test";
import { compiler } from "./helpers";
import * as exportAttributes from "../../src/takt/exportAttributes";
import { exportCompletions, memberForCall } from "../../src/takt/languageFeatures";
import { enclosingCall, memberOffset, scopeOffset } from "../../src/takt/text";
import { parseTaktLine } from "../../src/takt/messages";

test("a line of the compiler becomes a message with zero-based positions", () => {
  assert.deepEqual(parseTaktLine("C:\\a (b)\\Main.takt(3,29): error TK1002: x: y"),
    { file: "C:\\a (b)\\Main.takt", line: 2, character: 28, severity: "error", code: "TK1002", message: "x: y", source: "Takt" });
  assert.equal(parseTaktLine("Takt: 1 error"), undefined);
});

test('member helpers locate the dot and the enclosing built-in call', () => {
  assert.equal(memberOffset('n = text.Len', 12), 9);
  assert.equal(memberOffset('n = text.', 9), 9);
  assert.equal(memberOffset('n = 1', 5), undefined);
  assert.equal(scopeOffset('counter', 7), 0);
  assert.equal(scopeOffset('call(counter', 12), 5);
  assert.equal(scopeOffset('"quoted"', 8), 8);
  const qualified = 'x.Len(';
  assert.equal(memberOffset(qualified, 2), 2);
  const call = { name: 'Run', nameOffset: 4 };
  const local = { name: 'Run', kind: 'method' };
  assert.equal(memberForCall(<any>{ symbols: [{ start: 4, end: 7, member: local }], members: [] }, <any>call, 'x.takt'), local);
  assert.equal(memberForCall(<any>{ members: [{ name: 'run', kind: 'function', iec: true }] }, <any>call, 'x.takt').name, 'run');
  assert.equal(memberForCall(<any>{ members: [{ name: 'run', kind: 'function' }] }, <any>call, 'x.takt'), undefined);
  const nested = 's.Substring(i, Max(1, 2), ';
  assert.deepEqual({ ...enclosingCall(nested, nested.length) }, { name: 'Substring', nameOffset: 2, argument: 2 });
  const quoted = 's.Replace(0, "a,(".Length, ';
  assert.equal(enclosingCall(quoted, quoted.length).argument, 2);
  assert.deepEqual({ ...enclosingCall('Free(1, ', 8) }, { name: 'Free', nameOffset: 0, argument: 1 });
  assert.deepEqual({ ...enclosingCall('Free(enabled: true, value: ', 27) },
    { name: 'Free', nameOffset: 0, argument: 1, argumentName: 'value' });
  const trailing = 'Free(enabled: true, value: 1, // ),\n /* ignored */ )';
  assert.deepEqual({ ...enclosingCall(trailing, trailing.indexOf('//')) },
    { name: 'Free', nameOffset: 0, argument: 1, argumentName: 'value' });
  assert.equal(enclosingCall('Free(1, "x")', 8).argument, 1);
  assert.equal(enclosingCall('Free(1, "x",)', 12).argument, 1);
});

const exportCatalog: any = {
  attributes: [
    { name: 'Device', target: 'type', documentation: 'Device profile.', positional: 'Profile name.', arguments: [
      { name: 'Strategy', documentation: 'Storage strategy.', values: ['full', 'split'] }, { name: 'Segment', documentation: 'Segment.', values: [] }] },
    { name: 'Status', target: 'property', documentation: 'Read property.', positional: 'Property.', arguments: [
      { name: 'Min', documentation: 'Lowest.', values: [] }, { name: 'Segment', documentation: 'Segment.', values: [] }] },
    { name: 'Control', target: 'property', documentation: 'Write property.', positional: 'Property.', arguments: [] },
    { name: 'Command', target: 'method', documentation: 'Command.', positional: 'Command.', arguments: [] },
    { name: 'Web', target: 'instance', documentation: 'Web.', positional: null, arguments: [
      { name: 'Name', documentation: 'Shown name.', values: [] }, { name: 'Id', documentation: 'Web id.', values: [] },
      { name: 'Segment', documentation: 'Segment.', values: [] }] },
    { name: 'HaCover', target: 'instance', documentation: 'Cover.', positional: null, arguments: [
      { name: 'Name', documentation: 'Name.', values: [] }, { name: 'Id', documentation: 'Id.', values: [] }] },
  ],
  profiles: [
    { name: 'cover', haPlatform: 'cover', haAttribute: 'HaCover',
      properties: [{ name: 'position', value: 'number', required: true, status: true, control: true }, { name: 'tilt', value: 'number', required: false, status: true, control: true }],
      commands: [{ name: 'open', required: false, parameters: [] }, { name: 'set_position', required: false, parameters: [
        { name: 'position', value: 'number', required: true }, { name: 'tilt', value: 'number', required: false }] }] },
    { name: 'light', haPlatform: 'light', haAttribute: 'HaLight',
      properties: [{ name: 'on', value: 'bool', required: true, status: false, control: true }, { name: 'brightness', value: 'integer', required: false, status: false, control: true }],
      commands: [] },
  ],
  segments: [{ name: 'fast', period: 100 }, { name: 'slow', period: 1000 }],
};

const loadExportAttributes = (): any => exportAttributes;

test('export attribute context distinguishes names, arguments and string values', () => {
  const { exportContext } = loadExportAttributes();
  const at = text => {
    const context = exportContext(text, text.length);
    return context && context.written ? { ...context, written: Array.from(context.written) } : context;
  };
  assert.deepEqual({ ...at('[Dev') }, { kind: 'attribute', prefix: 'Dev' });
  assert.deepEqual({ ...at('    [') }, { kind: 'attribute', prefix: '' });
  assert.deepEqual({ ...at('[Web(Name = "A"), Ha') }, { kind: 'attribute', prefix: 'Ha' });
  assert.deepEqual({ ...at('[Web(Name = "A"),\n HaCover(Na') }, { kind: 'argument', attribute: 'HaCover', prefix: 'Na', written: [] });
  assert.deepEqual(Array.from(at('[Web(Name = "a,b", ').written), ['Name']);
  assert.deepEqual({ ...at('[Web, // trailing separator\n ') }, { kind: 'attribute', prefix: '' });
  assert.deepEqual({ ...at('[Web(Name = "a,b", /* , Segment = "ignored" */\n ') },
    { kind: 'argument', attribute: 'Web', prefix: '', written: ['Name'] });
  assert.equal(at('[Web(Name = "a,b",), // trailing separator\n ]'), undefined);
  assert.deepEqual({ ...at('[Device("co') }, { kind: 'value', attribute: 'Device', argument: null, prefix: 'co', start: 9 });
  assert.equal(at('[Device("light", Strategy = "sp').argument, 'Strategy');
  assert.equal(at('[Web(Segment = "').prefix, '');
  // not an attribute list: index, array literal, comment, statement
  assert.equal(at('x = items['), undefined);
  assert.equal(at('int[] a = [1, '), undefined);
  assert.equal(at('// [Device("'), undefined);
  assert.equal(at('[Device("light")] type T { bool On { get => x; } } y = f('), undefined);
  assert.equal(at('[Device("light")] type T { int x; void M() { call("'), undefined);
  // a value position that is neither positional nor named
  assert.equal(at('[Status("on", "'), undefined);
});

test('export attribute values come from the profiles and segments of the catalog', () => {
  const { valueCandidates, attributeSnippet, argumentSnippet } = loadExportAttributes();
  const values = text => Array.from(valueCandidates(loadExportAttributes().exportContext(text, text.length), exportCatalog, text, text.length), (item: any) => item.label);
  assert.deepEqual(values('[Device("'), ['cover', 'light']);
  const cover = '[Device("cover")]\ntype Blind\n{\n    short pos;\n';
  assert.deepEqual(values(cover + '    [Status("'), ['position', 'tilt']);
  assert.deepEqual(values(cover + '    [Command("'), ['open', 'set_position']);
  const light = '[Device("light")]\ntype Lamp\n{\n';
  assert.deepEqual(values(light + '    [Control("'), ['on', 'brightness']);
  assert.deepEqual(values(light + '    [Status("'), []); // the light properties are write properties only
  assert.deepEqual(values('type T {\n    [Command("'), ['open', 'set_position']); // no [Device] before: every profile
  assert.deepEqual(values('[Web(Segment = "'), ['fast', 'slow']);
  assert.deepEqual(values('[Device("light", Strategy = "'), ['full', 'split']);
  assert.deepEqual(values('[Web(Name = "'), []);
  assert.equal(attributeSnippet(exportCatalog.attributes[0]), 'Device("$1")');
  assert.equal(attributeSnippet(exportCatalog.attributes[5]), 'HaCover(Name = "$1", Id = "$2")');
  assert.equal(attributeSnippet(exportCatalog.attributes[4]), 'Web');
  assert.equal(argumentSnippet({ name: 'Min' }), 'Min = $1');
  assert.equal(argumentSnippet({ name: 'Name' }), 'Name = "$1"');
});

test('export hover explains attributes, arguments, profiles and properties', () => {
  const { exportHover } = loadExportAttributes();
  const hover = (text, word) => {
    const start = text.lastIndexOf(word);
    return exportHover(text, start + 1, word, start, exportCatalog);
  };
  assert.match(hover('[Device("cover")]', 'Device'), /^\[Device\] · type[\s\S]*Strategy: Storage strategy\./);
  assert.match(hover('[Device("cover")]', 'cover'), /Profile cover · Home Assistant cover \(\[HaCover\]\)[\s\S]*command set_position\(position: number, \[tilt: number\]\)/);
  assert.match(hover('[Device("cover")]\ntype B {\n    [Status("tilt")]', 'tilt'), /^tilt: number, optional, \[Status\] or \[Control\] \(profile cover\)$/);
  assert.match(hover('[Web(Segment = "slow")]', 'Segment'), /^Web\(Segment = …\)/);
  assert.equal(hover('[Web(Segment = "slow")]', 'slow'), 'Marker advances every 1000 ms.');
  assert.equal(hover('[Cycle]', 'Cycle'), undefined); // process attributes keep their own hover
  assert.equal(hover('x = Device;', 'Device'), undefined);
});

test('export catalog of the compiler drives the helpers', { skip: !existsSync(compiler) && 'takt.exe (Debug) is not built' }, () => {
  const text = '[Device("light")]\ntype Lamp\n{\n    bool on;\n    [Control("on")] bool On { get => on; set => on = value; }\n}\nprogram P { [Web(Segment = "medium")] Lamp lamp; void Takt() { } }\n';
  const output = execFileSync(compiler, ['editor-members'],
    { input: JSON.stringify({ filePath: null, text, projects: [] }), encoding: 'utf8' });
  const result = JSON.parse(output);
  const { valueCandidates, exportContext } = loadExportAttributes();
  const values = source => Array.from(valueCandidates(exportContext(source, source.length), result.export, source, source.length), (item: any) => item.label);
  assert.deepEqual(values('[Device("'), ['cover', 'light']);
  assert.deepEqual(values('[Device("light")]\ntype L {\n    [Control("'), ['on', 'brightness']);
  assert.deepEqual(values('[Web(Segment = "'), ['fast', 'slow']);
  assert.ok(values('[Bind("').includes('SetPosition'));
  assert.ok(result.export.attributes.some(attribute => attribute.name === 'Expose'));
  assert.equal(result.export.contracts.filter(contract => contract.attribute === 'Sensor').length, 4);
  assert.ok(result.export.attributes.some(attribute => attribute.name === 'HaCover' && attribute.arguments.some(a => a.name === 'DeviceClass')));
  assert.ok(result.diagnostics.some(diagnostic => diagnostic.code === 'TK5017'), JSON.stringify(result.diagnostics));
});

test('export completion items insert snippets, skip written arguments and replace the typed value', () => {
  const { exportContext } = loadExportAttributes();
  const document = { positionAt: offset => offset };
  const complete = text => exportCompletions(<any>document, exportContext(text, text.length), exportCatalog, text, text.length);
  const names: any[] = complete('[');
  assert.deepEqual(Array.from(names, (item: any) => item.label), ['Device', 'Status', 'Control', 'Command', 'Web', 'HaCover']);
  assert.equal(names[0].insertText.value, 'Device("$1")');
  assert.match(names[0].documentation.value, /^\[Device\] · type/);
  const argumentsLeft: any[] = complete('[Web(Name = "Obývák", ');
  assert.deepEqual(Array.from(argumentsLeft, (item: any) => item.label), ['Id', 'Segment']);
  assert.equal(argumentsLeft[0].insertText.value, 'Id = "$1"');
  const text = '[Web(Segment = "sl';
  const values: any[] = complete(text);
  assert.deepEqual(Array.from(values, (item: any) => item.label), ['fast', 'slow']);
  assert.equal(values[1].range.start, text.length - 2);
  assert.equal(values[1].range.end, text.length);
  assert.equal(values[1].detail, 'export segment · 1000 ms');
  assert.deepEqual(Array.from(exportCompletions(<any>document, exportContext('[', 1), undefined, '[', 1)), []);
});
