import { lstatSync, realpathSync, readdirSync, rmSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';

const args = process.argv.slice(2);
if (args.length > 1 || (args.length === 1 && args[0] !== 'public')) {
  console.error('Usage: clean.bat [public]');
  process.exit(2);
}

function inspect(path) {
  let info;
  try {
    info = lstatSync(path);
  } catch (error) {
    if (error.code === 'ENOENT') return null;
    throw error;
  }
  if (info.isSymbolicLink() || realpathSync.native(path) !== path) {
    throw Error('Refusing to follow a link: ' + path);
  }
  return info;
}

function checkTree(dir) {
  for (const name of readdirSync(dir)) {
    const child = join(dir, name);
    if (inspect(child)?.isDirectory()) checkTree(child);
  }
}

try {
  const root = realpathSync.native(fileURLToPath(new URL('../', import.meta.url)));
  const outputs = [['.astro'], ['public', 'generated'], ['dist-public']];
  if (!args.length) outputs.push(['dist']);
  // Validate all targets and intervening directories before deleting anything.
  const targets = outputs.flatMap(parts => {
    let path = root;
    for (const part of parts) {
      path = join(path, part);
      const info = inspect(path);
      if (!info) return [];
      if (!info.isDirectory()) throw Error('Not a directory: ' + path);
    }
    checkTree(path);
    return [[path, parts.join('/')]];
  });
  // The other contents of node_modules are never removed.
  let cacheFile;
  const deps = join(root, 'node_modules');
  if (inspect(deps)?.isDirectory()) {
    const cacheDir = join(deps, '.astro');
    if (inspect(cacheDir)?.isDirectory()) {
      const file = join(cacheDir, 'data-store.json');
      const info = inspect(file);
      if (info && !info.isFile()) throw Error('Not a file: ' + file);
      if (info) cacheFile = file;
    }
  }
  for (const [path, name] of targets) {
    rmSync(path, { recursive: true, maxRetries: 2 });
    console.log('Removed ' + name);
  }
  if (cacheFile) {
    rmSync(cacheFile);
    console.log('Removed node_modules/.astro/data-store.json');
  }
  if (!targets.length && !cacheFile) console.log('Nothing to clean.');
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
}
