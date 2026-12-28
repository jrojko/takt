// Writes the notices of third-party code and fonts that a built site serves to the browser. The licence texts come from
// the installed packages, so they always match the versions in package-lock.json.
import { existsSync, mkdirSync, readFileSync, readdirSync, statSync, writeFileSync } from 'node:fs';
import { resolve } from 'node:path';

const root = resolve(import.meta.dirname, '..');
const packages = [
  'astro', '@astrojs/starlight', 'astro-expressive-code', 'pagefind',
  '@fontsource-variable/inter', '@fontsource-variable/jetbrains-mono',
];
// The search interface of Pagefind is compiled with Svelte, which npm does not install here.
const svelte = `Svelte (inside pagefind/*.js), MIT
https://github.com/sveltejs/svelte
Copyright (c) 2016-2025 Svelte Contributors
The MIT licence text is the same as the one printed for Astro below.`;

function writeNotices(site) {
  const parts = [`Third-party code and fonts in this site\n\n${svelte}`];
  for (const name of packages) {
    const folder = resolve(root, 'node_modules', name);
    const manifest = JSON.parse(readFileSync(resolve(folder, 'package.json'), 'utf8'));
    const entryName = readdirSync(folder).find(entry => /^licen[sc]e/i.test(entry));
    if (!entryName) throw new Error(`${name}: no licence in the package`);
    // Pagefind has a folder LICENSE with one file for each component.
    const license = resolve(folder, entryName);
    const files = statSync(license).isDirectory() ? readdirSync(license).sort().map(file => resolve(license, file)) : [license];
    const text = files.map(file => readFileSync(file, 'utf8').trim()).join('\n\n');
    parts.push(`${name} ${manifest.version}, ${manifest.license}\nhttps://www.npmjs.com/package/${name}\n\n${text}`);
  }
  const target = resolve(site, 'licenses');
  mkdirSync(target, { recursive: true });
  writeFileSync(resolve(target, 'THIRD-PARTY-NOTICES.txt'), parts.join(`\n\n${'='.repeat(80)}\n\n`).replace(/\r\n/g, '\n') + '\n');
}

const site = resolve(root, process.env.TAKT_DOCS_PUBLIC === '1' ? 'dist-public' : 'dist');
if (!existsSync(site)) throw new Error(`Build the site first: ${site}`);
writeNotices(site);
