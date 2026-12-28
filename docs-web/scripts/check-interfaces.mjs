// The hand-written tool chapters must name every public option, setting and command of the implementation.
import { readdirSync, readFileSync } from 'node:fs';
import { languages } from './languages.mjs';
import { docs, repo } from './project.mjs';

const read = path => readFileSync(new URL(path, repo), 'utf8').replace(/^\uFEFF/, '');
const chapter = path => readFileSync(new URL(path, docs), 'utf8');
const all = (text, pattern) => [...new Set([...text.matchAll(pattern)].map(m => m[1]))];
const json = path => JSON.parse(read(path));
const program = 'TaktCompiler/src/Takt.Cli/Program.cs', verify = 'TaktCompiler/src/Takt.Cli/MosaicVerify.cs';
const automation = read('TaktAutomation/src/TaktAutomation/Program.cs');
const usage = /const string UsageEnglish = """([\s\S]*?)"""/.exec(automation)?.[1] ?? '';
// "hook --request" is the private protocol between TaktBridge and TaktAutomation.
const contributed = path => {
  const { contributes } = json(path);
  return [contributes.configuration].flat().filter(Boolean).flatMap(c => Object.keys(c.properties));
};
const actions = readdirSync(new URL('TaktHA/custom_components/takt/', repo)).includes('services.yaml')
  ? all(read('TaktHA/custom_components/takt/services.yaml'), /^(\w+):/gm).map(a => 'takt.' + a) : [];

const interfaces = [
  ['volby takt', 'nastroje/takt-cli.md', all(read(program) + read(verify), /case "(--[a-z-]+)"/g), 10],
  ['.taktproj keys', 'nastroje/taktproj.md', all(read('TaktCompiler/src/Takt.Compiler/Project/TaktProject.cs'), /JsonPropertyName\("(\w+)"\)/g), 25],
  ['Takt Workbench settings', 'nastroje/vscode.md', contributed('TaktWorkbench/package.json'), 5],
  ['volby TaktAutomation', 'nastroje/takt-automation.md', all(usage.replace(/^.*hook --request.*$/m, ''), /(--[a-z][a-z-]+)/g), 15],
  ['MCP tools', 'nastroje/takt-automation.md',
    all(read('TaktAutomation/src/TaktAutomation/Mcp/MosaicTools.cs'), /McpServerTool\(Name = "(\w+)"/g), 10],
  ['akce Home Assistantu', 'nastroje/home-assistant.md', actions, 1],
];

const errors = [];
let count = 0;
for (const [title, path, names, least] of interfaces) {
  // Too few names means that this script no longer understands the source, not that the chapter is complete.
  if (names.length < least) errors.push(title + ': only ' + names.length + ' names found in the source.');
  count += names.length;
  for (const { prefix } of Object.values(languages)) {
    const text = chapter(prefix + path);
    for (const name of names)
      if (!new RegExp('(?<![\\w-])' + name.replace(/[.]/g, '\\.') + '(?![\\w-])').test(text)) errors.push(prefix + path + ': missing ' + name + ' (' + title + ')');
  }
}
if (errors.length) throw Error(errors.join('\n'));
console.log('Verified: ' + count + ' names of public interfaces are described in all languages of the handbook.');
