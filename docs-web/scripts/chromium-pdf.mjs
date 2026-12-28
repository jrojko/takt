import { spawn } from 'node:child_process';
import { readFile } from 'node:fs/promises';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';

// Use a private, loopback-only browser and wait for an explicit result from Chromium.
export async function renderPdf(browser, workDir, url) {
  const profile = join(workDir, 'profile');
  const child = spawn(browser, [
    '--headless', '--disable-gpu', '--disable-background-networking', '--no-first-run',
    '--enable-logging=stderr', '--remote-debugging-address=127.0.0.1',
    '--remote-debugging-port=0', '--user-data-dir=' + profile, 'about:blank',
  ], {
    cwd: workDir,
    // Chromium can exit with code 0 when it inherits the Windows console.
    // Keep ownership of the process and close it explicitly below.
    detached: process.platform === 'win32',
    windowsHide: true,
    stdio: ['ignore', 'ignore', 'pipe'],
  });
  const closed = new AbortController();
  const exit = new Promise(resolve => {
    child.once('error', error => { closed.abort(error); resolve(); });
    child.once('exit', (code, signal) => {
      closed.abort(Error('Browser exited (' + (signal ?? code) + ').'));
      resolve();
    });
  });
  const signal = AbortSignal.any([AbortSignal.timeout(120_000), closed.signal]);
  let log = '';
  child.stderr.setEncoding('utf8').on('data', chunk => { log = (log + chunk).slice(-6000); });
  let ws;
  let id = 0;
  function command(method, params = {}) {
    signal.throwIfAborted();
    return new Promise((resolve, reject) => {
      function finish(error, result) {
        ws.removeEventListener('message', onMessage);
        ws.removeEventListener('close', onClose);
        signal.removeEventListener('abort', onAbort);
        if (error) reject(error); else resolve(result);
      }
      const requestId = ++id;
      function onMessage({ data }) {
        const response = JSON.parse(data);
        if (response.id !== requestId) return;
        finish(response.error ? Error(method + ': ' + response.error.message) : null, response.result);
      }
      const onAbort = () => finish(signal.reason);
      const onClose = () => finish(Error('Lost connection to Chromium during ' + method));
      ws.addEventListener('message', onMessage);
      ws.addEventListener('close', onClose, { once: true });
      signal.addEventListener('abort', onAbort, { once: true });
      try { ws.send(JSON.stringify({ id: requestId, method, params })); }
      catch (error) { finish(error); }
    });
  }

  try {
    let endpoint;
    while (!endpoint) {
      signal.throwIfAborted();
      const portFile = await readFile(join(profile, 'DevToolsActivePort'), 'utf8').catch(error => {
        if (error.code !== 'ENOENT') throw error;
        return '';
      });
      const port = Number(portFile.split(/\r?\n/)[0]);
      if (port > 0 && port <= 65535) {
        const origin = 'http://127.0.0.1:' + port;
        const tabs = await fetch(origin + '/json/list', { signal }).then(res => res.json()).catch(() => []);
        const target = tabs.find(tab => tab.type === 'page' && tab.webSocketDebuggerUrl);
        if (target) {
          const address = new URL(target.webSocketDebuggerUrl);
          if (address.origin !== 'ws://127.0.0.1:' + port) throw Error('Unexpected browser endpoint.');
          endpoint = address.href;
        }
      }
      if (!endpoint) await delay(150, undefined, { signal });
    }
    ws = new WebSocket(endpoint);
    await new Promise((resolve, reject) => {
      const onAbort = () => reject(signal.reason);
      signal.addEventListener('abort', onAbort, { once: true });
      ws.addEventListener('open', () => { signal.removeEventListener('abort', onAbort); resolve(); }, { once: true });
      ws.addEventListener('error', () => { signal.removeEventListener('abort', onAbort); reject(Error('Cannot open browser connection.')); }, { once: true });
    });
    const navigation = await command('Page.navigate', { url });
    if (navigation.errorText) throw Error(navigation.errorText);
    for (;;) {
      const response = await command('Runtime.evaluate', {
        expression: 'location.href === ' + JSON.stringify(url) + ' && document.readyState === "complete"',
        returnByValue: true,
      }).catch(error => {
        if (/context.*(?:destroyed|not found|cannot find)/i.test(error.message)) return null;
        throw error;
      });
      if (response?.result.value) break;
      await delay(150, undefined, { signal });
    }
    const ready = await command('Runtime.evaluate', {
      expression: 'document.fonts.ready.then(() => !!document.querySelector(".book-chapter"))',
      awaitPromise: true, returnByValue: true,
    });
    if (ready.result.value !== true) throw Error('Browser did not load the handbook.');
    const { stream } = await command('Page.printToPDF', {
      preferCSSPageSize: true, printBackground: true, displayHeaderFooter: false,
      transferMode: 'ReturnAsStream',
    });
    const chunks = [];
    try {
      for (;;) {
        const { data, base64Encoded, eof } = await command('IO.read', { handle: stream, size: 64 * 1024 });
        if (data) chunks.push(Buffer.from(data, base64Encoded ? 'base64' : 'utf8'));
        if (eof) break;
      }
    } finally { await command('IO.close', { handle: stream }).catch(() => {}); }
    const pdf = Buffer.concat(chunks);
    if (pdf.length < 1000 || pdf.subarray(0, 5).toString() !== '%PDF-' ||
        !pdf.subarray(-128).includes('%%EOF')) throw Error('Browser returned an invalid PDF.');
    return pdf;
  } catch (error) {
    const detail = log.trim().split(/\r?\n/).slice(-5).join('\n');
    throw Error((signal.aborted ? signal.reason.message : error.message) + (detail ? '\n' + detail : ''));
  } finally {
    if (ws?.readyState === WebSocket.OPEN) {
      ws.send(JSON.stringify({ id: ++id, method: 'Browser.close' }));
      ws.close();
    }
    if (!closed.signal.aborted) {
      await Promise.race([exit, delay(2500)]);
      if (!closed.signal.aborted) child.kill();
      await Promise.race([exit, delay(1000)]);
    }
  }
}
