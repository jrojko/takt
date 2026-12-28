import { mkdtempSync, readFileSync, rmSync, writeFileSync, cpSync, existsSync, mkdirSync } from 'node:fs';
import { resolve, join, basename, dirname } from 'node:path';
import { tmpdir } from 'node:os';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';
import { unified } from 'unified';
import remarkParse from 'remark-parse';
import { visit } from 'unist-util-visit';
import { hasCompilerError, parseExampleSource, selectExampleRegion } from './example-source.mjs';
import { compiler, docs, repositoryFile, topics } from './project.mjs';

const dll = process.env.TAKT_DLL;
let executable = dll ? 'dotnet' : (process.env.TAKT_CLI || 'takt');
let args = dll ? [resolve(dll)] : [];
let positive = 0, negative = 0, fragments = 0;
const scratch = mkdtempSync(join(tmpdir(), 'takt-docs-'));
let count = 0;
const checkedRegions = new Set();
function build(label, code, name = label, project = null, want = null) {
  const file = name + '.takt';
  const base = join(scratch, label);
  const out = base + '-out';
  const config = join(base, project ? basename(project) : name + '.taktproj');
  if (project) cpSync(dirname(project), base, { recursive: true });
  else {
    mkdirSync(base);
    writeFileSync(join(base, file), code);
    writeFileSync(config, JSON.stringify({ name, target:'F2', sources:[file], output:out }));
  }
  const r = spawnSync(executable, [...args, 'build', config, '-o', out], { encoding:'utf8' });
  if (r.error?.code === 'ENOENT')
    throw Error(`Cannot start ${executable}. Set TAKT_CLI or TAKT_DLL according to the README.`);
  if (r.error) throw r.error;
  const output = r.stdout + r.stderr;
  if (want ? r.status !== 1 || !hasCompilerError(output, want) : r.status !== 0)
    throw Error(label + (want ? ' / expected ' + want : '') + '\n' + output);
  console.log('OK ' + label + (want ? ' → ' + want : ' → xPRO'));
  count++;
  if (want) negative++; else positive++;
}

try {
  const cliProject = new URL('src/Takt.Cli/Takt.Cli.csproj', compiler);
  if (!dll && !process.env.TAKT_CLI && existsSync(cliProject)) {
    const cliOut = join(scratch, 'compiler');
    console.log('Building the Takt compiler from the working copy…');
    const result = spawnSync('dotnet', [
      'build', fileURLToPath(cliProject), '--configuration', 'Release', '--output', cliOut,
      '--nologo', '--verbosity', 'quiet', '-m:1',
    ], { cwd: fileURLToPath(compiler), stdio: 'inherit' });
    if (result.error?.code === 'ENOENT')
      throw Error('Building the compiler needs the .NET SDK. Or set TAKT_CLI or TAKT_DLL.');
    if (result.error) throw result.error;
    if (result.status !== 0)
      throw Error('The build of the Takt compiler failed; the examples were not checked.');
    executable = 'dotnet';
    args = [join(cliOut, 'takt.dll')];
  }

  for (const t of [{ id: 'uvod', path: 'index.md' }, ...topics]) {
    const md = readFileSync(new URL(t.path, docs), 'utf8');
    let seq = 0;
    visit(unified().use(remarkParse).parse(md), 'code', node => {
      if (node.lang !== 'takt') return;
      const meta = node.meta ?? '';
      const spec = parseExampleSource(meta);
      const path = spec?.path;
      const want = /\bexpect=(TK\d{4})\b/.exec(meta)?.[1] ?? null;
      const mode = /\bverify=(\S+)/.exec(meta)?.[1];
      const label = t.id + '-' + ++seq;
      if (mode && !['body', 'full', 'timing', 'members', 'fragment'].includes(mode))
        throw Error(label + ': unknown mode verify=' + mode);
      if (mode === 'fragment') {
        if (path || want) throw Error(label + ': a fragment must not suppress the check of a source or a diagnostic.');
        fragments++;
        return;
      }
      if (path) {
        const code = readFileSync(repositoryFile(path), 'utf8');
        if (spec.region) {
          selectExampleRegion(code, spec.region, path);
          // Every region is checked for existence; compile its full project once.
          if (!want && checkedRegions.has(path)) return;
          if (!want) checkedRegions.add(path);
        }
        const name = basename(path, '.takt');
        const potentialProject = repositoryFile(path.replace(/\.takt$/, '.taktproj'));
        build(label, code, name,
          existsSync(potentialProject) ? potentialProject : null, want);
      } else if (mode || want) {
        const name = 'Sample' + count;
        let code = node.value;
        if (mode === 'body') code = 'program { void Takt() {\n' + code + '\n} }\n';
        if (mode === 'timing') code = 'program { bool request, stop, enabled, waiting, input, lamp; time startedAt;\n' +
          'void Takt() {\n' + code + '\n} }\n';
        if (mode === 'members') code = 'type Example {\n' + code + '\n}\nprogram { void Takt() {} }\n';
        build(label, code, name, null, want);
      } else {
        throw Error(label + ': source=, verify= or expect= is missing. Mark an incomplete extract with verify=fragment.');
      }
    });
  }
  build('Takt', readFileSync(repositoryFile('examples/handbook/Takt.takt'), 'utf8'));
  const errors = [
    ['TK0003', 'int number = 0b102;'], ['TK0006', 'uint number = 0x1_0000_0000;'],
    ['TK2003', 'bool flag = true; flag++;'], ['TK2004', 'byte mask = 300;'],
    ['TK2023', 'bool flag = true; int value = (int)flag;'],
    ['TK2024', 'float measured = 21.75; int value = int(measured);'],
    ['TK2030', 'string text = ascii"č";'], ['TK4005', 'int x = 1; int y = (x += 2);'],
  ];
  for (const [k, line] of errors) build(k, 'program { void Takt() { ' + line + ' } }', k, null, k);
  build('TK3014', 'type Meter { in int input; void Takt() { input++; } }', 'TK3014', null, 'TK3014');
  build('TK5002', 'program { [Cycle] void Tick(int value) { } }', 'TK5002', null, 'TK5002');
  console.log(fragments + ' explicitly marked fragments that are not compiled separately.');
  console.log(count + ' checks of examples: ' + positive + ' successful compilations, ' + negative + ' expected errors.');
} finally {
  rmSync(scratch, { recursive:true, force:true });
}
