import { createReadStream } from 'node:fs';
import { mkdir, mkdtemp, realpath, rm, stat, writeFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { basename, dirname, extname, join, relative, resolve, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { renderPdf } from './chromium-pdf.mjs';
import { base, chapterPath, outDir } from './deployment.mjs';
import { languages } from './languages.mjs';

const root = fileURLToPath(outDir);
const appDirs = [process.env.ProgramFiles, process.env['ProgramFiles(x86)'], process.env.LOCALAPPDATA].filter(Boolean);
const candidates = process.env.TAKT_DOCS_BROWSER ? [process.env.TAKT_DOCS_BROWSER] :
  appDirs.flatMap(dir => ['Google/Chrome/Application/chrome.exe', 'Microsoft/Edge/Application/msedge.exe']
    .map(path => join(dir, path)));
const browsers = [];
for (const path of new Set(candidates)) {
  if ((await stat(path).catch(() => null))?.isFile()) browsers.push(path);
}
if (!browsers.length) throw Error('Chrome or Edge is required to print the PDF. Set TAKT_DOCS_BROWSER to its executable.');

const types = {
  '.html': 'text/html; charset=utf-8', '.css': 'text/css; charset=utf-8', '.svg': 'image/svg+xml',
  '.woff2': 'font/woff2', '.woff': 'font/woff', '.png': 'image/png', '.jpg': 'image/jpeg',
  '.webp': 'image/webp', '.js': 'text/javascript',
};
// Serve only this build, on loopback, while the browser prints.
const server = createServer(async (req, res) => {
  try {
    const path = decodeURIComponent(new URL(req.url, 'http://127.0.0.1').pathname);
    if (!path.startsWith(base + '/')) throw Error('Outside deployment base');
    let file = resolve(root, '.' + path.slice(base.length));
    const rel = relative(root, file);
    if (rel === '..' || rel.startsWith('..' + sep) || resolve(root, rel) !== file) throw Error('Outside output');
    if ((await stat(file)).isDirectory()) file = join(file, 'index.html');
    if (!(await stat(file)).isFile()) throw Error('Not a file');
    const stream = createReadStream(file);
    stream.on('error', () => res.destroy());
    res.setHeader('Content-Type', types[extname(file)] ?? 'application/octet-stream');
    stream.pipe(res);
  } catch {
    res.writeHead(404).end();
  }
});
const tempRoot = await realpath(tmpdir());
const temp = await mkdtemp(join(tempRoot, 'takt-docs-print-'));
try {
  await new Promise((ok, fail) => {
    server.once('error', fail);
    server.listen(0, '127.0.0.1', ok);
  });
  for (const [lang, { pdf: name }] of Object.entries(languages)) {
    const url = 'http://127.0.0.1:' + server.address().port + base + chapterPath('tisk', lang);
    if (!(await fetch(url)).ok) throw Error('Print page not found: ' + url);
    const attempts = browsers.length === 1 ? [browsers[0], browsers[0]] : browsers;
    const failures = [];
    let pdf;
    for (const [index, browser] of attempts.entries()) {
      const attemptDir = join(temp, lang + '-attempt-' + (index + 1));
      await mkdir(attemptDir);
      try {
        pdf = await renderPdf(browser, attemptDir, url);
        break;
      } catch (error) {
        failures.push(basename(browser) + ': ' + error.message);
        if (index + 1 < attempts.length) console.warn(basename(browser) + ' could not print; retrying with a fresh profile.');
      }
    }
    if (!pdf) throw Error('PDF export failed. HTML was already built.\n' + failures.join('\n'));
    const output = join(root, name);
    await writeFile(output, pdf);
    console.log('PDF: ' + output);
  }
} finally {
  server.close();
  server.closeAllConnections();
  if (await realpath(temp) !== temp || dirname(temp) !== tempRoot) throw Error('Unexpected temporary directory: ' + temp);
  await rm(temp, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 })
    .catch(error => console.warn('Could not remove temporary browser profile:', error.message));
}
