import { spawnSync } from 'node:child_process';
const env = { ...process.env, TAKT_DOCS_PUBLIC: '1' };
for (const args of [
  ['scripts/check-interfaces.mjs'],
  ['scripts/check-translations.mjs'],
  ['scripts/prepare.mjs'],
  ['node_modules/astro/bin/astro.mjs', 'build', '--force'],
  ['scripts/book.mjs'],
  ['scripts/web-notices.mjs'],
  ['scripts/check-links.mjs'],
]) {
  const result = spawnSync(process.execPath, args, { stdio: 'inherit', env });
  if (result.error) throw result.error;
  if (result.status !== 0) process.exit(result.status ?? 1);
}
